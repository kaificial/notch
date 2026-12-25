using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Notch.Core.Activities;
using Notch.Core.Providers;
using Notch.Core.Reactive;

namespace Notch.Media;

/// <summary>
/// The media controls on the notch. It's one activity, <c>"media"</c>, that's around while an app has something to
/// play. It never ranks, because the notch's bar reads <see cref="Current"/> directly. It runs on events: every change
/// pokes one loop, which reads the latest state and publishes it if it's different, so a burst of changes is just one
/// update.
/// </summary>
public sealed partial class MediaProvider(IMediaSession session, ISystemMute mute, TimeProvider time, ILogger<MediaProvider> logger)
    : IActivityProvider, IDisposable
{
    public const string ActivityId = "media";

    /// <summary>
    /// How long there has to be nothing to play before the controls go away. Apps drop their metadata for a moment
    /// between two tracks, and without this the notch would shrink and grow on every skip.
    /// </summary>
    public static readonly TimeSpan EndDelay = TimeSpan.FromSeconds(2);

    private readonly EventSubject<ActivityEvent> _events = new();
    private readonly Channel<bool> _signals = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private CancellationTokenSource? _stop;
    private Task _loop = Task.CompletedTask;
    private ITimer? _end;
    private DateTimeOffset? _emptySince;

    public ActivityKind Kind => ActivityKind.Media;

    public IObservable<ActivityEvent> Events => _events;

    public bool IsAvailable => true;

    /// <summary>The latest state, or null if there's nothing to control.</summary>
    public MediaState? Current { get; private set; }

    /// <summary><see cref="Current"/> changed. Comes from a background thread.</summary>
    public event EventHandler? StateChanged;

    public async Task StartAsync(CancellationToken ct)
    {
        _emptySince = null;
        _end = time.CreateTimer(_ => Signal(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        session.Changed += OnChanged;
        mute.Changed += OnChanged;
        await session.ConnectAsync(ct).ConfigureAwait(false);
        _stop = new CancellationTokenSource();
        _loop = Task.Run(() => RunAsync(_stop.Token), CancellationToken.None);
        Signal();
    }

    public async Task StopAsync(CancellationToken ct)
    {
        session.Changed -= OnChanged;
        mute.Changed -= OnChanged;
        if (_stop is not null)
        {
            await _stop.CancelAsync().ConfigureAwait(false);
            await _loop.ConfigureAwait(false);
            _stop.Dispose();
            _stop = null;
        }

        _end?.Dispose();
        _end = null;
        session.Disconnect();
        mute.Disconnect();
        Publish(null);
    }

    public Task ExecuteAsync(ActivityCommand command, CancellationToken ct) => command is not MediaCommand { Action: var action }
        ? Task.CompletedTask
        : action switch
        {
            MediaAction.PlayPause => session.PlayPauseAsync(),
            MediaAction.Next => session.NextAsync(),
            MediaAction.Previous => session.PreviousAsync(),

            // Core Audio objects belong to the thread pool's apartment, but a click comes in on the UI thread.
            _ => Task.Run(() => mute.SetMuted(mute.IsMuted != true), ct),
        };

    public void Dispose()
    {
        _stop?.Dispose();
        _end?.Dispose();
    }

    private void OnChanged(object? sender, EventArgs e) => Signal();

    private void Signal() => _signals.Writer.TryWrite(true);

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await _signals.Reader.ReadAsync(ct).ConfigureAwait(false);
                var next = await ReadAsync(ct).ConfigureAwait(false);
                if (next is null && Current is not null)
                {
                    var now = time.GetUtcNow();
                    var left = (_emptySince ??= now) + EndDelay - now;
                    if (left > TimeSpan.Zero)
                    {
                        _end?.Change(left, Timeout.InfiniteTimeSpan);
                        continue;
                    }
                }

                _emptySince = null;
                Publish(next);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Stopped.
        }
#pragma warning disable CA1031 // The supervisor restarts the provider.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _events.OnError(ex);
        }
    }

    private async Task<MediaState?> ReadAsync(CancellationToken ct)
    {
        try
        {
            return await session.ReadAsync(ct).ConfigureAwait(false) is { } i
                ? new MediaState(i.Title, i.Artist, i.IsPlaying, i.CanPlayPause, i.CanNext, i.CanPrevious, mute.IsMuted)
                : null;
        }
#pragma warning disable CA1031 // An app that closes while we're reading can fail in all sorts of ways. They all mean "nothing to control".
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            LogReadFailed(logger, ex.HResult);
            return null;
        }
    }

    private void Publish(MediaState? state)
    {
        var previous = Current;
        if (state == previous)
        {
            return;
        }

        Current = state;
        if (state is null)
        {
            _events.OnNext(new ActivityEnded(ActivityId));
        }
        else
        {
            var activity = new Activity(ActivityId, ActivityKind.Media, state, IsUrgent: false, time.GetUtcNow());
            _events.OnNext(previous is null ? new ActivityStarted(activity) : new ActivityUpdated(activity));
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    // No titles in the log. What people play is their own business.
    [LoggerMessage(Level = LogLevel.Debug, Message = "Media: reading the session failed (0x{HResult:X8})")]
    private static partial void LogReadFailed(ILogger logger, int hResult);
}
