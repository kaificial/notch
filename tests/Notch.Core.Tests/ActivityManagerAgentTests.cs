using Notch.Core.Activities;
using Notch.Core.Agents;
using Notch.Core.Collections;
using Notch.Core.Manager;

namespace Notch.Core.Tests;

internal sealed record AgentTestState(AgentSession Session) : ActivityState, IAgentState
{
    public static AgentTestState With(AgentPhase phase, AgentRequest? pending = null)
    {
        var at = DateTimeOffset.UnixEpoch;
        return new(new AgentSession(
            "s1",
            "lintel",
            @"C:\src\lintel",
            null,
            new AgentNode(AgentNode.MainId, null, new AgentStep(phase, phase.ToString(), at), at),
            new EquatableList<AgentNode>([]),
            new EquatableList<AgentTask>([]),
            pending,
            null,
            at,
            at,
            at));
    }
}

/// <summary>Agent sessions: ranking, and the held card.</summary>
public sealed class ActivityManagerAgentTests
{
    private static readonly PermissionAsk Ask = new(
        "r1", "Bash", "wants to run", "git push", new EquatableList<RiskSpan>([]), false);

    [Fact]
    public void A_working_session_ranks_above_one_that_is_done()
    {
        using var h = new ManagerHarness();
        h.Start("agent:codex:s0", ActivityKind.AgentSession, AgentTestState.With(AgentPhase.Done));
        h.Start("agent:claude:s1", ActivityKind.AgentSession, AgentTestState.With(AgentPhase.Editing));

        h.Now.Primary!.Id.Should().Be("agent:claude:s1");
    }

    [Fact]
    public void Two_finished_sessions_keep_arrival_order()
    {
        using var h = new ManagerHarness();
        h.Start("agent:claude:s1", ActivityKind.AgentSession, AgentTestState.With(AgentPhase.Done));
        h.Start("agent:grok:s2", ActivityKind.AgentSession, AgentTestState.With(AgentPhase.Done));

        h.Now.Primary!.Id.Should().Be("agent:claude:s1");
        h.Now.Secondary!.Id.Should().Be("agent:grok:s2");
    }

    [Fact]
    public void An_open_permission_card_does_not_collapse_on_idle()
    {
        using var h = new ManagerHarness();
        h.Start("agent:claude:s1", ActivityKind.AgentSession, AgentTestState.With(AgentPhase.Running, Ask), urgent: true);
        h.Manager.Open("agent:claude:s1");
        h.Manager.HoverEnd();

        h.Advance(h.Timings.ExpandedIdle * 10);

        h.Now.State.Should().Be(NotchState.Expanded, "the agent is blocked until the user answers");
        h.Now.Primary!.Id.Should().Be("agent:claude:s1");
    }

    [Fact]
    public void Once_answered_the_card_collapses_on_idle_again()
    {
        using var h = new ManagerHarness();
        h.Start("agent:claude:s1", ActivityKind.AgentSession, AgentTestState.With(AgentPhase.Running, Ask), urgent: true);
        h.Manager.Open("agent:claude:s1");
        h.Manager.HoverEnd();
        h.Update("agent:claude:s1", ActivityKind.AgentSession, AgentTestState.With(AgentPhase.Running));

        h.Advance(h.Timings.ExpandedIdle * 10);

        h.Now.State.Should().Be(NotchState.Compact);
    }

    private const string Session = "agent:claude:s1";

    /// <summary>A manager with the agent list and something playing.</summary>
    private static ManagerHarness WithTargets(int sessions, AgentPhase phase = AgentPhase.Editing, AgentRequest? pending = null)
    {
        var h = new ManagerHarness();
        h.Start("media", ActivityKind.Media, new TestState());
        h.Start(AgentRosterState.ActivityId, ActivityKind.AgentRoster, Roster(sessions, phase, pending));
        return h;
    }

    private static AgentRosterState Roster(int sessions, AgentPhase phase = AgentPhase.Editing, AgentRequest? pending = null) => AgentRosterState.From(
        Enumerable.Range(1, sessions).Select(i => new AgentRosterItem(AgentTestState.With(phase, pending).Session with { Id = "s" + i }, true, true, false)));

