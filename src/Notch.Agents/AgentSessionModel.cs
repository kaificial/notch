using Notch.Core.Activities;
using Notch.Core.Agents;

namespace Notch.Agents;

/// <summary>One agent session on the notch. <see cref="Session"/> has the smoothed steps and the vendor.</summary>
public sealed record AgentSessionState(AgentSession Session) : ActivityState, IAgentState, IWorkState
{
    public WorkPhase Work => Session.Phase switch
    {
        AgentPhase.Done => WorkPhase.Succeeded,
        var p when p.IsBusy() => WorkPhase.Working,
        _ => WorkPhase.None,
    };
}

/// <summary>How the hook server is doing. <see cref="AgentConnector"/> turns this into each agent's status.</summary>
public enum HookServerStatus
{
    Off,
    NotConnected,
    Listening,

    /// <summary>We couldn't open any local port at all.</summary>
    PortBusy,
}

/// <summary>
/// The bearer token hooks send. The App implements this (Credential Locker plus the user environment).
/// </summary>
public interface IHookTokenStore
{
    /// <summary>Gets the token, or makes and saves one the first time.</summary>
    string GetOrCreate();

    /// <summary>
    /// Puts the token in the user environment as <c>NOTCH_HOOK_TOKEN</c>, so any terminal opened from now on has it.
    /// </summary>
    void PublishToEnvironment(string token);

    /// <summary>Takes the token back out of the user environment (Disconnect).</summary>
    void RemoveFromEnvironment();
}

/// <summary>Allow / Deny / "Allow for session" / Terminal on a permission card.</summary>
public sealed record PermissionChoice(string RequestId, AgentChoice Choice) : ActivityCommand;

/// <summary>
/// The answers on a question card (question text → label, multi-select joined with commas). Empty means Terminal.
/// </summary>
public sealed record AnswerQuestion(string RequestId, IReadOnlyDictionary<string, string> Answers) : ActivityCommand;

/// <summary>Stop the session at its next step, or just one subagent if <see cref="AgentId"/> is set.</summary>
public sealed record StopAgent(AgentVendor Vendor, string SessionId, string? AgentId = null) : ActivityCommand;

/// <summary>Hide a finished or waiting session from the notch until something else happens in it.</summary>
public sealed record DismissSession(AgentVendor Vendor, string SessionId) : ActivityCommand;

/// <summary>Bring the session's terminal to the front, or open one in its folder.</summary>
public sealed record OpenTerminal(AgentVendor Vendor, string SessionId) : ActivityCommand;

public enum AgentChoice
{
    Allow,
    AllowForSession,
    Deny,
    Terminal,
}
