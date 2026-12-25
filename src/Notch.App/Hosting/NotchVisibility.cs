using Notch.Core.Manager;
using Microsoft.Extensions.Logging;

namespace Notch.App.Hosting;

/// <summary>
/// When the user asks to hide the notch, from the tray (Show/Hide, Hide for 1 hour) or the quick hide (hotkey,
/// right-click). The manager does the hiding. This just remembers until when, so the tray menu can say "Show" while
/// it's hidden.
/// </summary>
public sealed partial class NotchVisibility(INotchIntents intents, TimeProvider time, ILogger<NotchVisibility> logger)
{
    /// <summary>How long the quick hide lasts. Long enough to reach a browser tab under the notch.</summary>
    public static readonly TimeSpan QuickHideLength = TimeSpan.FromSeconds(3);

    private DateTimeOffset? _until;

    public bool IsHidden => _until is { } until && time.GetUtcNow() < until;

    /// <summary>Hides until <see cref="Show"/>.</summary>
    public void Hide() => Set(DateTimeOffset.MaxValue);

    public void HideFor(TimeSpan duration) => Set(time.GetUtcNow() + duration);

    /// <summary>
    /// The hide hotkey: out of the way for <see cref="QuickHideLength"/>, or right back if it's already hidden.
    /// </summary>
    public void ToggleQuickHide()
    {
        if (IsHidden)
        {
            Show();
        }
        else
        {
            QuickHide();
        }
    }

    /// <summary>Gets the notch out of the way for <see cref="QuickHideLength"/> (you right-clicked it).</summary>
    public void QuickHide() => HideFor(QuickHideLength);

    public void Show() => Set(null);

    public void Toggle()
    {
        if (IsHidden)
        {
            Show();
        }
        else
        {
            Hide();
        }
    }

    private void Set(DateTimeOffset? until)
    {
        _until = until;
        intents.UserHideUntil(until);
        if (until is null)
        {
            LogShown(logger);
        }
        else if (until == DateTimeOffset.MaxValue)
        {
            LogHidden(logger);
        }
        else
        {
            LogHiddenUntil(logger, until.Value);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "User: show the notch")]
    private static partial void LogShown(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "User: hide the notch until shown again")]
    private static partial void LogHidden(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "User: hide the notch until {Until:HH:mm:ss}")]
    private static partial void LogHiddenUntil(ILogger logger, DateTimeOffset until);
}
