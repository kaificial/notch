using Notch.Core.Settings;

namespace Notch.Core.Layout;

/// <summary>Does the notch stick to the top of the screen, or float as a capsule?</summary>
public enum ShoulderMode
{
    /// <summary>Flat top at the monitor's y = 0 with concave shoulders.</summary>
    Notch,

    /// <summary>A full capsule with a gap above it. Either something is docked at the top, or we're floating.</summary>
    Capsule,
}

/// <summary>
/// The notch's outline in DIPs. The body is <see cref="BodyWidth"/> × <see cref="BodyHeight"/> with bottom corners of
/// <see cref="Radius"/>. In notch mode there are concave shoulders of radius <see cref="Shoulder"/> outside the body on
/// both sides (total width <c>w + 2s</c>). <see cref="Shoulder"/> = 0 is the capsule (all four corners rounded).
/// </summary>
public readonly record struct NotchShape(double BodyWidth, double BodyHeight, double Radius, double Shoulder)
{
    public bool IsCapsule => Shoulder <= 0;

    /// <summary>
    /// The corner radius we actually draw. Never more than half the height or width, so no lumpy shapes.
    /// </summary>
    public double EffectiveRadius => Math.Max(0, Math.Min(Radius, Math.Min(BodyHeight, BodyWidth) / 2));
}

/// <summary>The notch's geometry: the outline polygon for the window region, the hit-test, and the mode.</summary>
public static class NotchGeometry
{
    /// <summary>The default shoulder radius, in DIPs.</summary>
    public const double ShoulderDip = 14;

    /// <summary>
    /// A notch when it's docked and nothing else is at the monitor's top edge. A capsule when a taskbar or app bar has
    /// the top (the work area starts below the monitor's top), or in floating mode.
    /// </summary>
    public static ShoulderMode Resolve(PixelRect monitorBounds, PixelRect workArea, PlacementMode mode) =>
        mode == PlacementMode.Floating || workArea.Y > monitorBounds.Y ? ShoulderMode.Capsule : ShoulderMode.Notch;

    /// <summary>
    /// The outline as a clockwise polygon in physical pixels, relative to the body's top-left corner (shoulders reach
    /// to x = −s and x = w + s). Shoulders are quadratic curves, and the rounded corners are circular arcs, just like
    /// the compositor draws them.
    /// </summary>
    /// <param name="segments">How many line segments per curve (more = closer to the drawn shape).</param>
    public static IReadOnlyList<(int X, int Y)> Outline(NotchShape shape, double scale, int segments = 8)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);
        ArgumentOutOfRangeException.ThrowIfLessThan(segments, 1);
        var points = new List<(int X, int Y)>();
        foreach (var (x, y) in OutlineDip(shape, segments))
        {
            var p = ((int)Math.Round(x * scale), (int)Math.Round(y * scale));
            if (points.Count == 0 || points[^1] != p)
            {
                points.Add(p);
            }
        }

        if (points.Count > 1 && points[0] == points[^1])
        {
            points.RemoveAt(points.Count - 1);
        }

        return points;
    }

    /// <summary>
    /// Is (<paramref name="x"/>, <paramref name="y"/>), in DIPs relative to the body's top-left, inside the outline?
    /// </summary>
    public static bool Contains(NotchShape shape, double x, double y)
    {
        var poly = OutlineDip(shape, 12).ToList();
        var inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var (xi, yi) = poly[i];
            var (xj, yj) = poly[j];
            if ((yi > y) != (yj > y) && x < ((xj - xi) * (y - yi) / (yj - yi)) + xi)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    private static IEnumerable<(double X, double Y)> OutlineDip(NotchShape shape, int segments)
    {
        var w = shape.BodyWidth;
        var h = shape.BodyHeight;
        var r = shape.EffectiveRadius;
        var s = Math.Max(0, shape.Shoulder);

        if (shape.IsCapsule)
        {
            foreach (var p in Arc(r, r, r, 180, 270, segments))
            {
                yield return p; // top-left
            }

            foreach (var p in Arc(w - r, r, r, 270, 360, segments))
            {
                yield return p; // top-right
            }
        }
        else
        {
            yield return (-s, 0);
            yield return (w + s, 0);
            foreach (var p in Quad((w + s, 0), (w, 0), (w, s), segments).Skip(1))
            {
                yield return p; // right shoulder
            }
        }

        foreach (var p in Arc(w - r, h - r, r, 0, 90, segments))
        {
            yield return p; // bottom-right
        }

        foreach (var p in Arc(r, h - r, r, 90, 180, segments))
        {
            yield return p; // bottom-left
        }

        if (!shape.IsCapsule)
        {
            foreach (var p in Quad((0, s), (0, 0), (-s, 0), segments))
            {
                yield return p; // left shoulder
            }
        }
    }

    /// <summary>Points along a circular arc. Angles are in degrees with y pointing down (0° = +x, 90° = +y).</summary>
    private static IEnumerable<(double X, double Y)> Arc(double cx, double cy, double r, double fromDeg, double toDeg, int segments)
    {
        for (var i = 0; i <= segments; i++)
        {
            var a = (fromDeg + ((toDeg - fromDeg) * i / segments)) * Math.PI / 180;
            yield return (cx + (r * Math.Cos(a)), cy + (r * Math.Sin(a)));
        }
    }

    private static IEnumerable<(double X, double Y)> Quad((double X, double Y) p0, (double X, double Y) c, (double X, double Y) p1, int segments)
    {
        for (var i = 0; i <= segments; i++)
        {
            var t = (double)i / segments;
            var u = 1 - t;
            yield return ((u * u * p0.X) + (2 * u * t * c.X) + (t * t * p1.X), (u * u * p0.Y) + (2 * u * t * c.Y) + (t * t * p1.Y));
        }
    }
}
