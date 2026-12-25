namespace Notch.Core.Layout;

/// <summary>
/// Decides if the app in front should hide the notch (<c>hideInFullscreen</c> and <c>excludedApps</c>). The answer goes
/// to <c>INotchIntents.FullscreenChanged</c>, so urgent activities still get their short peek, same as with fullscreen
/// apps.
/// </summary>
public static class SuppressionPolicy
{
    /// <param name="isFullscreen">What <see cref="FullscreenPolicy.IsFullscreen"/> said.</param>
    /// <param name="hideInFullscreen">The <c>hideInFullscreen</c> setting.</param>
    /// <param name="foregroundExe">
    /// The file name of the foreground window's process (e.g. <c>vlc.exe</c>), or null.
    /// </param>
    /// <param name="excludedApps">The <c>excludedApps</c> setting (exe file names).</param>
    public static bool ShouldHide(bool isFullscreen, bool hideInFullscreen, string? foregroundExe, IEnumerable<string> excludedApps)
    {
        ArgumentNullException.ThrowIfNull(excludedApps);
        if (isFullscreen && hideInFullscreen)
        {
            return true;
        }

        return !string.IsNullOrEmpty(foregroundExe)
            && excludedApps.Any(app => string.Equals(app, foregroundExe, StringComparison.OrdinalIgnoreCase));
    }
}
