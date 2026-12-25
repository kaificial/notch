using Notch.Core.Agents;

namespace Notch.Core.Tests;

public sealed class AgentPhaseSmootherTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.UnixEpoch;

    private static AgentStep S(AgentPhase phase, string text) => new(phase, text, T0);

    [Fact]
    public void A_burst_of_quick_steps_is_held_back_and_rechecked()
    {
        var smoother = new AgentPhaseSmoother();
        smoother.Smooth("k", S(AgentPhase.Reading, "Reading a.cs"), T0);

        var held = smoother.Smooth("k", S(AgentPhase.Reading, "Reading b.cs"), T0.AddMilliseconds(100));
        held.Shown.Text.Should().Be("Reading a.cs");
        held.RecheckIn.Should().Be(TimeSpan.FromMilliseconds(500));

        var later = smoother.Smooth("k", S(AgentPhase.Editing, "Editing c.cs"), T0.AddMilliseconds(650));
        later.Shown.Text.Should().Be("Editing c.cs");
        later.RecheckIn.Should().BeNull();
    }

    [Theory]
    [InlineData(AgentPhase.NeedsPermission)]
    [InlineData(AgentPhase.NeedsAnswer)]
    [InlineData(AgentPhase.Done)]
    [InlineData(AgentPhase.Failed)]
    public void Attention_and_end_states_show_at_once(AgentPhase phase)
    {
        var smoother = new AgentPhaseSmoother();
        smoother.Smooth("k", S(AgentPhase.Reading, "Reading a.cs"), T0);

        smoother.Smooth("k", S(phase, "x"), T0.AddMilliseconds(10)).Shown.Phase.Should().Be(phase);
    }

    [Fact]
    public void The_same_step_again_does_not_restart_the_dwell()
    {
        var smoother = new AgentPhaseSmoother();
        smoother.Smooth("k", S(AgentPhase.Thinking, "Thinking"), T0);
        smoother.Smooth("k", S(AgentPhase.Thinking, "Thinking"), T0.AddMilliseconds(500));

        smoother.Smooth("k", S(AgentPhase.Reading, "Reading"), T0.AddMilliseconds(610)).Shown.Phase.Should().Be(AgentPhase.Reading);
    }
}
