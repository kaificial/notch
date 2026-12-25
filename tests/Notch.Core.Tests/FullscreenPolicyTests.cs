using Notch.Core.Layout;

namespace Notch.Core.Tests;

public sealed class FullscreenPolicyTests
{
    private static readonly PixelRect Monitor = new(0, 0, 1920, 1080);

    [Theory]
    [InlineData(UserNotificationState.Busy)]
    [InlineData(UserNotificationState.RunningD3DFullScreen)]
    [InlineData(UserNotificationState.PresentationMode)]
    public void Fullscreen_notification_states_hide_regardless_of_window(UserNotificationState state) =>
        FullscreenPolicy.IsFullscreen(state, null, null, foregroundIsShellOrSelf: true).Should().BeTrue();

    [Fact]
    public void Window_covering_monitor_counts_as_fullscreen() =>
        FullscreenPolicy.IsFullscreen(UserNotificationState.AcceptsNotifications, Monitor, Monitor, false)
            .Should().BeTrue();

    [Fact]
    public void Borderless_window_extending_past_edges_counts_as_fullscreen() =>
        FullscreenPolicy.IsFullscreen(
                UserNotificationState.AcceptsNotifications, new PixelRect(-8, -8, 1936, 1096), Monitor, false)
            .Should().BeTrue();

    [Fact]
    public void Maximized_window_above_taskbar_is_not_fullscreen() =>
        FullscreenPolicy.IsFullscreen(
                UserNotificationState.AcceptsNotifications, new PixelRect(0, 0, 1920, 1032), Monitor, false)
            .Should().BeFalse();

    [Fact]
    public void Desktop_or_self_covering_monitor_is_not_fullscreen() =>
        FullscreenPolicy.IsFullscreen(UserNotificationState.AcceptsNotifications, Monitor, Monitor, true)
            .Should().BeFalse();

    [Fact]
    public void No_foreground_window_is_not_fullscreen() =>
        FullscreenPolicy.IsFullscreen(UserNotificationState.QuietTime, null, Monitor, false)
            .Should().BeFalse();
}
