using Notch.Core.Activities;
using Notch.Core.Providers;
using Notch.Core.Reactive;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Notch.Core.Tests;

public sealed class ProviderSupervisorTests
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Starts_providers_and_merges_their_events()
    {
        var media = new FakeProvider(ActivityKind.AgentSession);
        var timer = new FakeProvider(ActivityKind.Media);
        await using var h = new SupervisorHarness(media, timer);

        h.Supervisor.Start();
        await h.WaitForState(media, ProviderRunState.Running);
        await h.WaitForState(timer, ProviderRunState.Running);

        media.Emit(new ActivityStarted(Act("media", ActivityKind.AgentSession)));
        timer.Emit(new ActivityStarted(Act("timer", ActivityKind.Media)));

        h.Events.OfType<ActivityStarted>().Select(e => e.Activity.Id).Should().BeEquivalentTo("media", "timer");
        media.StartCount.Should().Be(1);
        timer.StartCount.Should().Be(1);
    }

    [Fact]
    public async Task A_provider_that_throws_on_start_is_restarted_with_1s_2s_4s_backoff()
    {
        var flaky = new FakeProvider(ActivityKind.AgentSession) { FailStartTimes = 3 };
        await using var h = new SupervisorHarness(flaky);

        h.Supervisor.Start();
        var retryAt = await h.WaitForBackoff(flaky, 1);
        retryAt.Should().Be(h.Time.GetUtcNow() + TimeSpan.FromSeconds(1));
        flaky.StartCount.Should().Be(1);

        h.Time.Advance(TimeSpan.FromMilliseconds(999));
        flaky.StartCount.Should().Be(1, "still inside the 1 s backoff");

        h.Time.Advance(TimeSpan.FromMilliseconds(1));
        retryAt = await h.WaitForBackoff(flaky, 2);
        retryAt.Should().Be(h.Time.GetUtcNow() + TimeSpan.FromSeconds(2));
        flaky.StartCount.Should().Be(2);

        h.Time.Advance(TimeSpan.FromSeconds(2));
        retryAt = await h.WaitForBackoff(flaky, 3);
        retryAt.Should().Be(h.Time.GetUtcNow() + TimeSpan.FromSeconds(4));

        h.Time.Advance(TimeSpan.FromSeconds(4));
        await h.WaitForState(flaky, ProviderRunState.Running);
        flaky.StartCount.Should().Be(4);
        h.Supervisor.GetStatus(flaky)!.Restarts.Should().Be(3);
    }

    [Fact]
    public async Task Backoff_is_capped_at_60_seconds()
    {
        var broken = new FakeProvider(ActivityKind.AgentSession) { FailStartTimes = int.MaxValue };
        await using var h = new SupervisorHarness(broken);
        h.Supervisor.Start();

        var delays = new List<TimeSpan>();
        for (var i = 1; i <= 9; i++)
        {
            var retryAt = await h.WaitForBackoff(broken, i);
            var delay = retryAt - h.Time.GetUtcNow();
            delays.Add(delay);
            h.Time.Advance(delay);
        }

        delays.Select(d => d.TotalSeconds).Should().Equal(1, 2, 4, 8, 16, 32, 60, 60, 60);
    }

    [Fact]
    public async Task Event_stream_errors_restart_the_provider_and_end_its_live_activities()
    {
        var provider = new FakeProvider(ActivityKind.AgentSession);
        await using var h = new SupervisorHarness(provider);
        h.Supervisor.Start();
        await h.WaitForState(provider, ProviderRunState.Running);

        provider.Emit(new ActivityStarted(Act("media", ActivityKind.AgentSession)));
        provider.Emit(new ActivityStarted(Act("media:2", ActivityKind.AgentSession)));
        provider.Emit(new ActivityEnded("media:2"));

        provider.Fail(new InvalidOperationException("session manager died"));
        await h.WaitForBackoff(provider, 1);

        h.Events.OfType<ActivityEnded>().Select(e => e.ActivityId).Should().Equal("media:2", "media");
        provider.StopCount.Should().Be(1, "the failed instance is stopped before it is restarted");

        h.Time.Advance(TimeSpan.FromSeconds(1));
        await h.WaitForState(provider, ProviderRunState.Running);
        provider.StartCount.Should().Be(2);

        provider.Emit(new ActivityStarted(Act("media", ActivityKind.AgentSession)));
        h.Events[^1].Should().BeOfType<ActivityStarted>("the restarted provider's events flow again");
    }

    [Fact]
    public async Task A_stream_that_completes_unexpectedly_counts_as_a_failure()
    {
        var provider = new FakeProvider(ActivityKind.AgentSession);
        await using var h = new SupervisorHarness(provider);
        h.Supervisor.Start();
        await h.WaitForState(provider, ProviderRunState.Running);

        provider.Complete();

        await h.WaitForBackoff(provider, 1);
    }

    [Fact]
    public async Task Backoff_resets_after_the_provider_has_been_healthy_for_a_while()
    {
        var provider = new FakeProvider(ActivityKind.AgentSession) { FailStartTimes = 2 };
        await using var h = new SupervisorHarness(provider);
        h.Supervisor.Start();

        await h.WaitForBackoff(provider, 1);
        h.Time.Advance(TimeSpan.FromSeconds(1));
        await h.WaitForBackoff(provider, 2);
        h.Time.Advance(TimeSpan.FromSeconds(2));
        await h.WaitForState(provider, ProviderRunState.Running);

        h.Time.Advance(TimeSpan.FromMinutes(5)); // healthy for a long time
        provider.Fail(new InvalidOperationException("late failure"));

        var retryAt = await h.WaitForBackoff(provider, 3);
        (retryAt - h.Time.GetUtcNow()).Should().Be(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task One_failing_provider_does_not_affect_the_others()
    {
        var broken = new FakeProvider(ActivityKind.AgentSession) { FailStartTimes = int.MaxValue };
        var fine = new FakeProvider(ActivityKind.Media);
        await using var h = new SupervisorHarness(broken, fine);

        h.Supervisor.Start();
        await h.WaitForBackoff(broken, 1);
        await h.WaitForState(fine, ProviderRunState.Running);

        fine.Emit(new ActivityStarted(Act("timer", ActivityKind.Media)));

        h.Events.OfType<ActivityStarted>().Should().ContainSingle().Which.Activity.Id.Should().Be("timer");
    }

    [Fact]
    public async Task Unavailable_providers_are_not_started()
    {
        var missing = new FakeProvider(ActivityKind.AgentSession) { Available = false };
        await using var h = new SupervisorHarness(missing);

        h.Supervisor.Start();
        await h.WaitForState(missing, ProviderRunState.Unavailable);

        missing.StartCount.Should().Be(0);
    }

    [Fact]
    public async Task Stop_stops_every_provider_ends_their_activities_and_cancels_pending_restarts()
    {
        var healthy = new FakeProvider(ActivityKind.Media);
        var broken = new FakeProvider(ActivityKind.AgentSession) { FailStartTimes = int.MaxValue };
        await using var h = new SupervisorHarness(healthy, broken);
        h.Supervisor.Start();
        await h.WaitForState(healthy, ProviderRunState.Running);
        await h.WaitForBackoff(broken, 1);
        healthy.Emit(new ActivityStarted(Act("timer", ActivityKind.Media)));

        await h.Supervisor.StopAsync();

        healthy.StopCount.Should().Be(1);
        h.Events.OfType<ActivityEnded>().Should().ContainSingle().Which.ActivityId.Should().Be("timer");
        h.Supervisor.GetStatus(healthy)!.State.Should().Be(ProviderRunState.Stopped);
        h.Supervisor.GetStatus(broken)!.State.Should().Be(ProviderRunState.Stopped);

        h.Time.Advance(TimeSpan.FromMinutes(2));
        broken.StartCount.Should().Be(1, "no restart after stop");
    }

    [Fact]
    public async Task A_provider_whose_stop_throws_does_not_break_the_restart()
    {
        var provider = new FakeProvider(ActivityKind.AgentSession) { FailStartTimes = 1, StopThrows = true };
        await using var h = new SupervisorHarness(provider);
        h.Supervisor.Start();

        await h.WaitForBackoff(provider, 1);
        h.Time.Advance(TimeSpan.FromSeconds(1));
        await h.WaitForState(provider, ProviderRunState.Running);
    }

    [Fact]
    public async Task Status_reports_the_last_error()
    {
        var provider = new FakeProvider(ActivityKind.AgentSession) { FailStartTimes = 1 };
        await using var h = new SupervisorHarness(provider);
        h.Supervisor.Start();
        await h.WaitForBackoff(provider, 1);

        h.Supervisor.GetStatus(provider)!.LastError.Should().Contain("start failed");
    }

    [Fact]
    public async Task Start_returns_without_waiting_for_a_slow_provider()
    {
        var slow = new FakeProvider(ActivityKind.AgentSession) { BlockStart = true };
        await using var h = new SupervisorHarness(slow);

        await Task.Run(h.Supervisor.Start).WaitAsync(WaitLimit);
        await h.WaitForState(slow, ProviderRunState.Starting);

        slow.ReleaseStart();
        await h.WaitForState(slow, ProviderRunState.Running);
    }

    [Fact]
    public async Task Commands_route_to_the_provider_that_owns_the_activity()
    {
        var real = new FakeProvider(ActivityKind.AgentSession);
        var fake = new FakeProvider(ActivityKind.AgentSession);
        await using var h = new SupervisorHarness(real, fake);
        h.Supervisor.Start();
        await h.WaitForState(real, ProviderRunState.Running);
        await h.WaitForState(fake, ProviderRunState.Running);
        real.Emit(new ActivityStarted(Act("media", ActivityKind.AgentSession)));
        fake.Emit(new ActivityStarted(Act("media:fake", ActivityKind.AgentSession)));

        var command = new TestCommand();
        (await h.Supervisor.ExecuteAsync("media:fake", command)).Should().BeTrue();

        fake.Commands.Should().ContainSingle().Which.Should().BeSameAs(command);
        real.Commands.Should().BeEmpty();
    }

    [Fact]
    public async Task Commands_for_an_unknown_or_ended_activity_are_dropped()
    {
        var media = new FakeProvider(ActivityKind.AgentSession);
        await using var h = new SupervisorHarness(media);
        h.Supervisor.Start();
        await h.WaitForState(media, ProviderRunState.Running);
        media.Emit(new ActivityStarted(Act("media", ActivityKind.AgentSession)));
        media.Emit(new ActivityEnded("media"));

        (await h.Supervisor.ExecuteAsync("media", new TestCommand())).Should().BeFalse();
        (await h.Supervisor.ExecuteAsync("nope", new TestCommand())).Should().BeFalse();
        media.Commands.Should().BeEmpty();
    }

    [Fact]
    public async Task A_command_that_throws_is_contained()
    {
        var media = new FakeProvider(ActivityKind.AgentSession) { CommandThrows = true };
        await using var h = new SupervisorHarness(media);
        h.Supervisor.Start();
        await h.WaitForState(media, ProviderRunState.Running);
        media.Emit(new ActivityStarted(Act("media", ActivityKind.AgentSession)));

        (await h.Supervisor.ExecuteAsync("media", new TestCommand())).Should().BeFalse();
        h.Supervisor.GetStatus(media)!.State.Should().Be(ProviderRunState.Running, "a failed command is not a provider failure");
    }

    [Fact]
    public async Task Restart_stops_and_starts_and_rechecks_availability()
    {
        var transfers = new FakeProvider(ActivityKind.AgentSession) { Available = false };
        await using var h = new SupervisorHarness(transfers);
        h.Supervisor.Start();
        await h.WaitForState(transfers, ProviderRunState.Unavailable);

        transfers.Available = true; // e.g. the user turned the beta on
        await h.Supervisor.RestartAsync(ActivityKind.AgentSession);
        await h.WaitForState(transfers, ProviderRunState.Running);
        transfers.StartCount.Should().Be(1);

        transfers.Emit(new ActivityStarted(Act("transfers", ActivityKind.AgentSession)));
        await h.Supervisor.RestartAsync(ActivityKind.AgentSession);
        await h.WaitForState(transfers, ProviderRunState.Running);

        transfers.StartCount.Should().Be(2);
        transfers.StopCount.Should().Be(1);
        h.Events.OfType<ActivityEnded>().Select(e => e.ActivityId).Should().Equal("transfers");
    }

    private sealed record TestCommand : ActivityCommand;

    private static Activity Act(string id, ActivityKind kind) =>
        new(id, kind, new TestState(), false, DateTimeOffset.UnixEpoch);

    // ---- Fakes ----

    private sealed class FakeProvider(ActivityKind kind) : IActivityProvider
    {
        private readonly object _gate = new();
        private readonly TaskCompletionSource _startGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private EventSubject<ActivityEvent> _events = new();
        private int _startCount;
        private int _stopCount;

        public ActivityKind Kind { get; } = kind;

        public bool Available { get; set; } = true;

        public int FailStartTimes { get; set; }

        public bool StopThrows { get; init; }

        public bool BlockStart { get; init; }

        public int StartCount => Volatile.Read(ref _startCount);

        public int StopCount => Volatile.Read(ref _stopCount);

        public bool IsAvailable => Available;

        public IObservable<ActivityEvent> Events
        {
            get
            {
                lock (_gate)
                {
                    return _events;
                }
            }
        }

        public async Task StartAsync(CancellationToken ct)
        {
            var attempt = Interlocked.Increment(ref _startCount);
            if (BlockStart)
            {
                await _startGate.Task.WaitAsync(ct);
            }

            if (attempt <= FailStartTimes)
            {
                throw new InvalidOperationException($"start failed (attempt {attempt})");
            }

        }

        public Task StopAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref _stopCount);

            // A stopped provider gives you a fresh stream on its next run, like a real one would.
            lock (_gate)
            {
                _events = new EventSubject<ActivityEvent>();
            }

            return StopThrows ? throw new InvalidOperationException("stop failed") : Task.CompletedTask;
        }

        public bool CommandThrows { get; init; }

        public List<ActivityCommand> Commands { get; } = [];

        public Task ExecuteAsync(ActivityCommand command, CancellationToken ct)
        {
            lock (Commands)
            {
                Commands.Add(command);
            }

            return CommandThrows ? throw new InvalidOperationException("command failed") : Task.CompletedTask;
        }

        public void Emit(ActivityEvent evt) => Current.OnNext(evt);

        public void Fail(Exception ex) => Current.OnError(ex);

        public void Complete() => Current.OnCompleted();

        public void ReleaseStart() => _startGate.TrySetResult();

        private EventSubject<ActivityEvent> Current
        {
            get
            {
                lock (_gate)
                {
                    return _events;
                }
            }
        }
    }

    private sealed class SupervisorHarness : IAsyncDisposable
    {
        private readonly List<ProviderStatus> _statuses = [];
        private readonly List<ActivityEvent> _events = [];
        private readonly IDisposable _statusSub;
        private readonly IDisposable _eventSub;
        private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public SupervisorHarness(params FakeProvider[] providers)
        {
            Time = new FakeTimeProvider();
            Supervisor = new ProviderSupervisor(providers, Time, NullLogger<ProviderSupervisor>.Instance);
            _eventSub = Supervisor.Events.Subscribe(new DelegateObserver<ActivityEvent>(e =>
            {
                lock (_events)
                {
                    _events.Add(e);
                }
            }));
            _statusSub = Supervisor.StatusChanges.Subscribe(new DelegateObserver<ProviderStatus>(s =>
            {
                lock (_statuses)
                {
                    _statuses.Add(s);
                }

                Signal();
            }));
        }

        public FakeTimeProvider Time { get; }

        public ProviderSupervisor Supervisor { get; }

        public IReadOnlyList<ActivityEvent> Events
        {
            get
            {
                lock (_events)
                {
                    return [.. _events];
                }
            }
        }

        public Task WaitForState(IActivityProvider provider, ProviderRunState state) =>
            WaitUntil(() => Supervisor.GetStatus(provider)?.State == state, $"{state}");

        /// <summary>
        /// Waits until the provider is backing off for the <paramref name="restart"/>-th time, then gives you the retry
        /// time.
        /// </summary>
        public async Task<DateTimeOffset> WaitForBackoff(IActivityProvider provider, int restart)
        {
            await WaitUntil(
                () => Supervisor.GetStatus(provider) is { State: ProviderRunState.BackingOff } s && s.Failures == restart,
                $"backoff #{restart}");
            return Supervisor.GetStatus(provider)!.NextRetryAt!.Value;
        }

        private async Task WaitUntil(Func<bool> condition, string what)
        {
            var deadline = DateTime.UtcNow + WaitLimit;
            while (!condition())
            {
                var changed = Volatile.Read(ref _changed).Task;
                if (condition())
                {
                    return;
                }

                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    throw new TimeoutException($"Timed out waiting for {what}");
                }

                await Task.WhenAny(changed, Task.Delay(remaining));
            }
        }

        private void Signal()
        {
            var old = Interlocked.Exchange(ref _changed, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            old.TrySetResult();
        }

        public async ValueTask DisposeAsync()
        {
            await Supervisor.DisposeAsync();
            _statusSub.Dispose();
            _eventSub.Dispose();
        }
    }
}
