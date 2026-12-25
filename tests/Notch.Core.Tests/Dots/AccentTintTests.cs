using Notch.Core.Dots;

namespace Notch.Core.Tests.Dots;

public sealed class AccentTintTests
{
    private static readonly (byte R, byte G, byte B) Card = (0x15, 0x15, 0x18);
    private static readonly (byte R, byte G, byte B) Text = (0xED, 0xED, 0xEF);

    [Fact]
    public void Mix_ends_are_the_inputs()
    {
        AccentTint.Mix((255, 0, 0), (0, 0, 255), 1).Should().Be(((byte)255, (byte)0, (byte)0));
        AccentTint.Mix((255, 0, 0), (0, 0, 255), 0).Should().Be(((byte)0, (byte)0, (byte)255));
        AccentTint.Mix((200, 100, 0), (0, 0, 0), 0.5).Should().Be(((byte)100, (byte)50, (byte)0));
    }

    [Fact]
    public void Contrast_matches_wcag_extremes()
    {
        AccentTint.Contrast((0, 0, 0), (255, 255, 255)).Should().BeApproximately(21, 0.01);
        AccentTint.Contrast((10, 20, 30), (10, 20, 30)).Should().BeApproximately(1, 1e-9);
    }

    [Theory]
    [InlineData(0x6E, 0x9B, 0xFF)] // the default blue
    [InlineData(0x4A, 0xDE, 0x80)] // green
    [InlineData(0xFB, 0xBF, 0x24)] // amber
    [InlineData(0xFF, 0xFF, 0xFF)] // a white custom accent
    [InlineData(0xFF, 0xFF, 0x00)] // the brightest yellow
    public void Deep_keeps_light_text_readable(byte r, byte g, byte b)
    {
        var fill = AccentTint.Deep((r, g, b), Card, Text);

        AccentTint.Contrast(fill, Text).Should().BeGreaterThanOrEqualTo(4.5);
        fill.Should().NotBe(Card, "every accent keeps some of its colour");
    }

    [Fact]
    public void Deep_uses_the_preferred_amount_when_it_is_already_readable()
    {
        var accent = ((byte)0x1B, (byte)0x43, (byte)0x32); // dark green, readable at any mix
        AccentTint.Deep(accent, Card, Text, preferred: 0.55).Should().Be(AccentTint.Mix(accent, Card, 0.55));
    }
}
