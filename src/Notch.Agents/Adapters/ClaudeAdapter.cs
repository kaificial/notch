using System.Text.Json.Nodes;
using Notch.Agents.Hooks;
using Notch.Agents.Install;
using Notch.Agents.Requests;
using Notch.Core.Agents;

namespace Notch.Agents.Adapters;

/// <summary>
/// Claude Code: command hooks in <c>~/.claude/settings.json</c>, and it can do everything (permission and question
/// cards, session rules, stopping a single subagent). Grok Build reads that file too and calls the same hooks with its
/// own camelCase bodies. We drop those here, since Grok's own hooks already tell us about its sessions.
/// </summary>
public sealed class ClaudeAdapter(ClaudeHookInstaller installer) : IAgentAdapter
{
    public AgentVendor Vendor => AgentVendor.Claude;

    public string DisplayName => AgentNames.For(AgentVendor.Claude);

    public IHookInstaller Installer => installer;

    public bool CanHoldPermissions => true;

    public bool CanAllowForSession => true;

    public bool CanHoldQuestions => true;

    public bool CanStopSubagents => true;

    public HookEvent? Parse(string eventName, string body)
    {
        var root = HookEventParser.ParseRoot(body);
        return IsGrokEcho(root) ? null : HookEventParser.ParseObject(eventName, root, AgentVendor.Claude);
    }

    /// <summary>
    /// Is this Grok Build calling a Claude Code hook? You can tell by the camelCase fields and the missing snake_case
    /// session id.
    /// </summary>
    public static bool IsGrokEcho(JsonObject? root) =>
        root is not null && root["session_id"] is null
        && (root["hookEventName"] is not null || root["sessionId"] is not null || root["workspaceRoot"] is not null);

    public string PermissionAllow(string? toolNameForSession = null) => HookReplies.PermissionAllow(toolNameForSession);

    public string PermissionDeny() => HookReplies.PermissionDeny();

    public string? QuestionAnswer(JsonObject originalInput, IReadOnlyDictionary<string, string> answers) =>
        HookReplies.QuestionAnswer(originalInput, answers);

    /// <summary>
    /// <c>continue: false</c> works on any event, but we only send it on the ones that come before the next step.
    /// </summary>
    public string? StopSession(string eventName) =>
        eventName is HookEvents.PreToolUse or HookEvents.PermissionRequest ? HookReplies.StopSession() : null;

    public string? StopSubagent(string eventName) => eventName == HookEvents.PreToolUse ? HookReplies.StopSubagent() : null;
}
