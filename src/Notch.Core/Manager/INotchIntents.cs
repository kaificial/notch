namespace Notch.Core.Manager;

/// <summary>
/// What the user, and whatever's going on around us, can tell the notch. The App's view model calls these, and the
/// <see cref="ActivityManager"/> decides what they mean. All thread-safe.
/// </summary>
public interface INotchIntents
{
    /// <summary>The pointer moved onto the pill.</summary>
    void Hover();

    /// <summary>The pointer left the pill.</summary>
    void HoverEnd();

    /// <summary>Someone clicked the pill (or tapped it, or used the keyboard).</summary>
    void Click();

    /// <summary>Someone pressed the global hotkey.</summary>
    void Hotkey();

    /// <summary>
    /// Open one activity (e.g. the agent manager from the toolbar). Expands showing <paramref name="activityId"/>, even
    /// if it isn't in the running for the pill right now. Ask again while it's expanded and the notch collapses.
    /// Ignored while suppressed, or if there's no such activity.
    /// </summary>
    void Open(string activityId);

    /// <summary>
    /// Keep one activity in front for <see cref="NotchTimings.ManualPin"/>, just like scrolling to it would. Something
    /// urgent still takes over. Ignored if there's no such activity.
    /// </summary>
    void Pin(string activityId);

    /// <summary>
    /// The user did something inside Expanded that wasn't a pointer move (like typing an answer), so it's not idle.
    /// </summary>
    void Interacted();

    /// <summary>Someone pressed Esc.</summary>
    void Escape();

    /// <summary>The user clicked somewhere outside the expanded pill.</summary>
    void OutsideClick();

    /// <summary>Scroll wheel over the pill. <paramref name="direction"/> is +1 (next) or -1 (previous).</summary>
    void Scroll(int direction);

    /// <summary>
    /// A two-finger sideways swipe on the touchpad, over the pill. Cycles like <see cref="Scroll"/> but doesn't wrap
    /// around. False means there's nowhere to go (end of the list, only one candidate, Expanded, suppressed), so the
    /// view can do its rubber-band animation.
    /// </summary>
    bool Swipe(int direction);

    /// <summary>A fullscreen app or presentation came to the front, or left.</summary>
    void FullscreenChanged(bool isFullscreen);

    /// <summary>Hide the notch until <paramref name="until"/> ("hide for 1 hour"). Null brings it back.</summary>
    void UserHideUntil(DateTimeOffset? until);

    /// <summary>
    /// When this is on, an empty notch stays up small with the mascot and doesn't hide (setting "Keep Claude on the
    /// notch"). Suppression (fullscreen, "hide for") still hides it.
    /// </summary>
    void SetAlwaysShow(bool enabled);
}
