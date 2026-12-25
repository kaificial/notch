using Notch.Core.Activities;
using Notch.Core.Reactive;
using Microsoft.Extensions.Logging;

namespace Notch.Core.Providers;

/// <summary>How a supervised provider is getting on.</summary>
public enum ProviderRunState
{
    /// <summary>Hasn't started yet.</summary>
    Idle,

    /// <summary><see cref="IActivityProvider.StartAsync"/> is running.</summary>
    Starting,

    /// <summary>Started, and its event stream is fine.</summary>
    Running,

    /// <summary>It failed and is waiting to restart. See <see cref="ProviderStatus.NextRetryAt"/>.</summary>
    BackingOff,

    /// <summary><see cref="IActivityProvider.IsAvailable"/> was false, so we never started it.</summary>
    Unavailable,

    /// <summary>The supervisor was stopped.</summary>
    Stopped,
}

/// <summary>How one supervised provider is doing.</summary>
/// <param name="State">What it's up to now.</param>
/// <param name="Failures">How many times it has failed since the supervisor started.</param>
/// <param name="Restarts">How many times we've tried to restart it.</param>
/// <param name="NextRetryAt">When the next restart is, while it's <see cref="ProviderRunState.BackingOff"/>.</param>
/// <param name="LastError">What the last failure said.</param>
public sealed record ProviderStatus(
    ProviderRunState State,
    int Failures,
    int Restarts,
    DateTimeOffset? NextRetryAt,
    string? LastError);

/// <summary>How <see cref="ProviderSupervisor"/> restarts things: exponential backoff, 1 s to 60 s.</summary>
public sealed record SupervisorOptions
{
    public TimeSpan InitialBackoff { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// If a provider ran at least this long before failing, it starts over at <see cref="InitialBackoff"/>.
    /// </summary>
    public TimeSpan HealthyAfter { get; init; } = TimeSpan.FromSeconds(60);

    public static SupervisorOptions Default { get; } = new();
}

/// <summary>
/// Starts every provider, merges their event streams into <see cref="Events"/>, and keeps them going. One provider
/// failing should never take the app down. If a provider throws from <see cref="IActivityProvider.StartAsync"/>, or its
/// event stream errors or completes, we stop it, end its open activities, and restart it after a wait that doubles from
/// 1 s up to 60 s.
/// </summary>
public sealed partial class ProviderSupervisor : IActivityCommands, IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly SupervisorOptions _options;
    private readonly List<Worker> _workers;
    private readonly EventSubject<ActivityEvent> _events = new();
    private readonly EventSubject<ProviderStatus> _statusChanges = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _control = new(1, 1);
    private bool _started;

    public ProviderSupervisor(
        IEnumerable<IActivityProvider> providers,
        TimeProvider time,
        ILogger<ProviderSupervisor> logger,
        SupervisorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);

