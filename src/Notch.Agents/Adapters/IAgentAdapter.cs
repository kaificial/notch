using System.Text.Json.Nodes;
using Notch.Agents.Hooks;
using Notch.Agents.Install;
using Notch.Core.Agents;

namespace Notch.Agents.Adapters;

/// <summary>
/// The replies one agent understands. Null means "200, empty body", so the agent carries on as if Notch weren't there
/// (its own prompt, its own decision). It never means an allow the user didn't click.
/// </summary>
public interface IHookReplies
{
    /// <summary>
    /// Says yes to a permission request we're holding. With <paramref name="toolNameForSession"/>, that tool is fine
    /// for the rest of the session too.
    /// </summary>
    string PermissionAllow(string? toolNameForSession = null);

    string PermissionDeny();

    /// <summary>Answers a question we're holding, or null if the agent has no question tool.</summary>
    string? QuestionAnswer(JsonObject originalInput, IReadOnlyDictionary<string, string> answers);

    /// <summary>
    /// A reply to <paramref name="eventName"/> that stops the session, or null if that event can't carry one.
    /// </summary>
    string? StopSession(string eventName);

    /// <summary>A reply to a subagent's <paramref name="eventName"/> that stops just that subagent, or null.</summary>
    string? StopSubagent(string eventName);
}

/// <summary>
/// How to talk to one coding agent: how to read its hook bodies, what it lets Notch decide, how to answer it, and how
/// to install its hooks. Everything after <see cref="Parse"/> is shared.
/// </summary>
public interface IAgentAdapter : IHookReplies
{
    AgentVendor Vendor { get; }

    /// <summary>"Claude Code", "Codex" or "Grok".</summary>
    string DisplayName { get; }

    IHookInstaller Installer { get; }

    /// <summary>Can we hold permission requests for Allow / Deny on the notch?</summary>
    bool CanHoldPermissions { get; }

    /// <summary>Can we answer "Allow for session"? (These are Claude Code's session rules.)</summary>
    bool CanAllowForSession { get; }

    /// <summary>Can we hold question calls (AskUserQuestion) and answer them on the notch?</summary>
    bool CanHoldQuestions { get; }

    /// <summary>Can we stop just one subagent? (Only if its tool events carry its agent id.)</summary>
    bool CanStopSubagents { get; }

    /// <summary>Reads the hook body into a <see cref="HookEvent"/> from this vendor, or null to ignore it.</summary>
    HookEvent? Parse(string eventName, string body);
}

/// <summary>The names people see, shared by the adapters and the UI.</summary>
public static class AgentNames
{
    public static string For(AgentVendor vendor) => vendor switch
    {
        AgentVendor.Codex => "Codex",
        AgentVendor.Grok => "Grok",
        _ => "Claude Code",
    };

    /// <summary>The lower-case name we use in hook URLs, activity ids and shim arguments.</summary>
    public static string Slug(AgentVendor vendor) => vendor switch
    {
        AgentVendor.Codex => "codex",
        AgentVendor.Grok => "grok",
        _ => "claude",
    };

    public static AgentVendor? FromSlug(string slug) => slug switch
    {
        "claude" => AgentVendor.Claude,
        "codex" => AgentVendor.Codex,
        "grok" => AgentVendor.Grok,
        _ => null,
    };
}
