using Notch.Core.Activities;
using Notch.Core.Collections;

namespace Notch.Core.Agents;

/// <summary>One session in the agent manager.</summary>
/// <param name="CanStopSubagents">Can we offer Stop on just one subagent?</param>
/// <param name="CanOpenTerminal">Can we offer Open terminal?</param>
/// <param name="IsQuiet">
/// It should be working but we haven't heard from it in ages, so its terminal may be gone.
/// </param>
public sealed record AgentRosterItem(AgentSession Session, bool CanStopSubagents, bool CanOpenTerminal, bool IsQuiet);

/// <summary>
/// Every session Notch knows about, for the agent manager. It's one activity that's always there, even when empty. It
/// never competes for the pill, and only shows when you open it.
/// </summary>
public sealed record AgentRosterState(EquatableList<AgentRosterItem> Items) : ActivityState
{
    public const string ActivityId = "agents:roster";

    public static AgentRosterState Empty { get; } = new(new EquatableList<AgentRosterItem>([]));

    /// <summary>
    /// Needs you, then working, then waiting (or failed, or gone quiet), then done. Oldest first within each.
    /// </summary>
    public static AgentRosterState From(IEnumerable<AgentRosterItem> items) =>
        new(new EquatableList<AgentRosterItem>(items.OrderBy(Group).ThenBy(i => i.Session.StartedAt).ThenBy(i => i.Session.Id, StringComparer.Ordinal)));

    private static int Group(AgentRosterItem item) => item.Session.Phase switch
    {
        var p when p.NeedsYou() => 0,
        var p when p.IsBusy() && !item.IsQuiet => 1,
        AgentPhase.Done => 3,
        _ => 2,
    };
}