        _time = time;
        _logger = logger;
        _options = options ?? SupervisorOptions.Default;
        _workers = [.. providers.Select(p => new Worker(p))];
    }

    /// <summary>Every provider's events in one stream. Feed this to <see cref="Manager.ActivityManager"/>.</summary>
    public IObservable<ActivityEvent> Events => _events;

    /// <summary>Some provider's <see cref="ProviderStatus"/> changed.</summary>
    public IObservable<ProviderStatus> StatusChanges => _statusChanges;

    public ProviderStatus? GetStatus(IActivityProvider provider)
    {
        lock (_gate)
        {
            return _workers.Find(w => ReferenceEquals(w.Provider, provider))?.Status;
        }
    }

    /// <summary>Gets every provider going. Returns right away, and a slow provider never holds up the others.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_started)
            {
                return;
            }

            _started = true;
        }

        foreach (var worker in _workers)
        {
            StartWorker(worker);
        }
    }

    /// <summary>Stops every provider, ends their activities, and cancels any restarts still waiting.</summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        await _stop.CancelAsync();
        Task[] loops;
        lock (_gate)
        {
            loops = [.. _workers.Select(w => w.Loop).Where(t => t is not null).Cast<Task>()];
        }

        await Task.WhenAll(loops).WaitAsync(ct);
    }

    /// <summary>
    /// Stops and starts every provider of <paramref name="kind"/> so it picks up changed settings (its open activities
    /// end, and come back if they're still going). Does nothing before <see cref="Start"/>.
    /// </summary>
    public async Task RestartAsync(ActivityKind kind, CancellationToken ct = default)
    {
        await _control.WaitAsync(ct);
        try
        {
            if (!IsRunning)
            {
                return;
            }

            foreach (var worker in WorkersOf(kind))
            {
                LogRestarting(_logger, worker.Name);
                await StopWorkerAsync(worker);
                StartWorker(worker);
            }
        }
        finally
        {
            _control.Release();
        }
    }

    private bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _started && !_stop.IsCancellationRequested;
            }
        }
    }

    private List<Worker> WorkersOf(ActivityKind kind)
    {
        lock (_gate)
        {
            return _workers.FindAll(w => w.Provider.Kind == kind);
        }
    }

    private void StartWorker(Worker worker)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        lock (_gate)
        {
            worker.Cancel = cts;
            worker.Loop = Task.Run(() => RunAsync(worker, cts.Token), CancellationToken.None);
        }
    }

    private static async Task StopWorkerAsync(Worker worker)
    {
        var cts = worker.Cancel;
        var loop = worker.Loop;
        if (cts is null)
        {
            return;
        }

        await cts.CancelAsync();
        if (loop is not null)
        {
            await loop;
        }

        cts.Dispose();
        worker.Cancel = null;
    }

    /// <inheritdoc />
    public async Task<bool> ExecuteAsync(string activityId, ActivityCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(activityId);
        ArgumentNullException.ThrowIfNull(command);

        Worker? owner;
        lock (_gate)
        {
            owner = _workers.Find(w =>
            {
                lock (w.Live)
                {
                    return w.Live.Contains(activityId);
                }
            });
        }

        if (owner is null)
        {
            LogNoOwner(_logger, activityId, command.GetType().Name);
            return false;
        }

        try
        {
            await owner.Provider.ExecuteAsync(command, ct);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false;
        }
#pragma warning disable CA1031 // If a command fails, log it. It should never get as far as the UI.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogCommandFailed(_logger, ex, owner.Name, command.GetType().Name);
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        foreach (var worker in _workers)
        {
            worker.Cancel?.Dispose();
        }

        _stop.Dispose();
        _control.Dispose();
        _events.OnCompleted();
        _statusChanges.OnCompleted();
    }

    // ---- Per-provider loop ----

    private async Task RunAsync(Worker worker, CancellationToken stop)
    {
        var provider = worker.Provider;
        if (!provider.IsAvailable)
        {
            LogUnavailable(_logger, worker.Name, provider.Kind);
            SetStatus(worker, s => s with { State = ProviderRunState.Unavailable });
            return;
        }

        var backoff = _options.InitialBackoff;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                SetStatus(worker, s => s with { State = ProviderRunState.Starting, NextRetryAt = null });
                var startedAt = _time.GetTimestamp();
                var faulted = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
                Exception failure;
                IDisposable? subscription = null;
                try
                {
                    // Subscribe first, so we don't miss anything StartAsync sends.
                    subscription = provider.Events.Subscribe(new Forwarder(this, worker, faulted));
                    worker.NeedsStop = true;
                    await provider.StartAsync(stop);
                    SetStatus(worker, s => s with { State = ProviderRunState.Running });
                    failure = await faulted.Task.WaitAsync(stop);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    subscription?.Dispose();
                }

                await CleanUpAsync(worker);

                if (_time.GetElapsedTime(startedAt) >= _options.HealthyAfter)
                {
                    backoff = _options.InitialBackoff;
                }

                LogFailed(_logger, failure, worker.Name, backoff);

                // Make the delay before publishing BackingOff, so anyone who sees the status can count on the timer
                // being there.
                var delay = Task.Delay(backoff, _time, stop);
                var retryAt = _time.GetUtcNow() + backoff;
                SetStatus(worker, s => s with
                {
                    State = ProviderRunState.BackingOff,
                    Failures = s.Failures + 1,
                    NextRetryAt = retryAt,
                    LastError = failure.Message,
                });

                try
                {
                    await delay;
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, _options.MaxBackoff.Ticks));
                SetStatus(worker, s => s with { Restarts = s.Restarts + 1 });
            }
        }
        finally
        {
            await CleanUpAsync(worker);
            SetStatus(worker, s => s with { State = ProviderRunState.Stopped, NextRetryAt = null });
        }
    }

    /// <summary>
    /// Stops the provider (never throws) and ends every activity it left open, so none get stuck on screen.
    /// </summary>
    private async Task CleanUpAsync(Worker worker)
    {
        if (worker.NeedsStop)
        {
            worker.NeedsStop = false;
            try
            {
                await worker.Provider.StopAsync(CancellationToken.None).WaitAsync(_options.MaxBackoff);
            }
            catch (Exception ex)
            {
                LogStopFailed(_logger, ex, worker.Name);
            }
        }

        string[] open;
        lock (worker.Live)
        {
            open = [.. worker.Live];
            worker.Live.Clear();
        }

        foreach (var id in open)
        {
            _events.OnNext(new ActivityEnded(id));
        }
    }

    private void SetStatus(Worker worker, Func<ProviderStatus, ProviderStatus> change)
    {
        ProviderStatus updated;
        lock (_gate)
        {
            updated = worker.Status = change(worker.Status);
        }

        _statusChanges.OnNext(updated);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Provider {Provider} failed; restarting in {Backoff}")]
    private static partial void LogFailed(ILogger logger, Exception ex, string provider, TimeSpan backoff);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Provider {Provider} threw from StopAsync; ignoring")]
    private static partial void LogStopFailed(ILogger logger, Exception ex, string provider);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No provider owns activity {ActivityId}; dropped {Command}")]
    private static partial void LogNoOwner(ILogger logger, string activityId, string command);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Provider {Provider} failed to run {Command}")]
    private static partial void LogCommandFailed(ILogger logger, Exception ex, string provider, string command);

    [LoggerMessage(Level = LogLevel.Information, Message = "Provider {Provider} restarting for changed settings")]
    private static partial void LogRestarting(ILogger logger, string provider);

    [LoggerMessage(Level = LogLevel.Information, Message = "Provider {Provider} ({Kind}) is not available on this machine; not starting it")]
    private static partial void LogUnavailable(ILogger logger, string provider, ActivityKind kind);

    // ---- Nested types ----

    private sealed class Worker(IActivityProvider provider)
    {
        public IActivityProvider Provider { get; } = provider;

        public string Name { get; } = provider.GetType().Name;

        /// <summary>The ids of the activities this provider has open right now.</summary>
        public HashSet<string> Live { get; } = new(StringComparer.Ordinal);

        public ProviderStatus Status { get; set; } = new(ProviderRunState.Idle, 0, 0, null, null);

        public Task? Loop { get; set; }

        /// <summary>Cancels just this provider's loop (linked to the supervisor's stop token).</summary>
        public CancellationTokenSource? Cancel { get; set; }

        /// <summary>True once StartAsync has been called and StopAsync hasn't followed yet.</summary>
        public bool NeedsStop { get; set; }
    }

    private sealed class Forwarder(ProviderSupervisor owner, Worker worker, TaskCompletionSource<Exception> faulted) : IObserver<ActivityEvent>
    {
        public void OnNext(ActivityEvent value)
        {
            lock (worker.Live)
            {
                switch (value)
                {
                    case ActivityStarted or ActivityUpdated:
                        worker.Live.Add(value.ActivityId);
                        break;
                    case ActivityEnded:
                        worker.Live.Remove(value.ActivityId);
                        break;
                }
            }

            owner._events.OnNext(value);
        }

        public void OnError(Exception error) => faulted.TrySetResult(error);

        public void OnCompleted() =>
            faulted.TrySetResult(new InvalidOperationException("The provider's event stream completed unexpectedly."));
    }
}
