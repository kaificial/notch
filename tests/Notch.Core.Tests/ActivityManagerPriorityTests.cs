using Notch.Core.Manager;
using static Notch.Core.Activities.ActivityKind;
using static Notch.Core.Tests.ManagerHarness;

namespace Notch.Core.Tests;

public sealed class ActivityManagerPriorityTests
{

    [Fact]
    public void Urgent_activities_rank_most_recent_first()
    {
        using var h = new ManagerHarness();
        h.Start("older", AgentSession, urgent: true);
        h.Seconds(5);
        h.Start("newer", AgentSession, urgent: true);

        h.Now.Primary!.Id.Should().Be("newer");
        h.Now.Secondary!.Id.Should().Be("older");
    }









    [Fact]
    public void Equal_rank_activities_keep_arrival_order_so_progress_updates_do_not_reshuffle()
    {
        using var h = new ManagerHarness();
        h.Start("agent:claude:a", AgentSession);
        h.Start("agent:claude:b", AgentSession);
        h.Seconds(1);
        h.Update("agent:claude:b", AgentSession, new TestState("50%"));

        h.Now.Primary!.Id.Should().Be("agent:claude:a");
        h.Now.Secondary!.Id.Should().Be("agent:claude:b");
    }

    [Fact]
    public void Update_for_unknown_activity_is_treated_as_start()
    {
        using var h = new ManagerHarness();
        h.Update("agent:claude:a", AgentSession, Busy);

        h.Now.State.Should().Be(NotchState.Compact);
        h.Now.Primary!.Id.Should().Be("agent:claude:a");
    }

    [Fact]
    public void Ended_for_unknown_activity_is_ignored()
    {
        using var h = new ManagerHarness();
        h.End("nope");

        h.Now.State.Should().Be(NotchState.Hidden);
        h.Snapshots.Should().ContainSingle();
    }

    // ---- Split selection ----

    [Fact]
    public void Secondary_is_the_best_ranked_other_and_others_hold_the_rest()
    {
        using var h = new ManagerHarness();
        h.Start("agent:codex:b", AgentSession, Busy);
        h.Start("agent:claude:a", AgentSession, Busy);
        h.Start("agent:grok:c", AgentSession);

        h.Now.Primary!.Id.Should().Be("agent:codex:b");
        h.Now.Secondary!.Id.Should().Be("agent:claude:a");
        h.Now.Others.Should().ContainSingle().Which.Id.Should().Be("agent:grok:c");
    }

    [Fact]
    public void Single_activity_has_no_secondary()
    {
        using var h = new ManagerHarness();
        h.Start("agent:claude:a", AgentSession, Busy);

        h.Now.Secondary.Should().BeNull();
        h.Now.Others.Should().BeEmpty();
    }


    [Fact]
    public void A_busy_agent_ranks_above_an_idle_one_whatever_the_arrival_order()
    {
        using var h = new ManagerHarness();
        h.Start("agent:claude:done", AgentSession, Idle);
        h.Start("agent:claude:busy", AgentSession, Busy);

        h.Now.Primary!.Id.Should().Be("agent:claude:busy");
        h.Now.Secondary!.Id.Should().Be("agent:claude:done");
    }

    [Fact]
    public void Media_is_never_a_candidate_and_keeps_the_notch_hidden_on_its_own()
    {
        using var h = new ManagerHarness();
        h.Start("media", Media);

        h.Now.State.Should().Be(NotchState.Hidden);
        h.Now.Primary.Should().BeNull();
    }
}
