using System.Numerics;
using Notch.Core.Mascot;

namespace Notch.Core.Tests;

public sealed class MascotLegRigTests
{
    // The mascot's art: legs at x = 2, 4, 7, 9, 1 × 2 cells from y 6, body bottom middle (6, 6).
    private static readonly int[] Columns = [2, 4, 7, 9];
    private static readonly float[] Tilt = [-7, -8, -8, -9];
    private static readonly Vector2 Pivot = new(6, 6);
    private const float Height = 2;
    private const float Pixel = 1f / 3; // a 2.5 DIP cell at 100% is 3 device pixels

    private static Vector2 Foot(int column) => new(column + 0.5f, 8);

    [Fact]
    public void Level_body_raised_a_pixel_stretches_the_leg_to_reach_it_plus_the_overlap()
    {
        var s = MascotLegRig.Stretch(Foot(2), Height, 0, Pivot, 0, new Vector2(0, -Pixel), Pixel);

        s.Should().BeApproximately((Height + Pixel + Pixel) / Height, 1e-5f);
    }

    [Fact]
    public void Neutral_pose_with_no_overlap_is_unstretched()
    {
        MascotLegRig.Stretch(Foot(4), Height, 0, Pivot, 0, Vector2.Zero, 0).Should().BeApproximately(1, 1e-5f);
    }

    [Theory]
    [InlineData(-1)] // look left: body tilts −3°, shifts (−1, −1) px
    [InlineData(1)]  // look right: the same, mirrored
    public void Every_leg_top_tucks_under_the_leaning_body(int side)
    {
        var bodyDegrees = 3 * side;
        var offset = new Vector2(side, -1) * Pixel;
        var body = Matrix3x2.CreateRotation(bodyDegrees * MathF.PI / 180);
        var normal = Vector2.TransformNormal(Vector2.UnitY, body);
        var edge = Pivot + offset;

        for (var i = 0; i < Columns.Length; i++)
        {
            var legDegrees = side < 0 ? Tilt[i] : -Tilt[Columns.Length - 1 - i];
            var s = MascotLegRig.Stretch(Foot(Columns[i]), Height, legDegrees, Pivot, bodyDegrees, offset, Pixel);

            // Both top corners of the stretched, tilted leg are at least the overlap inside the body, and the lower one
            // is exactly that.
            var leg = Matrix3x2.CreateRotation(legDegrees * MathF.PI / 180);
            var depths = new[] { -0.5f, 0.5f }.Select(x =>
            {
                var top = Foot(Columns[i]) + Vector2.TransformNormal(new Vector2(x, -Height * s), leg);
                return -Vector2.Dot(normal, top - edge); // how far inside the body (above its bottom edge)
            }).ToArray();

            depths.Min().Should().BeApproximately(Pixel, 1e-4f, $"leg {i} lean {side}");
            depths.Max().Should().BeGreaterThanOrEqualTo(Pixel - 1e-4f);
        }
    }

    [Fact]
    public void Legs_on_the_raised_side_extend_further()
    {
        // When it looks left the body's right side goes up, so the right legs have to reach further than the left ones.
        var offset = new Vector2(-1, -1) * Pixel;
        var stretch = Columns.Select((c, i) => MascotLegRig.Stretch(Foot(c), Height, Tilt[i], Pivot, -3, offset, Pixel)).ToArray();

        stretch[3].Should().BeGreaterThan(stretch[0]);
        stretch.Should().OnlyContain(s => s > 1);
    }
}
