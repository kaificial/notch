using Notch.Core.Activities;
using Notch.Core.Agents;
using Notch.Core.Manager;

namespace Notch.Core.Mascot;

/// <summary>What the mascot on the notch is up to.</summary>
public enum MascotMood
{
    /// <summary>Nothing needs you. Breathes, blinks, looks around now and then.</summary>
    Idle,

    /// <summary>Something you're waiting on is running (an agent at work). Steps on the spot, eyes down.</summary>
    Working,

    /// <summary>Work just finished! One hop, then back to Idle.</summary>
    Celebrate,

    /// <summary>Agent thinking: eyes drift up and across, a finger taps, thought bubbles rise one by one.</summary>
    Ponder,

    /// <summary>Agent reading: holds a page, eyes run along the lines, and the page dips at each line break.</summary>
    Scan,

    /// <summary>Agent editing: types on a little keyboard, hands taking turns, a key flashing on each stroke.</summary>
    Type,

    /// <summary>
    /// Agent running a command: jogs on the spot leaning forward, arms pumping, speed lines flying past.
    /// </summary>
    Jog,

    /// <summary>Agent browsing: sweeps the horizon with a telescope, its lens glinting.</summary>
    Lookout,

    /// <summary>Agent handing work to subagents: conducts with both arms, tossing out sparks of work.</summary>
    Conduct,

    /// <summary>Agent compacting its context: squashed flat, eyes squeezed shut, then springs back.</summary>
    Squash,

    /// <summary>Agent needs you (a permission or a question): hand up and waving, a "!" bobbing overhead.</summary>
    HandUp,

    /// <summary>Agent waiting for your next prompt: looks up at you, tapping a foot.</summary>
    Tap,
}

/// <summary>Picks the mascot's mood from a snapshot. It's pure, so the App only has to bind the result.</summary>
public static class MascotMoodRules
{
    public static MascotMood For(NotchSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Activity?[] shown = [snapshot.Primary, snapshot.Secondary, .. snapshot.Others];

        // An agent that's stuck on you beats everything. After that it's whatever the primary agent is doing.
        if (Array.Exists(shown, a => a?.State is IAgentState { Session.Phase: var p } && p.NeedsYou()))
        {
            return MascotMood.HandUp;
        }

        if (snapshot.Primary?.State is IAgentState agent && ForAgent(agent.Session.Phase) is { } agentMood)
        {
            return agentMood;
        }

        if (Array.Exists(shown, a => Phase(a) == WorkPhase.Working))
        {
            return MascotMood.Working;
        }

        if (Phase(snapshot.Primary) == WorkPhase.Succeeded)
        {
            return MascotMood.Celebrate;
        }

        return MascotMood.Idle;
    }

    /// <summary>
    /// Whose character gets the mascot slot: the vendor of the agent that picks the mood (one that needs you, wherever
    /// it is, or the primary agent). If no agent is in front it's Claude, so the mascot shows.
    /// </summary>
    public static AgentVendor VendorFor(NotchSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Activity?[] shown = [snapshot.Primary, snapshot.Secondary, .. snapshot.Others];
        var needy = Array.Find(shown, a => a?.State is IAgentState { Session.Phase: var p } && p.NeedsYou());
        return (needy ?? snapshot.Primary)?.State is IAgentState agent ? agent.Session.Vendor : AgentVendor.Claude;
    }

    /// <summary>The mood for an agent phase. Null means use the general rules (idle, failed).</summary>
    public static MascotMood? ForAgent(AgentPhase phase) => phase switch
    {
        AgentPhase.Thinking or AgentPhase.Planning => MascotMood.Ponder,
        AgentPhase.Reading => MascotMood.Scan,
        AgentPhase.Editing => MascotMood.Type,
        AgentPhase.Running => MascotMood.Jog,
        AgentPhase.Browsing => MascotMood.Lookout,
        AgentPhase.Delegating => MascotMood.Conduct,
        AgentPhase.Compacting => MascotMood.Squash,
        AgentPhase.NeedsPermission or AgentPhase.NeedsAnswer => MascotMood.HandUp,
        AgentPhase.Working => MascotMood.Working,
        AgentPhase.Waiting => MascotMood.Tap,
        AgentPhase.Done => MascotMood.Celebrate,
        _ => null,
    };

    private static WorkPhase Phase(Activity? activity) => activity?.State is IWorkState w ? w.Work : WorkPhase.None;
}
