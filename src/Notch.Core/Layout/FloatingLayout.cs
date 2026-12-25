using Notch.Core.Settings;

namespace Notch.Core.Layout;

/// <summary>
/// The geometry for the floating pill: places it from a saved <see cref="FloatingPosition"/>, and turns wherever you
/// dropped it into a snapped position.
/// </summary>
/// <remarks>
/// A <see cref="FloatingPosition"/> is in DIPs, relative to the work area's top-left. <c>X</c> is the pill's horizontal
/// center. <c>Y</c> is the edge the pill grows away from: its top in the upper half of the work area (grows down, like
/// docked), its bottom in the lower half (grows up, so a pill at the bottom edge never expands off-screen). The window
/// has a see-through margin of <see cref="PillLayout.ShadowMarginDip"/> on every side.
/// </remarks>
public static class FloatingLayout
{
    /// <summary>Snap to an edge or the horizontal center if it's this close.</summary>
    public const double SnapDistanceDip = 24;

    /// <summary>The gap between a snapped pill and the edge of the work area (same as docked).</summary>
    public const double EdgeGapDip = PillLayout.TopGapDip;

    /// <summary>Where a floating pill goes on a monitor it hasn't been on yet: where docked would put it.</summary>
    public static FloatingPosition DefaultPosition(PixelRect workArea, double scale) =>
        new(workArea.Width / scale / 2, EdgeGapDip);

    /// <summary>
    /// True if <paramref name="position"/> anchors the pill's bottom edge (lower half of the work area).
    /// </summary>
    public static bool GrowsUp(FloatingPosition position, PixelRect workArea, double scale)
    {
        ArgumentNullException.ThrowIfNull(position);
        return position.Y > workArea.Height / scale / 2;
    }

    /// <summary>
    /// The window and pill rectangles for a pill of <paramref name="pill"/> size at <paramref name="position"/>.
    /// </summary>
    /// <remarks>
    /// We keep the pill fully inside the work area, so an old position (say the resolution changed) still shows up.
    /// </remarks>
    public static PillPlacement Place(PixelRect workArea, FloatingPosition position, DipSize pill, double scale)
    {
        ArgumentNullException.ThrowIfNull(position);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);

        var up = GrowsUp(position, workArea, scale);
        var pillW = ToPx(pill.Width, scale);
        var pillH = ToPx(pill.Height, scale);
        var margin = ToPx(PillLayout.ShadowMarginDip, scale);

        var centerX = workArea.X + (int)Math.Round(position.X * scale);
        var anchorY = workArea.Y + (int)Math.Round(position.Y * scale);
        var left = Clamp(centerX - (pillW / 2), workArea.X, workArea.Right - pillW);
        var top = Clamp(up ? anchorY - pillH : anchorY, workArea.Y, workArea.Bottom - pillH);

        return new PillPlacement(
            new PixelRect(left - margin, top - margin, pillW + (2 * margin), pillH + (2 * margin)),
            new PixelRect(margin, margin, pillW, pillH),
            up);
    }

    /// <summary>
    /// The position to save after a drag. <paramref name="pill"/> is where it was dropped (screen pixels), and
    /// <paramref name="workArea"/> is the work area of the monitor it landed on. Keeps it inside the work area, then
    /// snaps to the top/bottom edge (leaving <see cref="EdgeGapDip"/>) and to the horizontal center if it's within
    /// <see cref="SnapDistanceDip"/>. With <paramref name="snap"/> false it only keeps it inside. We use that during a
    /// drag, so the pill follows the cursor and snaps when you drop it.
    /// </summary>
    public static FloatingPosition Snap(PixelRect workArea, PixelRect pill, double scale, bool snap = true)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);

        var waW = workArea.Width / scale;
        var waH = workArea.Height / scale;
        var w = pill.Width / scale;
        var h = pill.Height / scale;
        var left = ClampD((pill.X - workArea.X) / scale, 0, waW - w);
        var top = ClampD((pill.Y - workArea.Y) / scale, 0, waH - h);

        var centerX = left + (w / 2);
        if (!snap)
        {
            var up = top + (h / 2) > waH / 2;
            return new FloatingPosition(centerX, up ? top + h : top);
        }

        if (Math.Abs(centerX - (waW / 2)) <= SnapDistanceDip)
        {
            centerX = waW / 2;
        }

        if (top - EdgeGapDip <= SnapDistanceDip)
        {
            top = EdgeGapDip;
        }
        else if (waH - (top + h) - EdgeGapDip <= SnapDistanceDip)
        {
            top = waH - EdgeGapDip - h;
        }

        var growsUp = top + (h / 2) > waH / 2;
        return new FloatingPosition(Round(centerX), Round(growsUp ? top + h : top));
    }

    private static int ToPx(double dip, double scale) => (int)Math.Ceiling(dip * scale);

    private static int Clamp(int value, int min, int max) => max < min ? min : Math.Clamp(value, min, max);

    private static double ClampD(double value, double min, double max) => max < min ? min : Math.Clamp(value, min, max);

    private static double Round(double dip) => Math.Round(dip, 1);
}
