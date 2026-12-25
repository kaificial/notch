using Notch.Core.Layout;

namespace Notch.Core.Tests;

public sealed class PillLayoutTests
{
    private static readonly PixelRect WorkArea1080 = new(0, 0, 1920, 1040);

    private static readonly DipSize CanvasPill = new(600, 440);

    [Theory]
    [InlineData(236, 36)]
    [InlineData(237, 36)]
    [InlineData(380, 64)]
    [InlineData(560, 420)]
    public void Dock_canvas_window_never_changes_with_pill_size(double w, double h)
    {
        var p = PillLayout.DockCanvas(WorkArea1080, new DipSize(w, h), CanvasPill, 1.0);

        p.Window.Should().Be(new PixelRect((1920 - 648) / 2, 0, 648, 8 + 440 + 24));
        p.Pill.Y.Should().Be(8);
        (p.Pill.X + (p.Pill.Width / 2.0)).Should().BeApproximately(648 / 2.0, 0.5, "the pill is centered in the canvas");
    }

    [Fact]
    public void Dock_canvas_scales_with_dpi()
    {
        var p = PillLayout.DockCanvas(new PixelRect(-3200, -493, 3200, 2000), new DipSize(236, 36), CanvasPill, 2.0);

        p.Window.Should().Be(new PixelRect(-3200 + ((3200 - 1296) / 2), -493, 1296, (8 + 440 + 24) * 2));
        p.Pill.Should().Be(new PixelRect((1296 - 472) / 2, 16, 472, 72));
    }

    [Fact]
    public void Canvas_keeps_the_pill_on_screen_where_the_tight_placement_put_it()
    {
        var tight = new PillPlacement(new PixelRect(100, 300, 284, 68), new PixelRect(24, 8, 236, 36));

        var p = PillLayout.Canvas(tight, CanvasPill, 1.0);

        (p.Window.X + p.Pill.X).Should().Be(124);
        (p.Window.Y + p.Pill.Y).Should().Be(308);
        p.Pill.Y.Should().Be(8, "grows down: the canvas keeps the top edge");
        p.Window.Width.Should().Be(648);
    }

    [Fact]
    public void Canvas_growing_up_keeps_the_bottom_edge()
    {
        var tight = new PillPlacement(new PixelRect(100, 900, 284, 68), new PixelRect(24, 8, 236, 36), GrowsUp: true);

        var p = PillLayout.Canvas(tight, CanvasPill, 1.0);

        (p.Window.Y + p.Pill.Y).Should().Be(908);
        (p.Window.Height - p.Pill.Bottom).Should().Be(24, "shadow margin below the pill");
        p.GrowsUp.Should().BeTrue();
    }

    [Fact]
    public void Dock_at_100_percent_centers_window_and_offsets_pill_by_margin_and_gap()
    {
        var p = PillLayout.Dock(WorkArea1080, new DipSize(236, 36), 1.0);

        p.Window.Should().Be(new PixelRect((1920 - 284) / 2, 0, 236 + 48, 8 + 36 + 24));
        p.Pill.Should().Be(new PixelRect(24, 8, 236, 36));
    }

    [Fact]
    public void Dock_at_200_percent_scales_everything()
    {
        var p = PillLayout.Dock(new PixelRect(0, 0, 3200, 2000), new DipSize(440, 200), 2.0);

        p.Window.Width.Should().Be((440 + 48) * 2);
        p.Window.Height.Should().Be((8 + 200 + 24) * 2);
        p.Pill.Should().Be(new PixelRect(48, 16, 880, 400));
    }

    [Fact]
    public void Dock_on_secondary_monitor_with_offset_work_area_stays_inside_it()
    {
        var work = new PixelRect(-2560, 120, 2560, 1320);

        var p = PillLayout.Dock(work, new DipSize(380, 64), 1.5);

        p.Window.Y.Should().Be(120);
        (p.Window.X + (p.Window.Width / 2)).Should().BeCloseTo(-1280, 1);
    }

    [Theory]
    [InlineData(1.25)]
    [InlineData(1.75)]
    public void Dock_keeps_pill_horizontally_centered_in_window_at_fractional_scales(double scale)
    {
        var p = PillLayout.Dock(WorkArea1080, new DipSize(236, 36), scale);

        (p.Window.Width - p.Pill.Right).Should().Be(p.Pill.X);
    }

    [Fact]
    public void Union_takes_max_of_each_dimension_plus_slack()
    {
        var u = PillLayout.Union(new DipSize(236, 36), new DipSize(380, 64));

        u.Should().Be(new DipSize(380 + PillLayout.OvershootSlackDip, 64 + PillLayout.OvershootSlackDip));
    }

    [Fact]
    public void Dock_rejects_zero_scale()
    {
        var act = () => PillLayout.Dock(WorkArea1080, new DipSize(236, 36), 0);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }
}
