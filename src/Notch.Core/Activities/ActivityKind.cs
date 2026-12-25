namespace Notch.Core.Activities;

/// <summary>The kinds of live activity the notch can show.</summary>
public enum ActivityKind
{
    /// <summary>
    /// A coding agent session (Claude Code, Codex, Grok), one activity each. Ranks high while working, Idle when it's
    /// done or waiting, and urgent while a permission or question is pending.
    /// </summary>
    AgentSession,

    /// <summary>
    /// What an app is playing. Never ranks, because the notch shows it as the media controls beside the mascot.
    /// </summary>
    Media,

    /// <summary>
    /// The list of every agent session (<c>AgentRosterState</c>). Never ranks by itself. It's the agent manager, and
    /// only shows when you open it.
    /// </summary>
    AgentRoster,
}
