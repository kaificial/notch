namespace Notch.Core.Manager;

/// <summary>How the pill looks.</summary>
public enum NotchState
{
    Hidden,

    /// <summary>
    /// Nothing to show, but the notch stays up small with the mascot (setting "Keep Claude on the notch"). Only when
    /// <see cref="INotchIntents.SetAlwaysShow"/> is on. Otherwise an empty notch is Hidden.
    /// </summary>
    Resting,
    Compact,

    /// <summary>
    /// A request coming through while the notch is suppressed (or an optional hover). Looks like Compact.
    /// </summary>
    Peek,
    Expanded,
}
