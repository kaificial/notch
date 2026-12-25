namespace Notch.Core.Manager;

/// <summary>
/// Every timing the <see cref="ActivityManager"/> uses. It's passed in, so tests can shorten or fake them along with a
/// fake <see cref="TimeProvider"/>.
/// </summary>
public sealed record NotchTimings
{
    /// <summary>How long after the pointer leaves before Peek goes back to Compact.</summary>
    public TimeSpan PeekLeaveDelay { get; init; } = TimeSpan.FromSeconds(4);

    /// <summary>How long Expanded can sit idle (no pointer over it, no input) before it collapses to Compact.</summary>
    public TimeSpan ExpandedIdle { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>If you scroll to a Primary, it stays pinned this long before priority takes over again.</summary>
    public TimeSpan ManualPin { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long an urgent agent request peeks out while the notch is suppressed (fullscreen, or the user hid it).
    /// </summary>
    public TimeSpan SuppressedUrgentPeek { get; init; } = TimeSpan.FromSeconds(4);

    public static NotchTimings Default { get; } = new();
}
