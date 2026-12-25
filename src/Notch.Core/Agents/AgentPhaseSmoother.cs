namespace Notch.Core.Agents;

/// <summary>
/// Keeps every step on screen for at least <see cref="MinDwell"/>, so a burst of quick tool calls (five Reads in 200
/// ms) doesn't make the text and the mascot flicker. Things that need you and end states
/// (<see cref="AgentPhases.IsImmediate"/>) always show right away. It's pure apart from what it remembers per key: you
/// pass in the time, and ask again when <see cref="Result.RecheckIn"/> says so. Not thread-safe, so callers bring their
/// own lock.
/// </summary>
public sealed class AgentPhaseSmoother
{
    public static readonly TimeSpan MinDwell = TimeSpan.FromMilliseconds(600);

    private readonly Dictionary<string, (AgentStep Shown, DateTimeOffset Since)> _shown = new(StringComparer.Ordinal);

    /// <param name="Shown">The step to show now.</param>
    /// <param name="RecheckIn">If we're holding back the latest step, ask again after this long.</param>
    public readonly record struct Result(AgentStep Shown, TimeSpan? RecheckIn);

    /// <summary>
    /// The step to show for <paramref name="key"/> (e.g. "session/agent"), given the latest step it's really on.
    /// </summary>
    public Result Smooth(string key, AgentStep latest, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(latest);

        if (!_shown.TryGetValue(key, out var current))
        {
            _shown[key] = (latest, now);
            return new(latest, null);
        }

        if (SameStep(current.Shown, latest))
        {
            _shown[key] = (latest, current.Since); // newer timestamp, same dwell
            return new(latest, null);
        }

        var held = now - current.Since;
        if (latest.Phase.IsImmediate() || held >= MinDwell)
        {
            _shown[key] = (latest, now);
            return new(latest, null);
        }

        return new(current.Shown, MinDwell - held);
    }

    /// <summary>Forget every key that starts with <paramref name="prefix"/>.</summary>
    public void ForgetPrefix(string prefix)
    {
        foreach (var key in _shown.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            _shown.Remove(key);
        }
    }

    private static bool SameStep(AgentStep a, AgentStep b) => a.Phase == b.Phase && string.Equals(a.Text, b.Text, StringComparison.Ordinal);
}
