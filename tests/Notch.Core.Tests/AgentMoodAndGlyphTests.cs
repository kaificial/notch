using Notch.Core.Activities;
using Notch.Core.Agents;
using Notch.Core.Collections;
using Notch.Core.Manager;
using Notch.Core.Mascot;

namespace Notch.Core.Tests;

/// <summary>Agent moods, and the dither glyphs beside the state text.</summary>
public sealed class AgentMoodAndGlyphTests
{
    private static Activity Agent(AgentPhase phase, AgentRequest? pending = null) =>
        new("agent:claude:s1", ActivityKind.AgentSession, AgentTestState.With(phase, pending), pending is not null, DateTimeOffset.UnixEpoch);

    private static NotchSnapshot Snap(Activity? primary, params Activity[] others) =>
        new(NotchState.Compact, primary, null, others);

    [Theory]
    [InlineData(AgentPhase.Thinking, MascotMood.Ponder)]
    [InlineData(AgentPhase.Planning, MascotMood.Ponder)]
    [InlineData(AgentPhase.Reading, MascotMood.Scan)]
    [InlineData(AgentPhase.Editing, MascotMood.Type)]
    [InlineData(AgentPhase.Running, MascotMood.Jog)]
    [InlineData(AgentPhase.Browsing, MascotMood.Lookout)]
    [InlineData(AgentPhase.Delegating, MascotMood.Conduct)]
    [InlineData(AgentPhase.Compacting, MascotMood.Squash)]
    [InlineData(AgentPhase.NeedsPermission, MascotMood.HandUp)]
    [InlineData(AgentPhase.Waiting, MascotMood.Tap)]
    [InlineData(AgentPhase.Done, MascotMood.Celebrate)]
    [InlineData(AgentPhase.Failed, MascotMood.Idle)]
    public void The_primary_agents_phase_picks_the_mood(AgentPhase phase, MascotMood mood) =>
        MascotMoodRules.For(Snap(Agent(phase))).Should().Be(mood);

    [Fact]
    public void An_agent_needing_you_anywhere_beats_everything()
    {
        var other = new Activity("agent:codex:s2", ActivityKind.AgentSession, new TestState(), false, DateTimeOffset.UnixEpoch);
        var ask = new PermissionAsk("r", "Bash", "wants to run", "x", new EquatableList<RiskSpan>([]), false);

        MascotMoodRules.For(Snap(other, Agent(AgentPhase.Running, ask))).Should().Be(MascotMood.HandUp);
    }

    [Fact]
    public void A_background_agent_that_is_working_keeps_the_general_working_mood()
    {
        var other = new Activity("agent:codex:s2", ActivityKind.AgentSession, new TestState(), false, DateTimeOffset.UnixEpoch);

        MascotMoodRules.For(Snap(other, Agent(AgentPhase.Reading))).Should().Be(MascotMood.Idle, "only the primary agent's phase picks a special mood, and the test state has no IWorkState");
    }

    [Theory]
    [InlineData(AgentPhase.Thinking)]
    [InlineData(AgentPhase.Reading)]
    [InlineData(AgentPhase.Editing)]
    [InlineData(AgentPhase.Running)]
    [InlineData(AgentPhase.Browsing)]
    [InlineData(AgentPhase.Delegating)]
    [InlineData(AgentPhase.Planning)]
    [InlineData(AgentPhase.Working)]
    [InlineData(AgentPhase.Compacting)]
    [InlineData(AgentPhase.NeedsAnswer)]
    [InlineData(AgentPhase.Waiting)]
    public void Busy_glyphs_loop_and_every_frame_moves(AgentPhase phase)
    {
        var glyph = AgentGlyphs.For(phase)!;

        glyph.Loops.Should().BeTrue();
        glyph.FrameCount.Should().BeGreaterThan(1);
        glyph.Frames.Should().AllSatisfy(f => f.Should().HaveCount(AgentGlyphs.Cols * AgentGlyphs.Rows));
        glyph.Frames.Should().AllSatisfy(f => f.Should().Contain(a => a > 0, "no frame is blank"));
        glyph.Frames.Should().AllSatisfy(f => f.Should().OnlyContain(a => a >= 0 && a <= 1));
        glyph.Frames.Select(f => string.Join(',', f)).Distinct().Count().Should().BeGreaterThan(glyph.FrameCount / 2, "it animates");
    }

    [Fact]
    public void Done_draws_its_check_once_and_holds()
    {
        var done = AgentGlyphs.For(AgentPhase.Done)!;

        done.Loops.Should().BeFalse();
        done.Frames[0].Count(a => a > 0).Should().BeLessThan(done.Frames[^1].Count(a => a > 0));
    }

    [Fact]
    public void Idle_shows_no_glyph() => AgentGlyphs.For(AgentPhase.Idle).Should().BeNull();
}
