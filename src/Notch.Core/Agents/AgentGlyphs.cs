using Notch.Core.Dots;

namespace Notch.Core.Agents;

/// <summary>
/// A dither animation that loops (or plays once): <see cref="Frames"/> of cell alphas, row by row, each up for
/// <see cref="FrameMs"/>. If it only plays once, it stays on the last frame.
/// </summary>
public sealed record GlyphAnimation(int Cols, int Rows, IReadOnlyList<float[]> Frames, double FrameMs, bool Loops)
{
    public int FrameCount => Frames.Count;
}

/// <summary>
/// The little dither animation beside an agent's state text, one per phase. Each frame is a smooth density field put
/// through the 4 × 4 Bayer matrix (<see cref="Dither.Shade"/>), so it looks like proper ordered dither. It's all pure:
/// the App just paints the cells into a sprite sheet and steps through it on the compositor.
/// </summary>
public static class AgentGlyphs
{
    /// <summary>The glyph grid: 9 × 7 cells of <see cref="Dither.CellDip"/> (18 × 14 DIP).</summary>
    public const int Cols = 9;

    public const int Rows = 7;

    private const float Cx = (Cols - 1) / 2f;
    private const float Cy = (Rows - 1) / 2f;

    /// <summary>The animation for a phase, or null if there's nothing to show (idle).</summary>
    public static GlyphAnimation? For(AgentPhase phase) => phase switch
    {
        AgentPhase.Thinking => Make(12, 110, true, Orbit),
        AgentPhase.Reading => Make(12, 90, true, Scan),
        AgentPhase.Editing => Make(20, 85, true, Type),
        AgentPhase.Running => Make(8, 75, true, Stream),
        AgentPhase.Browsing => Make(12, 120, true, Globe),
        AgentPhase.Delegating => Make(12, 100, true, FanOut),
        AgentPhase.Planning => Make(16, 120, true, Checklist),
        AgentPhase.Working => Make(10, 100, true, Ripple),
        AgentPhase.Compacting => Make(12, 110, true, Squeeze),
        AgentPhase.NeedsPermission or AgentPhase.NeedsAnswer => Make(10, 100, true, Ping),
        AgentPhase.Waiting => Make(12, 160, true, Breathe),
        AgentPhase.Done => Make(7, 60, false, Check),
        AgentPhase.Failed => Make(1, 1000, false, CrossMark),
        _ => null,
    };

    private static GlyphAnimation Make(int frames, double ms, bool loops, Func<float, float, float, float> field)
    {
        var list = new float[frames][];
        for (var f = 0; f < frames; f++)
        {
            // Loops sample t in [0, 1) so the last frame runs into the first. One-shots end exactly at t = 1.
            var t = loops ? f / (float)frames : (frames == 1 ? 1 : f / (float)(frames - 1));
            var cells = new float[Cols * Rows];
            for (var y = 0; y < Rows; y++)
            {
                for (var x = 0; x < Cols; x++)
                {
                    cells[(y * Cols) + x] = Dither.Shade(field(x, y, t), x, y);
                }
            }

            list[f] = cells;
        }

        return new GlyphAnimation(Cols, Rows, list, ms, loops);
    }

    private static float Blob(float x, float y, float bx, float by, float spread) =>
        MathF.Exp(-(((x - bx) * (x - bx)) + ((y - by) * (y - by))) / spread);

    /// <summary>Thinking: three thoughts going around a faint core, the front one brightest.</summary>
    private static float Orbit(float x, float y, float t)
    {
        var d = 0.12f * Blob(x, y, Cx, Cy, 3);
        for (var k = 0; k < 3; k++)
        {
            var a = 2 * MathF.PI * (t + (k / 3f));
            var weight = 1 - (k * 0.22f);
            d += weight * Blob(x, y, Cx + (3.1f * MathF.Cos(a)), Cy + (2.3f * MathF.Sin(a)), 1.3f);
        }

        return d;
    }

    /// <summary>Reading: three lines of text with a bright bar sweeping across them.</summary>
    private static float Scan(float x, float y, float t)
    {
        int[] lineEnd = [8, 6, 7];
        var line = (int)y switch { 1 => 0, 3 => 1, 5 => 2, _ => -1 };
        if (line < 0 || x > lineEnd[line])
        {
            return 0;
        }

        var bar = (t * (Cols + 3)) - 1.5f;
        var near = MathF.Max(0, 1 - (MathF.Abs(x - bar) / 1.6f));
        return 0.3f + (0.75f * near);
    }

    /// <summary>Editing: text getting typed line by line with a blinking cursor, then a short pause.</summary>
    private static float Type(float x, float y, float t)
    {
        int[] widths = [8, 5, 7];
        int[] rows = [1, 3, 5];
        var total = widths.Sum();
        var typed = MathF.Min(total, t * 1.25f * total); // the last fifth just shows the finished text
        var before = 0;
        for (var i = 0; i < rows.Length; i++)
        {
            if ((int)y == rows[i])
            {
                var col = typed - before;
                if (x < MathF.Min(col, widths[i]))
                {
                    return 0.7f;
                }

                var cursorOn = ((int)(t * 20) % 2) == 0;
                return (int)x == (int)MathF.Floor(col) && col < widths[i] && cursorOn ? 1 : 0;
            }

            before += widths[i];
        }

        return 0;
    }

    /// <summary>Running: diagonal bands streaming to the right, like output flying past.</summary>
    private static float Stream(float x, float y, float t)
    {
        var band = 0.5f + (0.5f * MathF.Sin(2 * MathF.PI * (((x - (0.6f * y)) / 4.5f) - t)));
        return band * band;
    }

