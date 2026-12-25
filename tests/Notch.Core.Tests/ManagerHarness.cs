using Notch.Core.Activities;
using Notch.Core.Agents;
using Notch.Core.Manager;
using Notch.Core.Reactive;
using Microsoft.Extensions.Time.Testing;

namespace Notch.Core.Tests;

internal sealed record TestState(string Label = "") : ActivityState;


/// <summary>A manager + fake clock + event source + something that records every snapshot.</summary>
internal sealed class ManagerHarness : IDisposable
{
    private readonly EventSubject<ActivityEvent> _events = new();
    private readonly List<NotchSnapshot> _snapshots = [];
    private readonly IDisposable _subscription;

    public ManagerHarness(NotchTimings? timings = null)
    {
        Time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero));
        Timings = timings ?? NotchTimings.Default;
        Manager = new ActivityManager(_events, Time, Timings);
        _subscription = Manager.Snapshots.Subscribe(new DelegateObserver<NotchSnapshot>(s =>
        {
            lock (_snapshots)
            {
                _snapshots.Add(s);
            }
        }));
    }

    public FakeTimeProvider Time { get; }

    public NotchTimings Timings { get; }

    public ActivityManager Manager { get; }

    public NotchSnapshot Now => Manager.Current;

    public IReadOnlyList<NotchSnapshot> Snapshots
    {
        get
        {
            lock (_snapshots)
            {
                return [.. _snapshots];
            }
        }
    }

    /// <summary>An agent session at work, so it ranks above an idle one.</summary>
    public static ActivityState Busy => AgentTestState.With(AgentPhase.Editing);

    /// <summary>An agent session that finished its turn, so it ranks as idle.</summary>
    public static ActivityState Idle => AgentTestState.With(AgentPhase.Done);

    public Activity Make(string id, ActivityKind kind, ActivityState? state = null, bool urgent = false) =>
        new(id, kind, state ?? new TestState(), urgent, Time.GetUtcNow());

    public Activity Start(string id, ActivityKind kind, ActivityState? state = null, bool urgent = false)
    {
        var a = Make(id, kind, state, urgent);
        _events.OnNext(new ActivityStarted(a));
        return a;
    }

    public Activity Update(string id, ActivityKind kind, ActivityState? state = null, bool urgent = false)
    {
        var a = Make(id, kind, state, urgent);
        _events.OnNext(new ActivityUpdated(a));
        return a;
    }

    public void End(string id) => _events.OnNext(new ActivityEnded(id));

    public void Advance(TimeSpan by) => Time.Advance(by);

    public void Advance(int milliseconds) => Time.Advance(TimeSpan.FromMilliseconds(milliseconds));

    public void Seconds(double s) => Time.Advance(TimeSpan.FromSeconds(s));

    public void Dispose()
    {
        _subscription.Dispose();
        Manager.Dispose();
    }
}
