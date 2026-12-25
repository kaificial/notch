using System.Numerics;
using Notch.Core.Activities;
using Notch.Core.Agents;
using Notch.Core.Collections;
using Notch.Core.Manager;
using Notch.Core.Mascot;

namespace Notch.Core.Tests;

/// <summary>The Codex and Grok logos that take the mascot's slot.</summary>
public sealed class VendorLogosTests
{
    public static TheoryData<AgentVendor> Vendors => new() { AgentVendor.Codex, AgentVendor.Grok };

    [Theory]
    [MemberData(nameof(Vendors))]
    public void Every_outline_is_one_closed_figure(AgentVendor vendor)
    {
        var logo = VendorLogos.For(vendor)!;

        logo.Vendor.Should().Be(vendor);
        foreach (var path in new[] { logo.Body, logo.Left, logo.Right })
        {
            var segments = VendorLogos.Parse(path);
            segments[0].Kind.Should().Be('M');
            segments[^1].Kind.Should().Be('Z');
            segments.Skip(1).SkipLast(1).Should().NotBeEmpty().And.OnlyContain(s => s.Kind == 'L' || s.Kind == 'C');
        }
    }

    [Theory]
    [MemberData(nameof(Vendors))]
    public void The_silhouette_fills_the_middle_8_cells_of_the_mascots_box(AgentVendor vendor)
    {
        var logo = VendorLogos.For(vendor)!;
        var points = Points(logo.Cells(logo.Body));

        points.Min(p => p.X).Should().BeApproximately(2, 0.15f);
        points.Max(p => p.X).Should().BeApproximately(10, 0.15f);
        points.Min(p => p.Y).Should().BeApproximately(0, 0.15f);
        points.Max(p => p.Y).Should().BeApproximately(8, 0.15f);
    }

    [Theory]
    [MemberData(nameof(Vendors))]
    public void The_details_sit_inside_the_silhouette_left_then_right(AgentVendor vendor)
    {
        var logo = VendorLogos.For(vendor)!;
        var left = Points(logo.Cells(logo.Left));
        var right = Points(logo.Cells(logo.Right));

        left.Concat(right).Should().OnlyContain(p => Vector2.Distance(p, new Vector2(6, 4)) < 4);
        left.Max(p => p.X).Should().BeLessThan(right.Min(p => p.X));
    }

    [Fact]
    public void Claude_keeps_its_mascot() => VendorLogos.For(AgentVendor.Claude).Should().BeNull();

    [Fact]
    public void Parse_reads_lines_curves_and_close()
    {
        VendorLogos.Parse("M1,2 L-3.5,4 C1,2 3,4 5,6 Z").Should().Equal(
            new LogoSegment('M', new(1, 2)),
            new LogoSegment('L', new(-3.5f, 4)),
            new LogoSegment('C', new(5, 6), new(1, 2), new(3, 4)),
            new LogoSegment('Z', default));
    }

    [Theory]
    [InlineData("M1,2 A1,1 0 0 1 3,4 Z")]
    [InlineData("M1 Z")]
    public void Parse_rejects_what_it_cannot_draw(string path) =>
        FluentActions.Invoking(() => VendorLogos.Parse(path)).Should().Throw<FormatException>();

    [Fact]
    public void Slot_vendor_follows_the_agent_that_picks_the_mood()
    {
        var codexWorking = Agent("a", AgentVendor.Codex, null);
        var ask = new PermissionAsk("r", "Bash", "wants to run", "x", new EquatableList<RiskSpan>([]), false);
        var grokAsking = Agent("b", AgentVendor.Grok, ask);

        MascotMoodRules.VendorFor(new NotchSnapshot(NotchState.Compact, codexWorking, null, [])).Should().Be(AgentVendor.Codex);
        MascotMoodRules.VendorFor(new NotchSnapshot(NotchState.Compact, codexWorking, null, [grokAsking])).Should().Be(AgentVendor.Grok);
        MascotMoodRules.VendorFor(new NotchSnapshot(NotchState.Resting, null, null, [])).Should().Be(AgentVendor.Claude);
    }

    private static List<Vector2> Points(IEnumerable<LogoSegment> segments) => [.. segments.Where(s => s.Kind != 'Z').Select(s => s.To)];

    private static Activity Agent(string id, AgentVendor vendor, AgentRequest? pending)
    {
        var state = AgentTestState.With(AgentPhase.Running, pending);
        return new Activity(id, ActivityKind.AgentSession, state with { Session = state.Session with { Vendor = vendor } }, pending is not null, DateTimeOffset.UnixEpoch);
    }
}
