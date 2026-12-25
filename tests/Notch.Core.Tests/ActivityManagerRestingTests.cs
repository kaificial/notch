using Notch.Core.Manager;
using static Notch.Core.Activities.ActivityKind;
using static Notch.Core.Tests.ManagerHarness;

namespace Notch.Core.Tests;

/// <summary>"Keep Claude on the notch": an empty notch stays up small with the mascot and doesn't hide.</summary>
public sealed class ActivityManagerRestingTests
{
    private static ManagerHarness Resting()
    {
        var h = new ManagerHarness();
        h.Manager.SetAlwaysShow(true);
        return h;
    }

    [Fact]
    public void Empty_notch_rests_when_always_show_is_on()
    {
        using var h = Resting();

        h.Now.State.Should().Be(NotchState.Resting);
        h.Now.Primary.Should().BeNull();
    }

    [Fact]
    public void Empty_notch_hides_when_always_show_is_off()
    {
        using var h = new ManagerHarness();

        h.Now.State.Should().Be(NotchState.Hidden, "the default keeps the old behaviour");
    }

    [Fact]
    public void Turning_always_show_off_hides_a_resting_notch()
    {
        using var h = Resting();
        h.Manager.SetAlwaysShow(false);

        h.Now.State.Should().Be(NotchState.Hidden);
    }

    [Fact]
    public void An_activity_turns_rest_into_compact_and_its_end_turns_it_back()
    {
        using var h = Resting();

        h.Start("agent:claude:a", AgentSession, Busy);
        h.Now.State.Should().Be(NotchState.Compact);
        h.Now.Primary!.Id.Should().Be("agent:claude:a");

        h.End("agent:claude:a");
        h.Now.State.Should().Be(NotchState.Resting);
        h.Now.Primary.Should().BeNull();
    }

    [Fact]
    public void Ending_the_activity_while_expanded_rests()
    {
        using var h = Resting();
        h.Start("agent:claude:a", AgentSession, Busy);
        h.Manager.Click();
        h.Now.State.Should().Be(NotchState.Expanded);

        h.End("agent:claude:a");

        h.Now.State.Should().Be(NotchState.Resting);
    }

    [Fact]
    public void Fullscreen_hides_the_resting_notch_and_brings_it_back()
    {
        using var h = Resting();

        h.Manager.FullscreenChanged(true);
        h.Now.State.Should().Be(NotchState.Hidden);

        h.Manager.FullscreenChanged(false);
        h.Now.State.Should().Be(NotchState.Resting);
    }

    [Fact]
    public void Hide_for_hides_the_resting_notch_until_it_expires()
    {
        using var h = Resting();

        h.Manager.UserHideUntil(h.Time.GetUtcNow().AddMinutes(1));
        h.Now.State.Should().Be(NotchState.Hidden);

        h.Seconds(61);
        h.Now.State.Should().Be(NotchState.Resting);
    }

    [Fact]
    public void Pointer_input_does_nothing_while_resting()
    {
        using var h = Resting();

        h.Manager.Hover();
        h.Manager.Click();
        h.Manager.Hotkey();
        h.Manager.Scroll(1);
        h.Seconds(10);

        h.Now.State.Should().Be(NotchState.Resting);
    }
}
