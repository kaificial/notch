namespace Notch.Core.Dots;

/// <summary>
/// The ordered-dither maths for the agent glyphs, ported from dither-kit's engine (<c>dither-paint.ts</c>): a 4 × 4
/// Bayer matrix and one colour where only the alpha changes (a lit cell is <c>0.3 + 0.7·density</c>, an unlit one 40 %
/// of that).
/// </summary>
public static class Dither
{
    /// <summary>How big a cell is in DIPs (dither-kit's <c>CELL</c>). Chunky enough to look like pixels.</summary>
    public const double CellDip = 2;

    /// <summary>Unlit cells keep this much of the lit alpha, so the shape never has holes in it.</summary>
    public const float OffTier = 0.4f;

    private static readonly float[,] Matrix = Build();

    /// <summary>The Bayer threshold (0–1) for a cell.</summary>
    public static float Bayer(int x, int y) => Matrix[y & 3, x & 3];

    /// <summary>
    /// One cell of a free-form density field. Below <paramref name="floor"/> there's nothing, otherwise the Bayer
    /// threshold decides if it's lit. That way a smooth field looks like ordered dither (the agent glyphs).
    /// </summary>
    public static float Shade(float density, int x, int y, float floor = 0.06f) =>
        density < floor ? 0 : Cell(Math.Clamp(density, 0, 1), density > Bayer(x, y));

    /// <summary>
    /// The lit/unlit alpha for a density (dither-kit: <c>k = 0.3 + 0.7·density</c>, unlit <c>k × 0.4</c>).
    /// </summary>
    private static float Cell(float density, bool lit)
    {
        var k = 0.3f + (0.7f * density);
        return Math.Clamp(lit ? k : k * OffTier, 0, 1);
    }

    private static float[,] Build()
    {
        int[,] m = { { 0, 8, 2, 10 }, { 12, 4, 14, 6 }, { 3, 11, 1, 9 }, { 15, 7, 13, 5 } };
        var t = new float[4, 4];
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                t[y, x] = (m[y, x] + 0.5f) / 16;
            }
        }

        return t;
    }
}
