namespace Notch.Core.Activities;

/// <summary>What a provider sends out when an activity changes.</summary>
public abstract record ActivityEvent(string ActivityId);

/// <summary>A new activity showed up.</summary>
public sealed record ActivityStarted(Activity Activity) : ActivityEvent(Activity.Id);

/// <summary>An activity we already had changed.</summary>
public sealed record ActivityUpdated(Activity Activity) : ActivityEvent(Activity.Id);

/// <summary>An activity went away.</summary>
public sealed record ActivityEnded(string ActivityId) : ActivityEvent(ActivityId);
