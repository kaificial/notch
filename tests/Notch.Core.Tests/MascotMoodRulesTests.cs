using Notch.Core.Activities;
using Notch.Core.Manager;
using Notch.Core.Mascot;
using static Notch.Core.Activities.ActivityKind;

namespace Notch.Core.Tests;

public sealed class MascotMoodRulesTests
{
    private sealed record WorkTestState(WorkPhase Work) : ActivityState, IWorkState;

    private static Activity A(ActivityKind kind, ActivityState state) =>
        new(kind.ToString(), kind, state, false, DateTimeOffset.UnixEpoch);

    private static NotchSnapshot Snap(NotchState state, Activity? primary = null, Activity? secondary = null, params Activity[] others) =>
        new(state, primary, secondary, others);

    [Theory]
    [InlineData(NotchState.Hidden)]
    [InlineData(NotchState.Resting)]
    public void Empty_notch_is_idle(NotchState state) =>
        MascotMoodRules.For(Snap(state)).Should().Be(MascotMood.Idle);

    [Fact]
    public void Work_anywhere_on_the_notch_is_working()
    {
        var snapshot = Snap(NotchState.Compact, A(AgentSession, new TestState()), A(Media, new WorkTestState(WorkPhase.Working)));

        MascotMoodRules.For(snapshot).Should().Be(MascotMood.Working);
    }

    [Fact]
    public void Finished_work_as_primary_celebrates()
    {
        var snapshot = Snap(NotchState.Peek, A(AgentSession, new WorkTestState(WorkPhase.Succeeded)));

        MascotMoodRules.For(snapshot).Should().Be(MascotMood.Celebrate);
    }

    [Fact]
    public void Finished_work_that_is_not_primary_does_not_celebrate()
    {
        var snapshot = Snap(NotchState.Compact, A(AgentSession, new TestState()), A(Media, new WorkTestState(WorkPhase.Succeeded)));

        MascotMoodRules.For(snapshot).Should().Be(MascotMood.Idle);
    }
}
