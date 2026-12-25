namespace Notch.Core.Activities;

/// <summary>One live activity.</summary>
/// <param name="Id">Unique to this one, e.g. <c>"agent:claude:{sessionId}"</c>.</param>
/// <param name="Kind">Which family of providers it comes from.</param>
/// <param name="State">Whatever its provider needs to carry.</param>
/// <param name="IsUrgent">True when it has to jump the queue, e.g. a permission request.</param>
/// <param name="UpdatedAt">When its provider last changed it.</param>
public sealed record Activity(
    string Id,
    ActivityKind Kind,
    ActivityState State,
    bool IsUrgent,
    DateTimeOffset UpdatedAt);
