using Notch.Core.Activities;

namespace Notch.Core.Manager;

/// <summary>Everything the pill needs to draw one moment.</summary>
/// <param name="State">How the pill looks right now.</param>
/// <param name="Primary">The main activity, or null when hidden.</param>
/// <param name="Secondary">What's in the split bubble, if anything.</param>
/// <param name="Others">The rest, in priority order. Scrolling goes through these.</param>
public sealed record NotchSnapshot(
    NotchState State,
    Activity? Primary,
    Activity? Secondary,
    IReadOnlyList<Activity> Others)
{
    /// <summary>Nothing to show.</summary>
    public static NotchSnapshot Hidden { get; } = new(NotchState.Hidden, null, null, []);

    /// <summary>Nothing to show, but the resting notch (just the mascot) stays up.</summary>
    public static NotchSnapshot Resting { get; } = new(NotchState.Resting, null, null, []);
}
