using Notch.Core.Settings;

namespace Notch.Core.Tests.Settings;

public sealed class HotkeyGestureTests
{
    [Theory]
    [InlineData("Win+Alt+I", HotkeyModifiers.Win | HotkeyModifiers.Alt, "I", 0x49)]
    [InlineData("ctrl + shift + f12", HotkeyModifiers.Ctrl | HotkeyModifiers.Shift, "F12", 0x7B)]
    [InlineData("Control+Windows+Space", HotkeyModifiers.Ctrl | HotkeyModifiers.Win, "Space", 0x20)]
    [InlineData("Alt+0", HotkeyModifiers.Alt, "0", 0x30)]
    [InlineData("Win+PageDown", HotkeyModifiers.Win, "PageDown", 0x22)]
    public void Parses_valid_gestures(string text, HotkeyModifiers modifiers, string key, int vk)
    {
        HotkeyGesture.TryParse(text, out var g).Should().BeTrue();

        g!.Modifiers.Should().Be(modifiers);
        g.Key.Should().Be(key);
        g.VirtualKey.Should().Be(vk);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("I")]
    [InlineData("Win+")]
    [InlineData("+I")]
    [InlineData("Shift+A")]
    [InlineData("Win+Win+I")]
    [InlineData("Hyper+I")]
    [InlineData("Win+Alt+Esc")]
    [InlineData("Win+Alt+II")]
    public void Rejects_invalid_gestures(string? text)
    {
        HotkeyGesture.TryParse(text, out var g).Should().BeFalse();
        g.Should().BeNull();
    }

    [Theory]
    [InlineData("alt+win+i", "Win+Alt+I")]
    [InlineData("Shift+Alt+Ctrl+Win+F1", "Win+Ctrl+Alt+Shift+F1")]
    public void Formats_in_canonical_order(string text, string expected) =>
        HotkeyGesture.Parse(text).ToString().Should().Be(expected);

    [Fact]
    public void Every_supported_key_round_trips()
    {
        foreach (var key in HotkeyGesture.SupportedKeys)
        {
            var g = new HotkeyGesture(HotkeyModifiers.Ctrl | HotkeyModifiers.Alt, key);
            HotkeyGesture.Parse(g.ToString()).Should().Be(g);
        }
    }
}