    [Fact]
    public void The_list_and_media_never_take_the_pill()
    {
        using var h = WithTargets(2);

        h.Now.Primary.Should().BeNull();
        h.Now.State.Should().Be(NotchState.Hidden);
    }

    [Fact]
    public void A_click_on_the_resting_notch_opens_the_empty_agent_list()
    {
        using var h = WithTargets(0);
        h.Manager.SetAlwaysShow(true);
        h.Now.State.Should().Be(NotchState.Resting);

        h.Manager.Click();

        h.Now.State.Should().Be(NotchState.Expanded);
        h.Now.Primary!.Id.Should().Be(AgentRosterState.ActivityId);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public void A_click_opens_the_agent_list_even_with_no_sessions(int sessions)
    {
        using var h = WithTargets(sessions);
        h.Start(Session, ActivityKind.AgentSession, AgentTestState.With(AgentPhase.Editing));

        h.Manager.Click();

        h.Now.State.Should().Be(NotchState.Expanded);
        h.Now.Primary!.Id.Should().Be(AgentRosterState.ActivityId);
    }

    [Fact]
    public void A_click_opens_a_waiting_card_first()
    {
        using var h = WithTargets(1);
        h.Start(Session, ActivityKind.AgentSession, AgentTestState.With(AgentPhase.Running, Ask), urgent: true);

        h.Manager.Click();

        h.Now.Primary!.Id.Should().Be(Session);
    }

    [Fact]
    public void The_list_can_be_opened_from_a_waiting_card_and_the_card_from_the_list()
    {
        using var h = WithTargets(1);
        h.Start(Session, ActivityKind.AgentSession, AgentTestState.With(AgentPhase.Running, Ask), urgent: true);
        h.Manager.Click();

        h.Manager.Open(AgentRosterState.ActivityId);
        h.Update(Session, ActivityKind.AgentSession, AgentTestState.With(AgentPhase.Running, Ask), urgent: true);
        h.Now.Primary!.Id.Should().Be(AgentRosterState.ActivityId);

        h.Manager.Open(Session);
        h.Now.Primary!.Id.Should().Be(Session);
    }

    [Fact]
    public void An_answered_card_gives_way_to_the_list()
    {
        using var h = WithTargets(1);
        h.Start(Session, ActivityKind.AgentSession, AgentTestState.With(AgentPhase.Running, Ask), urgent: true);
        h.Manager.Click();

        h.Update(Session, ActivityKind.AgentSession, AgentTestState.With(AgentPhase.Running));

        h.Now.State.Should().Be(NotchState.Expanded);
        h.Now.Primary!.Id.Should().Be(AgentRosterState.ActivityId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_hotkey_opens_the_list_from_an_empty_notch_and_closes_it(bool resting)
    {
        using var h = WithTargets(1, AgentPhase.Done);
        h.Manager.SetAlwaysShow(resting);

        h.Manager.Hotkey();
        h.Now.Primary!.Id.Should().Be(AgentRosterState.ActivityId);

        h.Manager.Hotkey();
        h.Now.State.Should().Be(resting ? NotchState.Resting : NotchState.Hidden);
    }

    [Fact]
    public void Nothing_opens_while_hidden_for_fullscreen()
    {
        using var h = WithTargets(1);
        h.Manager.FullscreenChanged(true);

        h.Manager.Hotkey();

        h.Now.State.Should().Be(NotchState.Hidden);
    }

    [Fact]
    public void The_list_puts_needs_you_first_then_working_then_waiting_then_done()
    {
        AgentRosterItem Item(string id, AgentPhase phase, bool quiet = false) => new(AgentTestState.With(phase).Session with { Id = id }, true, true, quiet);

        AgentRosterState.From([
            Item("done", AgentPhase.Done), Item("quiet", AgentPhase.Running, quiet: true), Item("waiting", AgentPhase.Waiting),
            Item("working", AgentPhase.Editing), Item("needs", AgentPhase.NeedsPermission)])
            .Items.Select(i => i.Session.Id).Should().Equal("needs", "working", "quiet", "waiting", "done");
    }
}
