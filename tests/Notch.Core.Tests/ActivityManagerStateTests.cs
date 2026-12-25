using Notch.Core.Manager;
using static Notch.Core.Activities.ActivityKind;
using static Notch.Core.Tests.ManagerHarness;

namespace Notch.Core.Tests;

public sealed class ActivityManagerStateTests
{
    [Fact]
    public void Hover_never_grows_the_pill()
    {
        using var h = new ManagerHarness();
        h.Start("agent:claude:a", AgentSession, Busy);

        h.Manager.Hover();
        h.Seconds(10);
        h.Now.State.Should().Be(NotchState.Compact, "the pill grows only on click");

        h.Manager.Click();
        h.Now.State.Should().Be(NotchState.Expanded);
    }

    private static ManagerHarness WithSession()
    {
        var h = new ManagerHarness();
        h.Start("agent:claude:a", AgentSession, Busy);
        return h;
    }

    private static void Reach(ManagerHarness h, NotchState target)
    {
        switch (target)
        {
            case NotchState.Peek:
                // A request peeks through fullscreen, and then the pointer keeps it open once fullscreen is over.
                h.Manager.FullscreenChanged(true);
                h.Update("agent:claude:a", AgentSession, Busy, urgent: true);
                h.Manager.Hover();
                h.Manager.FullscreenChanged(false);
                h.Update("agent:claude:a", AgentSession, Busy);
                h.Seconds(NotchTimings.Default.SuppressedUrgentPeek.TotalSeconds); // the request's own peek is over
                break;
            case NotchState.Expanded:
                h.Manager.Click();
                break;
        }

        h.Now.State.Should().Be(target);
    }

    // ---- Hidden <-> Compact ----

    [Fact]
    public void Starts_hidden_and_goes_compact_when_an_activity_starts()
    {
        using var h = new ManagerHarness();
        h.Now.State.Should().Be(NotchState.Hidden);

        h.Start("agent:claude:a", AgentSession, Busy);

        h.Now.State.Should().Be(NotchState.Compact);
    }

    [Fact]
    public void Goes_hidden_when_the_last_activity_ends()
    {
        using var h = WithSession();
        h.End("agent:claude:a");

        h.Now.State.Should().Be(NotchState.Hidden);
        h.Now.Primary.Should().BeNull();
    }

    [Theory]
    [InlineData(NotchState.Compact)]
    [InlineData(NotchState.Peek)]
    [InlineData(NotchState.Expanded)]
    public void No_activities_means_hidden_from_every_state(NotchState from)
    {
        using var h = WithSession();
        Reach(h, from);

        h.End("agent:claude:a");

        h.Now.State.Should().Be(NotchState.Hidden);
    }

    [Fact]
    public void Hover_while_hidden_does_nothing()
    {
        using var h = new ManagerHarness();
        h.Manager.Hover();
        h.Advance(1000);

        h.Now.State.Should().Be(NotchState.Hidden);
    }

    // ---- Peek exits ----

    [Fact]
    public void Peek_returns_to_compact_4_seconds_after_the_pointer_leaves()
    {
        using var h = WithSession();
        Reach(h, NotchState.Peek);
        h.Manager.HoverEnd();

        h.Advance(h.Timings.PeekLeaveDelay - TimeSpan.FromMilliseconds(1));
        h.Now.State.Should().Be(NotchState.Peek);

        h.Advance(1);
        h.Now.State.Should().Be(NotchState.Compact);
    }

    [Fact]
    public void Peek_stays_while_the_pointer_is_over_it()
    {
        using var h = WithSession();
        Reach(h, NotchState.Peek);
        h.Seconds(60);

        h.Now.State.Should().Be(NotchState.Peek);
    }

    [Fact]
    public void Returning_the_pointer_cancels_the_leave_countdown()
    {
        using var h = WithSession();
        Reach(h, NotchState.Peek);
        h.Manager.HoverEnd();
        h.Seconds(3);
        h.Manager.Hover();
        h.Seconds(10);

        h.Now.State.Should().Be(NotchState.Peek);
    }

