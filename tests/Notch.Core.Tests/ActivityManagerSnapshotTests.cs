using Notch.Core.Activities;
using Notch.Core.Manager;
using Notch.Core.Reactive;
using Microsoft.Extensions.Time.Testing;
using static Notch.Core.Activities.ActivityKind;
using static Notch.Core.Tests.ManagerHarness;

namespace Notch.Core.Tests;

public sealed class ActivityManagerSnapshotTests
{
    [Fact]
    public void New_subscribers_get_the_current_snapshot_immediately()
    {
        using var h = new ManagerHarness();
        h.Start("agent:claude:a", AgentSession, Busy);

        var received = new List<NotchSnapshot>();
        using var sub = h.Manager.Snapshots.Subscribe(new DelegateObserver<NotchSnapshot>(received.Add));

        received.Should().ContainSingle().Which.Primary!.Id.Should().Be("agent:claude:a");
    }

    [Fact]
    public void Identical_snapshots_are_not_emitted_twice()
    {
        using var h = new ManagerHarness();
        h.Start("agent:claude:a", AgentSession, Busy);
        var count = h.Snapshots.Count;

        h.Manager.HoverEnd(); // does nothing
        h.Manager.Escape();   // does nothing

        h.Snapshots.Should().HaveCount(count);
    }

    [Fact]
    public void Primary_updates_are_emitted_with_the_new_payload()
    {
        using var h = new ManagerHarness();
        h.Start("agent:claude:a", AgentSession, new TestState("a"));
        h.Update("agent:claude:a", AgentSession, new TestState("b"));

        ((TestState)h.Now.Primary!.State).Label.Should().Be("b");
    }

    [Fact]
    public void Disposed_subscription_stops_receiving()
    {
        using var h = new ManagerHarness();
        var received = new List<NotchSnapshot>();
        var sub = h.Manager.Snapshots.Subscribe(new DelegateObserver<NotchSnapshot>(received.Add));
        sub.Dispose();

        h.Start("agent:claude:a", AgentSession, Busy);

        received.Should().ContainSingle("only the initial snapshot");
    }

    [Fact]
    public void An_observer_that_calls_back_into_the_manager_sees_ordered_snapshots_and_does_not_deadlock()
    {
        using var h = new ManagerHarness();
        var seen = new List<NotchState>();
        using var sub = h.Manager.Snapshots.Subscribe(new DelegateObserver<NotchSnapshot>(s =>
        {
            seen.Add(s.State);
            if (s.State == NotchState.Compact)
            {
                h.Manager.Click(); // calls back in from inside OnNext
            }
        }));

        h.Start("agent:claude:a", AgentSession, Busy);

        seen.Should().Equal(NotchState.Hidden, NotchState.Compact, NotchState.Expanded);
    }

    [Fact]
    public void A_throwing_observer_does_not_break_other_observers_or_the_manager()
    {
        using var h = new ManagerHarness();
        using var bad = h.Manager.Snapshots.Subscribe(new DelegateObserver<NotchSnapshot>(_ => throw new InvalidOperationException("boom")));
        var good = new List<NotchSnapshot>();
        using var ok = h.Manager.Snapshots.Subscribe(new DelegateObserver<NotchSnapshot>(good.Add));

        h.Start("done", AgentSession, Idle);
        h.Start("busy", AgentSession, Busy);

        good.Last().Primary!.Id.Should().Be("busy");
    }

    [Fact]
    public async Task Concurrent_events_and_intents_leave_a_consistent_final_state()
    {
        using var h = new ManagerHarness();
        var tasks = Enumerable.Range(0, 8).Select(t => Task.Run(() =>
        {
            for (var i = 0; i < 200; i++)
            {
                var id = $"agent:claude:{t}:{i}";
                h.Start(id, AgentSession);
                h.Manager.Hover();
                h.Manager.HoverEnd();
                h.Manager.Scroll(1);
                h.End(id);
            }
        }));

        await Task.WhenAll(tasks);

        h.Now.State.Should().Be(NotchState.Hidden);
        h.Now.Primary.Should().BeNull();
        h.Now.Others.Should().BeEmpty();
    }

    [Fact]
    public void Disposing_the_manager_completes_subscribers_and_stops_listening()
    {
        var events = new EventSubject<ActivityEvent>();
        var time = new FakeTimeProvider();
        var manager = new ActivityManager(events, time, NotchTimings.Default);
        var completed = false;
        using var sub = manager.Snapshots.Subscribe(new DelegateObserver<NotchSnapshot>(_ => { }, onCompleted: () => completed = true));

        manager.Dispose();
        events.OnNext(new ActivityStarted(new Activity("agent:claude:a", AgentSession, Busy, false, time.GetUtcNow())));

        completed.Should().BeTrue();
        manager.Current.State.Should().Be(NotchState.Hidden);
    }
}
