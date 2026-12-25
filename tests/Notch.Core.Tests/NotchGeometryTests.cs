using Notch.Core.Layout;
using Notch.Core.Settings;

namespace Notch.Core.Tests;

public sealed class NotchGeometryTests
{
    private static readonly NotchShape Compact = new(300, 38, 19, NotchGeometry.ShoulderDip);

    [Fact]
    public void Outline_has_a_flat_top_on_y0_spanning_body_plus_both_shoulders()
    {
        var pts = NotchGeometry.Outline(Compact, 1.0);

        pts.Min(p => p.Y).Should().Be(0);
        pts.Min(p => p.X).Should().Be(-14);
        pts.Max(p => p.X).Should().Be(314);
        pts.Max(p => p.Y).Should().Be(38);
        pts.Should().Contain((-14, 0)).And.Contain((314, 0));
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(2.0)]
    public void Outline_is_mirror_symmetric(double scale)
    {
        var shape = new NotchShape(420, 66, 26, 14);
        var pts = NotchGeometry.Outline(shape, scale);
        var w = (int)Math.Round(420 * scale);

        foreach (var (x, y) in pts)
        {
            pts.Should().Contain(p => Math.Abs(p.X - (w - x)) <= 1 && Math.Abs(p.Y - y) <= 1, $"({x},{y}) has a mirror");
        }
    }

    [Fact]
    public void Outline_scales_with_dpi()
    {
        var pts = NotchGeometry.Outline(Compact, 2.0);

        pts.Min(p => p.X).Should().Be(-28);
        pts.Max(p => p.Y).Should().Be(76);
    }

    [Fact]
    public void Radius_is_clamped_to_half_the_height()
    {
        new NotchShape(300, 38, 40, 14).EffectiveRadius.Should().Be(19);
        new NotchShape(20, 38, 40, 14).EffectiveRadius.Should().Be(10);
    }

    [Fact]
    public void Zero_shoulder_is_a_capsule_with_rounded_top_corners()
    {
        var capsule = Compact with { Shoulder = 0 };
        var pts = NotchGeometry.Outline(capsule, 1.0);

        capsule.IsCapsule.Should().BeTrue();
        pts.Min(p => p.X).Should().Be(0);
        pts.Max(p => p.X).Should().Be(300);
        pts.Should().NotContain((0, 0), "the top-left corner is rounded");
        NotchGeometry.Contains(capsule, 1, 1).Should().BeFalse();
        NotchGeometry.Contains(capsule, 150, 1).Should().BeTrue();
    }

    [Fact]
    public void Contains_follows_shoulders_and_rounded_bottom()
    {
        NotchGeometry.Contains(Compact, 150, 20).Should().BeTrue();
        // Left shoulder: x = −14t², y = 14(1 − t)², so at x = −2 the curve is at y ≈ 5.4.
        NotchGeometry.Contains(Compact, -2, 3).Should().BeTrue("inside the shoulder, above its curve");
        NotchGeometry.Contains(Compact, -2, 8).Should().BeFalse("below the shoulder's curve");
        NotchGeometry.Contains(Compact, 1, 37).Should().BeFalse("outside the rounded bottom-left corner");
        NotchGeometry.Contains(Compact, 302, 3).Should().BeTrue();
        NotchGeometry.Contains(Compact, 150, 40).Should().BeFalse();
    }

    [Fact]
    public void Resolve_uses_the_notch_only_when_the_top_edge_is_free()
    {
        var monitor = new PixelRect(0, 0, 1920, 1080);

        NotchGeometry.Resolve(monitor, new PixelRect(0, 0, 1920, 1032), PlacementMode.Docked).Should().Be(ShoulderMode.Notch);
        NotchGeometry.Resolve(monitor, new PixelRect(0, 48, 1920, 1032), PlacementMode.Docked)
            .Should().Be(ShoulderMode.Capsule, "taskbar at the top");
        NotchGeometry.Resolve(monitor, new PixelRect(0, 0, 1920, 1032), PlacementMode.Floating).Should().Be(ShoulderMode.Capsule);
    }

    [Fact]
    public void Resolve_works_on_a_monitor_with_negative_origin()
    {
        var monitor = new PixelRect(-3200, -493, 3200, 2000);

        NotchGeometry.Resolve(monitor, new PixelRect(-3200, -493, 3200, 1904), PlacementMode.Docked).Should().Be(ShoulderMode.Notch);
    }

    [Fact]
    public void Dock_canvas_with_zero_gap_puts_the_body_on_the_monitor_top()
    {
        var p = PillLayout.DockCanvas(new PixelRect(0, 0, 1920, 1080), new DipSize(300, 38), new DipSize(600, 440), 1.0, topGapDip: 0);

        p.Window.Y.Should().Be(0);
        p.Pill.Y.Should().Be(0);
        p.Pill.X.Should().BeGreaterThanOrEqualTo((int)NotchGeometry.ShoulderDip, "the shoulders fit inside the canvas");
        p.Window.Height.Should().Be(440 + 24);
    }
}
