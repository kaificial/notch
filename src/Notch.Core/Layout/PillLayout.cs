namespace Notch.Core.Layout;

/// <summary>A rectangle in physical (device) pixels.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;

    public int Bottom => Y + Height;
}

/// <summary>A size in device-independent pixels (1/96 inch).</summary>
public readonly record struct DipSize(double Width, double Height);

/// <summary>Where the window goes on screen and where the pill sits inside it, both in physical pixels.</summary>
/// <param name="Window">The window's bounds on screen.</param>
/// <param name="Pill">
/// The pill's bounds relative to the window's top-left corner (used for the hit-test region).
/// </param>
/// <param name="GrowsUp">
/// True when the pill keeps its bottom edge still as it morphs (floating near the bottom).
/// </param>
public readonly record struct PillPlacement(PixelRect Window, PixelRect Pill, bool GrowsUp = false);

/// <summary>
/// The geometry for the docked pill: top-center of a work area, a fixed gap below its top edge, and a see-through
/// shadow margin on the left, right and bottom.
/// </summary>
public static class PillLayout
{
    /// <summary>The gap between the top of the work area and the pill, in DIPs.</summary>
    public const double TopGapDip = 8;

    /// <summary>The see-through shadow margin around the pill (left, right, bottom), in DIPs.</summary>
    public const double ShadowMarginDip = 24;

    /// <summary>A bit of extra room while a spring runs, so a small overshoot never gets clipped.</summary>
    public const double OvershootSlackDip = 8;

    /// <summary>Puts a pill of <paramref name="pill"/> size at the top-center of <paramref name="workArea"/>.</summary>
    /// <param name="scale">Monitor DPI / 96.</param>
    public static PillPlacement Dock(PixelRect workArea, DipSize pill, double scale, double topGapDip = TopGapDip)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);

        var pillW = ToPx(pill.Width, scale);
        var pillH = ToPx(pill.Height, scale);
        var margin = ToPx(ShadowMarginDip, scale);
        var gap = ToPx(topGapDip, scale);

        var winW = pillW + (2 * margin);
        var winH = gap + pillH + margin;
        var winX = workArea.X + ((workArea.Width - winW) / 2);

        return new PillPlacement(
            new PixelRect(winX, workArea.Y, winW, winH),
            new PixelRect(margin, gap, pillW, pillH));
    }

    /// <summary>
    /// The docked pill inside a fixed-size window ("canvas") that's big enough for the largest pill, so morphs never
    /// resize the window (a resize reallocates the swap chain and flashes a frame). The window only depends on the work
    /// area and <paramref name="canvasPill"/>. The pill is centered in it, <paramref name="topGapDip"/> below its top.
    /// For the notch, pass the <b>monitor</b> bounds as <paramref name="workArea"/> and a gap of 0, so the body sits
    /// right against the top of the screen. The shoulders fit inside the side margin.
    /// </summary>
    public static PillPlacement DockCanvas(PixelRect workArea, DipSize pill, DipSize canvasPill, double scale, double topGapDip = TopGapDip)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);

        var (winW, winH) = CanvasPx(canvasPill, scale, topGapDip);
        var pillW = ToPx(pill.Width, scale);
        var pillH = ToPx(pill.Height, scale);
        var window = new PixelRect(workArea.X + ((workArea.Width - winW) / 2), workArea.Y, winW, winH);
        return new PillPlacement(window, new PixelRect((winW - pillW) / 2, ToPx(topGapDip, scale), pillW, pillH));
    }

    /// <summary>
    /// Takes <paramref name="actual"/> (a tight placement from <see cref="Dock"/> or <c>FloatingLayout.Place</c>) and
    /// puts it inside a fixed-size canvas window centered on the pill. The canvas keeps the edge the pill grows from:
    /// the top, or the bottom when it's <see cref="PillPlacement.GrowsUp"/>. The canvas can go off the screen, and
    /// that's fine: it's see-through and the hit region only covers the pill.
    /// </summary>
    public static PillPlacement Canvas(PillPlacement actual, DipSize canvasPill, double scale)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);

        var (winW, winH) = CanvasPx(canvasPill, scale, TopGapDip);
        var pillX = actual.Window.X + actual.Pill.X;
        var pillY = actual.Window.Y + actual.Pill.Y;
        var centerTwice = (2 * pillX) + actual.Pill.Width; // exact center ×2, so odd widths don't jitter
        var winX = (centerTwice - winW) / 2;
        var winY = actual.GrowsUp
            ? pillY + actual.Pill.Height + ToPx(ShadowMarginDip, scale) - winH
            : pillY - ToPx(TopGapDip, scale);

        var window = new PixelRect(winX, winY, winW, winH);
        return new PillPlacement(window, new PixelRect(pillX - winX, pillY - winY, actual.Pill.Width, actual.Pill.Height), actual.GrowsUp);
    }

    private static (int Width, int Height) CanvasPx(DipSize canvasPill, double scale, double topGapDip) =>
        (ToPx(canvasPill.Width, scale) + (2 * ToPx(ShadowMarginDip, scale)),
         ToPx(topGapDip, scale) +ToPx(canvasPill.Height, scale) + ToPx(ShadowMarginDip, scale));

    /// <summary>
    /// A size that fits both pills plus some overshoot room. The window uses it while the pill morphs, so the animation
    /// never gets clipped.
    /// </summary>
    public static DipSize Union(DipSize a, DipSize b) => new(
        Math.Max(a.Width, b.Width) + OvershootSlackDip,
        Math.Max(a.Height, b.Height) + OvershootSlackDip);

    private static int ToPx(double dip, double scale) => (int)Math.Ceiling(dip * scale);
}
