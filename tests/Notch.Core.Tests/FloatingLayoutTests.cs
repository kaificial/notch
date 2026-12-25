using Notch.Core.Layout;
using Notch.Core.Settings;

namespace Notch.Core.Tests;

public sealed class FloatingLayoutTests
{
    private static readonly PixelRect Work = new(0, 0, 1920, 1040);          // 1080p, 40 px taskbar
    private static readonly PixelRect LaptopWork = new(-3200, -493, 3200, 1904); // 200 % panel left of primary
    private static readonly DipSize Compact = new(236, 36);
    private static readonly DipSize Expanded = new(460, 300);

    [Fact]
    public void Default_position_is_where_docked_would_put_it()
    {
        var p = FloatingLayout.DefaultPosition(Work, 1.0);
        var floating = FloatingLayout.Place(Work, p, Compact, 1.0);
        var docked = PillLayout.Dock(Work, Compact, 1.0);

        (floating.Window.X + floating.Pill.X).Should().Be(docked.Window.X + docked.Pill.X);
        (floating.Window.Y + floating.Pill.Y).Should().Be(docked.Window.Y + docked.Pill.Y);
        floating.GrowsUp.Should().BeFalse();
    }

    [Fact]
    public void Window_has_the_shadow_margin_on_every_side()
    {
        var placed = FloatingLayout.Place(Work, new FloatingPosition(500, 300), Compact, 1.0);

        placed.Pill.Should().Be(new PixelRect(24, 24, 236, 36));
        placed.Window.Should().Be(new PixelRect(500 - 118 - 24, 300 - 24, 236 + 48, 36 + 48));
    }

    [Fact]
    public void Upper_half_grows_down_and_lower_half_grows_up()
    {
        var top = new FloatingPosition(960, 100);
        var bottom = new FloatingPosition(960, 1032); // bottom edge 8 DIP above the taskbar

        var down = FloatingLayout.Place(Work, top, Expanded, 1.0);
        down.GrowsUp.Should().BeFalse();
        (down.Window.Y + down.Pill.Y).Should().Be(100, "the top edge stays put");

        var up = FloatingLayout.Place(Work, bottom, Expanded, 1.0);
        up.GrowsUp.Should().BeTrue();
        (up.Window.Y + up.Pill.Y + up.Pill.Height).Should().Be(1032, "the bottom edge stays put");
    }

    [Fact]
    public void A_stale_position_is_clamped_inside_the_work_area()
    {
        var placed = FloatingLayout.Place(Work, new FloatingPosition(5000, -50), Compact, 1.0);

        var pillX = placed.Window.X + placed.Pill.X;
        var pillY = placed.Window.Y + placed.Pill.Y;
        pillX.Should().Be(1920 - 236);
        pillY.Should().Be(0);
    }

    [Fact]
    public void Positions_are_in_dips_so_they_scale_with_the_monitor()
    {
        var placed = FloatingLayout.Place(LaptopWork, new FloatingPosition(400, 100), Compact, 2.0);

        placed.Pill.Should().Be(new PixelRect(48, 48, 472, 72));
        (placed.Window.X + placed.Pill.X).Should().Be(-3200 + 800 - 236);
        (placed.Window.Y + placed.Pill.Y).Should().Be(-493 + 200);
    }

    [Fact]
    public void Dropping_near_the_top_snaps_to_the_edge_gap()
    {
        var p = FloatingLayout.Snap(Work, new PixelRect(300, 25, 236, 36), 1.0);

        p.Should().Be(new FloatingPosition(418, 8));
    }

    [Fact]
    public void Dropping_near_the_bottom_snaps_and_anchors_the_bottom_edge()
    {
        var p = FloatingLayout.Snap(Work, new PixelRect(300, 980, 236, 36), 1.0);

        p.Should().Be(new FloatingPosition(418, 1040 - 8), "Y is the bottom edge, 8 DIP above the work-area bottom");
        FloatingLayout.GrowsUp(p, Work, 1.0).Should().BeTrue();
    }

    [Fact]
    public void Dropping_near_the_center_snaps_horizontally()
    {
        var p = FloatingLayout.Snap(Work, new PixelRect(960 - 118 + 20, 400, 236, 36), 1.0);

        p.X.Should().Be(960);
        p.Y.Should().Be(400, "no vertical snap in the middle of the screen");
    }

    [Fact]
    public void Just_outside_the_snap_distance_does_not_snap()
    {
        var p = FloatingLayout.Snap(Work, new PixelRect(960 - 118 + 25, 8 + 25, 236, 36), 1.0);

        p.Should().Be(new FloatingPosition(985, 33));
    }

    [Fact]
    public void Dropping_partly_off_screen_is_clamped_then_snapped()
    {
        var p = FloatingLayout.Snap(Work, new PixelRect(-100, -40, 236, 36), 1.0);

        p.Should().Be(new FloatingPosition(118, 8));
    }

    [Fact]
    public void Snap_works_in_dips_on_a_scaled_monitor()
    {
        // Drop the pill at DIP (100, 20) on the 200 % panel → it snaps to the top gap, and X center = 100 + 118.
        var p = FloatingLayout.Snap(LaptopWork, new PixelRect(-3200 + 200, -493 + 40, 472, 72), 2.0);

        p.Should().Be(new FloatingPosition(218, 8));
    }

    [Fact]
    public void Snapped_positions_place_the_pill_back_where_it_snapped()
    {
        var dropped = new PixelRect(700, 990, 236, 36);
        var p = FloatingLayout.Snap(Work, dropped, 1.0);

        var placed = FloatingLayout.Place(Work, p, Compact, 1.0);

        (placed.Window.Y + placed.Pill.Y).Should().Be(1040 - 8 - 36);
        (placed.Window.X + placed.Pill.X).Should().Be(700);
    }
}