    [Fact]
    public void Click_expands_from_compact_and_from_peek()
    {
        using var h = WithSession();
        h.Manager.Click();
        h.Now.State.Should().Be(NotchState.Expanded);

        using var h2 = WithSession();
        Reach(h2, NotchState.Peek);
        h2.Manager.Click();
        h2.Now.State.Should().Be(NotchState.Expanded);
    }

    [Fact]
    public void Hotkey_expands_from_compact_and_peek_and_toggles_back_from_expanded()
    {
        using var h = WithSession();
        h.Manager.Hotkey();
        h.Now.State.Should().Be(NotchState.Expanded);

        h.Manager.Hotkey();
        h.Now.State.Should().Be(NotchState.Compact);

        using var h2 = WithSession();
        Reach(h2, NotchState.Peek);
        h2.Manager.Hotkey();
        h2.Now.State.Should().Be(NotchState.Expanded);
    }

    [Fact]
    public void Click_and_hotkey_do_nothing_while_hidden()
    {
        using var h = new ManagerHarness();
        h.Manager.Click();
        h.Manager.Hotkey();

        h.Now.State.Should().Be(NotchState.Hidden);
    }

    [Fact]
    public void Escape_and_outside_click_collapse_expanded()
    {
        using var h = WithSession();
        h.Manager.Click();
        h.Manager.Escape();
        h.Now.State.Should().Be(NotchState.Compact);

        h.Manager.Click();
        h.Manager.OutsideClick();
        h.Now.State.Should().Be(NotchState.Compact);
    }

    [Fact]
    public void Escape_and_outside_click_do_nothing_when_not_expanded()
    {
        using var h = WithSession();
        Reach(h, NotchState.Peek);
        h.Manager.Escape();
        h.Manager.OutsideClick();

        h.Now.State.Should().Be(NotchState.Peek);
    }

    [Fact]
    public void Expanded_collapses_after_8_seconds_with_no_pointer_and_no_input()
    {
        using var h = WithSession();
        h.Manager.Hotkey();

        h.Advance(h.Timings.ExpandedIdle - TimeSpan.FromMilliseconds(1));
        h.Now.State.Should().Be(NotchState.Expanded);

        h.Advance(1);
        h.Now.State.Should().Be(NotchState.Compact);
    }

    [Fact]
    public void Expanded_does_not_idle_out_while_the_pointer_is_over_it()
    {
        using var h = WithSession();
        h.Manager.Hover();
        h.Manager.Click();
        h.Seconds(60);

        h.Now.State.Should().Be(NotchState.Expanded);
    }

    [Fact]
    public void Idle_countdown_starts_when_the_pointer_leaves_expanded()
    {
        using var h = WithSession();
        h.Manager.Hover();
        h.Manager.Click();
        h.Seconds(30);
        h.Manager.HoverEnd();

        h.Seconds(7.9);
        h.Now.State.Should().Be(NotchState.Expanded);

        h.Seconds(0.1);
        h.Now.State.Should().Be(NotchState.Compact);
    }

    [Fact]
    public void Input_inside_expanded_resets_the_idle_countdown()
    {
        using var h = WithSession();
        h.Manager.Hotkey();
        h.Seconds(6);
        h.Manager.Click();
        h.Seconds(6);

        h.Now.State.Should().Be(NotchState.Expanded);

        h.Seconds(2);
        h.Now.State.Should().Be(NotchState.Compact);
    }

    [Fact]
    public void Scroll_inside_expanded_counts_as_input_and_does_not_cycle()
    {
        using var h = new ManagerHarness();
        h.Start("agent:codex:b", AgentSession, Busy);
        h.Start("agent:claude:a", AgentSession, Busy);
        h.Manager.Hotkey();
        h.Seconds(6);
        h.Manager.Scroll(1);
        h.Seconds(6);

        h.Now.State.Should().Be(NotchState.Expanded);
        h.Now.Primary!.Id.Should().Be("agent:codex:b");
    }

    [Fact]
    public void Expanded_keeps_showing_the_same_primary_even_when_priority_changes()
    {
        using var h = new ManagerHarness();
        h.Start("done", AgentSession, Idle);
        h.Manager.Hotkey();

        h.Start("busy", AgentSession, Busy);

        h.Now.Primary!.Id.Should().Be("done");
        h.Now.Secondary!.Id.Should().Be("busy");

        h.Manager.Escape();
        h.Now.Primary!.Id.Should().Be("busy");
    }