    /// <summary>Browsing: the outline of a globe, with a turning meridian and an equator that stays put.</summary>
    private static float Globe(float x, float y, float t)
    {
        var dx = (x - Cx) / 3.6f;
        var dy = (y - Cy) / 3.1f;
        var r = MathF.Sqrt((dx * dx) + (dy * dy));
        var rim = MathF.Max(0, 1 - (MathF.Abs(r - 1) * 3.2f));
        if (r > 1.15f)
        {
            return 0;
        }

        var meridianX = MathF.Cos(2 * MathF.PI * t) * MathF.Sqrt(MathF.Max(0, 1 - (dy * dy)));
        var meridian = MathF.Max(0, 1 - (MathF.Abs(dx - meridianX) * 3.5f));
        var equator = MathF.Abs(y - Cy) < 0.5f && r < 1 ? 0.45f : 0;
        return MathF.Max(rim * 0.85f, MathF.Max(meridian, equator));
    }

    /// <summary>Delegating: a dense core sending three pulses out to its helpers, each with a short trail.</summary>
    private static float FanOut(float x, float y, float t)
    {
        (float X, float Y)[] targets = [(0.5f, 0.5f), (Cols - 1.5f, 0.8f), (Cols - 1.2f, Rows - 1.2f)];
        var d = 0.9f * Blob(x, y, 1.6f, Rows - 2f, 0.9f);
        for (var k = 0; k < targets.Length; k++)
        {
            var p = (t + (k / 3f)) % 1;
            for (var trail = 0; trail < 3; trail++)
            {
                var q = MathF.Max(0, p - (trail * 0.08f));
                var px = 1.6f + ((targets[k].X - 1.6f) * q);
                var py = Rows - 2f + ((targets[k].Y - (Rows - 2f)) * q);
                d += (1 - (trail * 0.35f)) * (1 - (p * 0.4f)) * Blob(x, y, px, py, 0.55f);
            }
        }

        return d;
    }

    /// <summary>Planning: a checklist. A pen runs along each row and ticks its box, then the list clears.</summary>
    private static float Checklist(float x, float y, float t)
    {
        int[] rows = [1, 3, 5];
        int[] lengths = [5, 3, 4];
        var stage = t * 4; // rows 0..2 get written one by one, and the last quarter shows the finished list
        for (var i = 0; i < rows.Length; i++)
        {
            if ((int)y != rows[i])
            {
                continue;
            }

            var done = stage >= i + 1;
            if (x <= 1)
            {
                return done ? 1 : 0.3f; // the box
            }

            var end = 3 + lengths[i];
            if (x < 3 || x > end)
            {
                return 0;
            }

            var writing = stage >= i && !done;
            var pen = 3 + ((stage - i) * (lengths[i] + 1));
            return writing && MathF.Abs(x - pen) < 0.5f ? 1 : done || (writing && x < pen) ? 0.7f : 0.15f;
        }

        return 0;
    }

    /// <summary>Working: rings rippling out from the centre.</summary>
    private static float Ripple(float x, float y, float t)
    {
        var r = MathF.Sqrt(((x - Cx) * (x - Cx)) + (((y - Cy) * 1.25f) * ((y - Cy) * 1.25f)));
        var wave = 0.5f + (0.5f * MathF.Cos((r * 1.3f) - (2 * MathF.PI * t)));
        return wave * MathF.Max(0, 1 - (r / 5.5f));
    }

    /// <summary>Compacting: a block gets pressed down to a single line and springs back.</summary>
    private static float Squeeze(float x, float y, float t)
    {
        var half = 0.5f + (2.6f * MathF.Abs(MathF.Cos(MathF.PI * t)));
        var inside = MathF.Abs(y - Cy) <= half && x >= 1 && x <= Cols - 2;
        return inside ? 0.45f + (0.5f * (1 - (half / 3.1f))) : 0;
    }

    /// <summary>Needs you: a solid dot sending out a ring, like a ping.</summary>
    private static float Ping(float x, float y, float t)
    {
        var r = MathF.Sqrt(((x - Cx) * (x - Cx)) + (((y - Cy) * 1.2f) * ((y - Cy) * 1.2f)));
        var ring = MathF.Max(0, 1 - (MathF.Abs(r - (t * 5)) * 1.4f)) * (1 - t);
        var core = r < 1.3f ? 1 : 0;
        return MathF.Max(core, ring);
    }

    /// <summary>Waiting: a soft disc, breathing slowly.</summary>
    private static float Breathe(float x, float y, float t) =>
        (0.25f + (0.45f * (0.5f - (0.5f * MathF.Cos(2 * MathF.PI * t))))) * Blob(x, y, Cx, Cy, 6);

    /// <summary>Done: a check mark drawn stroke by stroke (plays once).</summary>
    private static float Check(float x, float y, float t)
    {
        (float X, float Y)[] path = [(1, 3), (2, 4), (3, 5), (4, 4), (5, 3), (6, 2), (7, 1)];
        var shown = (int)MathF.Round(t * path.Length);
        for (var i = 0; i < Math.Min(shown, path.Length); i++)
        {
            if (MathF.Abs(x - path[i].X) < 0.5f && MathF.Abs(y - path[i].Y) < 0.5f)
            {
                return 1;
            }
        }

        return 0;
    }

    /// <summary>Failed: a cross that doesn't move.</summary>
    private static float CrossMark(float x, float y, float _) =>
        (MathF.Abs((x - Cx) - (y - Cy)) < 0.5f || MathF.Abs((x - Cx) + (y - Cy)) < 0.5f) && MathF.Abs(y - Cy) <= 2.5f ? 1 : 0;
}
