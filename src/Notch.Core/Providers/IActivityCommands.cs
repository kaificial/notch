using Notch.Core.Activities;

namespace Notch.Core.Providers;

/// <summary>
/// Sends what the user did to whichever provider owns an activity (View → ViewModel → provider). It goes by activity
/// id, so two providers of the same kind (like a Debug fake and the real one) never get mixed up.
/// </summary>
public interface IActivityCommands
{
    /// <summary>
    /// Runs <paramref name="command"/> on the provider that owns <paramref name="activityId"/>. Never throws, it just
    /// logs failures. False if nobody owns the activity or the provider failed.
    /// </summary>
    Task<bool> ExecuteAsync(string activityId, ActivityCommand command, CancellationToken ct = default);
}