    // ---- Manual pin (scroll) ----

    [Fact]
    public void Scroll_cycles_primary_through_the_ranked_list_in_both_directions()
    {
        using var h = new ManagerHarness();
        h.Start("agent:codex:b", AgentSession, Busy);
        h.Start("agent:claude:a", AgentSession, Busy);
        h.Start("agent:grok:c", AgentSession);

        h.Manager.Scroll(1);
        h.Now.Primary!.Id.Should().Be("agent:claude:a");
        h.Manager.Scroll(1);
        h.Now.Primary!.Id.Should().Be("agent:grok:c");
        h.Manager.Scroll(1);
        h.Now.Primary!.Id.Should().Be("agent:codex:b", "it wraps around");
        h.Manager.Scroll(-1);
        h.Now.Primary!.Id.Should().Be("agent:grok:c");
    }

    [Fact]
    public void Pin_puts_an_activity_in_front_until_something_urgent_arrives()
    {
        using var h = new ManagerHarness();
        h.Start("agent:codex:b", AgentSession, Busy);
        h.Start("agent:claude:a", AgentSession, Busy);

        h.Manager.Pin("agent:claude:gone");
        h.Now.Primary!.Id.Should().Be("agent:codex:b", "there is nothing to pin");
        h.Manager.Pin("agent:claude:a");
        h.Now.Primary!.Id.Should().Be("agent:claude:a");

        h.Start("agent:grok:c", AgentSession, urgent: true);
        h.Now.Primary!.Id.Should().Be("agent:grok:c");
    }

    // ---- Touchpad swipe ----

    [Fact]
    public void Swipe_cycles_both_ways_and_stops_at_the_ends()
    {
        using var h = new ManagerHarness();
        h.Start("agent:codex:b", AgentSession, Busy);
        h.Start("agent:claude:a", AgentSession, Busy);
        h.Start("agent:grok:c", AgentSession);

        h.Manager.Swipe(-1).Should().BeFalse("already at the first activity");
        h.Now.Primary!.Id.Should().Be("agent:codex:b");

        h.Manager.Swipe(1).Should().BeTrue();
        h.Manager.Swipe(1).Should().BeTrue();
        h.Now.Primary!.Id.Should().Be("agent:grok:c");

        h.Manager.Swipe(1).Should().BeFalse("swipe does not wrap: the view rubber-bands");
        h.Now.Primary!.Id.Should().Be("agent:grok:c");

        h.Manager.Swipe(-1).Should().BeTrue();
        h.Now.Primary!.Id.Should().Be("agent:claude:a");
    }

    [Fact]
    public void Swipe_does_nothing_with_one_candidate_in_expanded_or_while_suppressed()
    {
        using var h = new ManagerHarness();
        h.Start("agent:codex:b", AgentSession, Busy);
        h.Manager.Swipe(1).Should().BeFalse();

        h.Start("agent:claude:a", AgentSession, Busy);
        h.Manager.Click();
        h.Manager.Swipe(1).Should().BeFalse();
        h.Now.Primary!.Id.Should().Be("agent:codex:b");

        h.Manager.Escape();
        h.Manager.FullscreenChanged(true);
        h.Manager.Swipe(1).Should().BeFalse();
    }

    [Fact]
    public void Scroll_works_in_peek_too()
    {
        using var h = new ManagerHarness();
        h.Start("agent:codex:b", AgentSession, Busy);
        h.Start("agent:claude:a", AgentSession, Busy);
        Reach(h, NotchState.Peek);

        h.Manager.Scroll(1);

        h.Now.State.Should().Be(NotchState.Peek);
        h.Now.Primary!.Id.Should().Be("agent:claude:a");
    }

    [Fact]
    public void Pinned_primary_wins_over_priority_until_30_seconds_pass()
    {
        using var h = new ManagerHarness();
        h.Start("agent:codex:b", AgentSession, Busy);
        h.Start("agent:claude:a", AgentSession, Busy);
        h.Manager.Scroll(1);

        h.Advance(h.Timings.ManualPin - TimeSpan.FromMilliseconds(1));
        h.Now.Primary!.Id.Should().Be("agent:claude:a");

        h.Advance(1);
        h.Now.Primary!.Id.Should().Be("agent:codex:b");
    }

