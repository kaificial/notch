using Notch.Core.Layout;

namespace Notch.Core.Tests;

public sealed class SuppressionPolicyTests
{
    private static readonly string[] Excluded = ["vlc.exe", "obs64.exe"];

    [Theory]
    [InlineData(true, true, "game.exe", true)]
    [InlineData(true, false, "game.exe", false)]
    [InlineData(false, true, "notepad.exe", false)]
    [InlineData(false, true, "VLC.EXE", true)]
    [InlineData(true, false, "vlc.exe", true)]
    [InlineData(false, false, null, false)]
    [InlineData(false, true, "", false)]
    public void Hides_for_fullscreen_when_enabled_or_for_an_excluded_foreground_app(
        bool fullscreen, bool hideInFullscreen, string? exe, bool expected) =>
        SuppressionPolicy.ShouldHide(fullscreen, hideInFullscreen, exe, Excluded).Should().Be(expected);
}
