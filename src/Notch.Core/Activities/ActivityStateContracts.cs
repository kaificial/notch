namespace Notch.Core.Activities;

/// <summary>How a piece of background work is going, for the mascot's mood (see <c>MascotMoodRules</c>).</summary>
public enum WorkPhase
{
    None,
    Working,
    Succeeded,
}

/// <summary>
/// For the state of any activity the user is waiting on (like an agent session), so the mascot can look busy while it
/// runs and celebrate when it works out.
/// </summary>
public interface IWorkState
{
    WorkPhase Work { get; }
}