    [Fact]
    public void Scrolling_again_restarts_the_pin_clock()
    {
        using var h = new ManagerHarness();
        h.Start("agent:codex:b", AgentSession, Busy);
        h.Start("agent:claude:a", AgentSession, Busy);
        h.Start("agent:grok:c", AgentSession);
        h.Manager.Scroll(1);
        h.Seconds(20);
        h.Manager.Scroll(1);
        h.Seconds(20);

        h.Now.Primary!.Id.Should().Be("agent:grok:c");

        h.Seconds(10);
        h.Now.Primary!.Id.Should().Be("agent:codex:b");
    }

    [Fact]
    public void Scroll_with_a_single_candidate_does_nothing()
    {
        using var h = WithSession();
        var before = h.Snapshots.Count;
        h.Manager.Scroll(1);

        h.Snapshots.Should().HaveCount(before);
    }

    [Fact]
    public void Pin_is_dropped_when_the_pinned_activity_ends()
    {
        using var h = new ManagerHarness();
        h.Start("agent:codex:b", AgentSession, Busy);
        h.Start("agent:claude:a", AgentSession, Busy);
        h.Manager.Scroll(1);
        h.End("agent:claude:a");
        h.Start("agent:claude:a", AgentSession, Busy);

        h.Now.Primary!.Id.Should().Be("agent:codex:b");
    }

    [Fact]
    public void A_new_urgent_activity_breaks_the_pin()
    {
        using var h = new ManagerHarness();
        h.Start("agent:codex:b", AgentSession, Busy);
        h.Start("agent:claude:a", AgentSession, Busy);
        h.Manager.Scroll(1);
        h.Start("agent:grok:c", AgentSession, urgent: true);

        h.Now.Primary!.Id.Should().Be("agent:grok:c");
    }

    [Theory]
    [InlineData(NotchState.Compact)]
    [InlineData(NotchState.Peek)]
    [InlineData(NotchState.Expanded)]
    public void Fullscreen_hides_from_every_state_and_restores_to_compact(NotchState from)
    {
        using var h = WithSession();
        Reach(h, from);

        h.Manager.FullscreenChanged(true);
        h.Now.State.Should().Be(NotchState.Hidden);
        h.Now.Primary.Should().BeNull();

        h.Manager.FullscreenChanged(false);
        h.Now.State.Should().Be(NotchState.Compact);
        h.Now.Primary!.Id.Should().Be("agent:claude:a");
    }

    [Fact]
    public void New_activities_stay_hidden_while_fullscreen()
    {
        using var h = new ManagerHarness();
        h.Manager.FullscreenChanged(true);
        h.Start("agent:claude:a", AgentSession, Busy);

        h.Now.State.Should().Be(NotchState.Hidden);

        h.Manager.FullscreenChanged(false);
        h.Now.State.Should().Be(NotchState.Compact);
    }

    [Fact]
    public void Interaction_is_ignored_while_fullscreen()
    {
        using var h = WithSession();
        h.Manager.FullscreenChanged(true);
        h.Manager.Hover();
        h.Manager.Click();
        h.Manager.Hotkey();
        h.Seconds(1);

        h.Now.State.Should().Be(NotchState.Hidden);
    }

    [Fact]
    public void An_agent_needing_you_peeks_for_4_seconds_through_fullscreen()
    {
        using var h = WithSession();
        h.Manager.FullscreenChanged(true);

        h.Start("alarm", AgentSession, urgent: true);

        h.Now.State.Should().Be(NotchState.Peek);
        h.Now.Primary!.Id.Should().Be("alarm");

        h.Advance(h.Timings.SuppressedUrgentPeek - TimeSpan.FromMilliseconds(1));
        h.Now.State.Should().Be(NotchState.Peek);

        h.Advance(1);
        h.Now.State.Should().Be(NotchState.Hidden);
    }

    [Fact]
    public void Update_that_turns_a_session_urgent_triggers_the_fullscreen_peek()
    {
        using var h = WithSession();
        h.Start("agent:grok:c", AgentSession);
        h.Manager.FullscreenChanged(true);

        h.Update("agent:grok:c", AgentSession, urgent: true);

        h.Now.State.Should().Be(NotchState.Peek);
    }

