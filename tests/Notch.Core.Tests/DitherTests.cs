using Notch.Core.Dots;

namespace Notch.Core.Tests;

public sealed class DitherTests
{
    [Fact]
    public void Bayer_matrix_is_dither_kits_four_by_four()
    {
        Dither.Bayer(0, 0).Should().BeApproximately(0.5f / 16, 1e-6f);
        Dither.Bayer(1, 0).Should().BeApproximately(8.5f / 16, 1e-6f);
        Dither.Bayer(3, 3).Should().BeApproximately(5.5f / 16, 1e-6f);
        Dither.Bayer(4, 4).Should().Be(Dither.Bayer(0, 0), "it tiles");

        var all = Enumerable.Range(0, 16).Select(i => Dither.Bayer(i % 4, i / 4)).ToList();
        all.Distinct().Should().HaveCount(16);
    }

    [Fact]
    public void Shade_draws_nothing_below_the_floor_and_never_shows_holes_above_it()
    {
        Dither.Shade(0.05f, 0, 0).Should().Be(0);
        for (var i = 0; i < 16; i++)
        {
            Dither.Shade(1, i % 4, i / 4).Should().Be(1);
            Dither.Shade(0.5f, i % 4, i / 4).Should().BeInRange(0.65f * Dither.OffTier - 1e-6f, 0.65f + 1e-6f);
        }
    }
}
