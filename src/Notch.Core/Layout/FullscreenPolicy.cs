namespace Notch.Core.Layout;

/// <summary>A copy of the Win32 <c>QUERY_USER_NOTIFICATION_STATE</c> values (Core has no Windows reference).</summary>
public enum UserNotificationState
{
    Unknown = 0,
    NotPresent = 1,
    Busy = 2,
    RunningD3DFullScreen = 3,
    PresentationMode = 4,
    AcceptsNotifications = 5,
    QuietTime = 6,
    App = 7,
}

/// <summary>Works out if a fullscreen app is in front and the notch should hide.</summary>
public static class FullscreenPolicy
{
    /// <param name="state">What <c>SHQueryUserNotificationState</c> said.</param>
    /// <param name="foreground">The foreground window's rect, or null if there isn't one.</param>
    /// <param name="monitor">The full bounds (not the work area) of the monitor it's on.</param>
    /// <param name="foregroundIsShellOrSelf">True for the desktop, the taskbar, or the notch itself.</param>
    public static bool IsFullscreen(
        UserNotificationState state,
        PixelRect? foreground,
        PixelRect? monitor,
        bool foregroundIsShellOrSelf)
    {
        if (state is UserNotificationState.Busy
            or UserNotificationState.RunningD3DFullScreen
            or UserNotificationState.PresentationMode)
        {
            return true;
        }

        return !foregroundIsShellOrSelf && foreground is { } fg && monitor is { } mon && Covers(fg, mon);
    }

    /// <summary>
    /// Does the window cover the whole monitor? (Borderless fullscreen windows sometimes go past the edges.)
    /// </summary>
    public static bool Covers(PixelRect window, PixelRect monitor) =>
        window.X <= monitor.X && window.Y <= monitor.Y && window.Right >= monitor.Right && window.Bottom >= monitor.Bottom;
}