    [Fact]
    public void Updates_to_an_already_urgent_session_do_not_peek_again()
    {
        using var h = WithSession();
        h.Manager.FullscreenChanged(true);
        h.Start("agent:grok:c", AgentSession, urgent: true);
        h.Seconds(5);

        h.Update("agent:grok:c", AgentSession, new TestState("still waiting"), urgent: true);

        h.Now.State.Should().Be(NotchState.Hidden);
    }

    [Fact]
    public void Urgent_activities_of_other_kinds_do_not_peek_through_fullscreen()
    {
        using var h = WithSession();
        h.Manager.FullscreenChanged(true);
        h.Start("media", Media, urgent: true);

        h.Now.State.Should().Be(NotchState.Hidden, "only agent sessions peek through fullscreen");
    }

    [Fact]
    public void Leaving_fullscreen_during_an_urgent_peek_settles_to_compact()
    {
        using var h = WithSession();
        h.Manager.FullscreenChanged(true);
        h.Start("alarm", AgentSession, urgent: true);
        h.Manager.FullscreenChanged(false);
        h.Seconds(10);

        h.Now.State.Should().Be(NotchState.Compact);
    }

    [Fact]
    public void User_hide_hides_until_the_time_passes_then_returns()
    {
        using var h = WithSession();
        var until = h.Time.GetUtcNow().AddHours(1);
        h.Manager.UserHideUntil(until);

        h.Now.State.Should().Be(NotchState.Hidden);

        h.Advance(TimeSpan.FromHours(1) - TimeSpan.FromMilliseconds(1));
        h.Now.State.Should().Be(NotchState.Hidden);

        h.Advance(1);
        h.Now.State.Should().Be(NotchState.Compact);
    }

    [Fact]
    public void User_hide_until_max_value_hides_indefinitely_without_breaking_the_timer()
    {
        // Tray "Hide" hides until the user shows it again. The wake-up timer can't handle something due in 8000 years.
        using var h = WithSession();
        h.Manager.UserHideUntil(DateTimeOffset.MaxValue);
        h.Now.State.Should().Be(NotchState.Hidden);

        h.Advance(TimeSpan.FromDays(3));
        h.Now.State.Should().Be(NotchState.Hidden);

        h.Manager.UserHideUntil(null);
        h.Now.State.Should().Be(NotchState.Compact);
    }

    [Fact]
    public void User_hide_can_be_cancelled_with_null()
    {
        using var h = WithSession();
        h.Manager.UserHideUntil(h.Time.GetUtcNow().AddHours(1));
        h.Manager.UserHideUntil(null);

        h.Now.State.Should().Be(NotchState.Compact);
    }

    [Fact]
    public void User_hide_with_a_time_in_the_past_does_not_hide()
    {
        using var h = WithSession();
        h.Manager.UserHideUntil(h.Time.GetUtcNow().AddMinutes(-1));

        h.Now.State.Should().Be(NotchState.Compact);
    }

    [Fact]
    public void An_urgent_session_peeks_through_a_user_hide()
    {
        using var h = WithSession();
        h.Manager.UserHideUntil(h.Time.GetUtcNow().AddHours(1));

        h.Start("agent:grok:c", AgentSession, urgent: true);

        h.Now.State.Should().Be(NotchState.Peek);

        h.Advance(h.Timings.SuppressedUrgentPeek);
        h.Now.State.Should().Be(NotchState.Hidden);
    }

    [Fact]
    public void Fullscreen_ending_does_not_end_a_user_hide()
    {
        using var h = WithSession();
        h.Manager.UserHideUntil(h.Time.GetUtcNow().AddHours(1));
        h.Manager.FullscreenChanged(true);
        h.Manager.FullscreenChanged(false);

        h.Now.State.Should().Be(NotchState.Hidden);
    }

    // ---- Timings ----

    [Fact]
    public void Timings_are_injectable()
    {
        using var h = new ManagerHarness(new NotchTimings { ExpandedIdle = TimeSpan.FromMilliseconds(10) });
        h.Start("agent:claude:a", AgentSession, Busy);
        h.Manager.Click();
        h.Advance(10);

        h.Now.State.Should().Be(NotchState.Compact);
    }
}
