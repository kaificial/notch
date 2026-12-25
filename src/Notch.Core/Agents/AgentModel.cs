using Notch.Core.Collections;

namespace Notch.Core.Agents;

/// <summary>What an agent (a coding session or one of its subagents) is doing right now.</summary>
public enum AgentPhase
{
    Idle,
    Thinking,
    Reading,
    Editing,
    Running,
    Browsing,
    Delegating,
    Planning,
    Working,
    Compacting,
    NeedsPermission,
    NeedsAnswer,
    Waiting,
    Done,
    Failed,
}

public static class AgentPhases
{
    /// <summary>The agent is stuck until the user does something.</summary>
    public static bool NeedsYou(this AgentPhase phase) => phase is AgentPhase.NeedsPermission or AgentPhase.NeedsAnswer;

    /// <summary>The agent is busy with something (not waiting, done or failed).</summary>
    public static bool IsBusy(this AgentPhase phase) => phase is AgentPhase.Thinking or AgentPhase.Reading or AgentPhase.Editing
        or AgentPhase.Running or AgentPhase.Browsing or AgentPhase.Delegating or AgentPhase.Planning or AgentPhase.Working
        or AgentPhase.Compacting;

    /// <summary>Shows right away. <see cref="AgentPhaseSmoother"/> never holds these back.</summary>
    public static bool IsImmediate(this AgentPhase phase) => phase.NeedsYou() || phase is AgentPhase.Done or AgentPhase.Failed
        or AgentPhase.Waiting or AgentPhase.Idle;
}

/// <summary>One step an agent is on, e.g. Editing / "Editing App.xaml.cs".</summary>
public sealed record AgentStep(AgentPhase Phase, string Text, DateTimeOffset At);

/// <summary>A session's main agent, or one subagent.</summary>
/// <param name="Id">"main", or the hook's <c>agent_id</c>.</param>
/// <param name="Type">What kind of subagent ("Explore"), or null for the main agent.</param>
/// <param name="LastMessage">The last thing it said, once it's done (only kept in memory).</param>
/// <param name="ToolUseId">
/// The tool call <paramref name="Step"/> is about while it runs, if the agent names its calls.
/// </param>
public sealed record AgentNode(
    string Id,
    string? Type,
    AgentStep Step,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt = null,
    string? LastMessage = null,
    string? ToolUseId = null)
{
    public const string MainId = "main";

    public AgentPhase Phase => Step.Phase;

    public bool IsRunning => EndedAt is null;
}

/// <summary>A step in a session's history.</summary>
/// <param name="Subagent">The type of subagent that did it ("Explore"), or null for the main agent.</param>
public sealed record AgentPastStep(string? Subagent, AgentStep Step);

/// <summary>A task the agent made (TaskCreate), and whether it's done.</summary>
public sealed record AgentTask(string Id, string Subject, bool Done);

/// <summary>A bit of a command to show in the warning colour.</summary>
public readonly record struct RiskSpan(int Start, int Length);

/// <summary>Something the agent can't get past until the user answers (a held hook request).</summary>
public abstract record AgentRequest(string Id);

/// <summary>Permission to run a tool.</summary>
/// <param name="ToolName">"Bash", "Edit", "mcp__notion__search"…</param>
/// <param name="Summary">One line: "wants to run", "wants to edit".</param>
/// <param name="Detail">The full command, file path or input, shown in mono.</param>
/// <param name="Risks">
/// The risky bits of <paramref name="Detail"/>. If there are any, allowing takes a second click.
/// </param>
/// <param name="CanAllowForSession">Whether we offer "Allow for session" (only for tools that just read).</param>
public sealed record PermissionAsk(
    string Id,
    string ToolName,
    string Summary,
    string Detail,
    EquatableList<RiskSpan> Risks,
    bool CanAllowForSession) : AgentRequest(Id)
{
    public bool IsRisky => Risks.Count > 0;
}

/// <summary>One option of a question.</summary>
public sealed record AgentOption(string Label, string Description);

/// <summary>One question from an AskUserQuestion call.</summary>
public sealed record AgentQuestion(string Question, string Header, EquatableList<AgentOption> Options, bool MultiSelect);

/// <summary>The agent asked the user one to four questions.</summary>
public sealed record QuestionAsk(string Id, EquatableList<AgentQuestion> Questions) : AgentRequest(Id);

/// <summary>The coding agents Notch can connect to.</summary>
public enum AgentVendor
{
    /// <summary>
    /// Anthropic's Claude Code CLI (command hooks in <c>~/.claude/settings.json</c>, through the hook shim).
    /// </summary>
    Claude,

    /// <summary>OpenAI's Codex CLI (command hooks in <c>~/.codex/hooks.json</c>, through the hook shim).</summary>
    Codex,

    /// <summary>
    /// xAI's Grok Build CLI (command hooks in <c>~/.grok/hooks/notch.json</c>, through the hook shim).
    /// </summary>
    Grok,
}

/// <summary>One agent session (one CLI terminal), with its subagents.</summary>
/// <param name="Id">The hook's session id.</param>
/// <param name="Label">The folder name of <paramref name="Cwd"/>.</param>
/// <param name="Title">The session's title, if the agent gave it one.</param>
/// <param name="Vendor">Which CLI it runs in.</param>
/// <param name="Error">Why the last turn failed, in plain words, when it's <see cref="AgentPhase.Failed"/>.</param>
/// <param name="TurnStartedAt">When the current (or last) prompt was sent, for "Done · 4 min".</param>
public sealed record AgentSession(
    string Id,
    string Label,
    string Cwd,
    string? Title,
    AgentNode Main,
    EquatableList<AgentNode> Subagents,
    EquatableList<AgentTask> Tasks,
    AgentRequest? Pending,
    string? Error,
    DateTimeOffset StartedAt,
    DateTimeOffset TurnStartedAt,
    DateTimeOffset UpdatedAt,
    bool StopRequested = false,
    AgentVendor Vendor = AgentVendor.Claude)
{
    /// <summary>How many steps <see cref="Recent"/> keeps.</summary>
    public const int RecentLimit = 8;

    /// <summary>The last few steps the session took, newest last (only kept in memory).</summary>
    public EquatableList<AgentPastStep> Recent { get; init; } = new([]);

    /// <summary>
    /// The phase the session shows as a whole. A pending request wins, then it's up to the main agent.
    /// </summary>
    public AgentPhase Phase => Pending switch
    {
        PermissionAsk => AgentPhase.NeedsPermission,
        QuestionAsk => AgentPhase.NeedsAnswer,
        _ => Main.Phase,
    };

    public int RunningSubagents => Subagents.Count(s => s.IsRunning);

    public int TasksDone => Tasks.Count(t => t.Done);
}

/// <summary>
/// For the state of an agent activity, so the manager and the mascot can read it without knowing about provider types.
/// </summary>
public interface IAgentState
{
    AgentSession Session { get; }
}
