using System.Text.Json.Nodes;
using Notch.Agents.Hooks;
using Notch.Agents.Install;
using Notch.Agents.Requests;
using Notch.Core.Agents;

namespace Notch.Agents.Adapters;

/// <summary>
/// OpenAI Codex CLI (developers.openai.com/codex/hooks). It speaks the same snake_case bodies and replies as Claude
/// Code, through the hook shim. Here's what's different:
/// <list type="bullet">
/// <item>PermissionRequest only takes allow / deny. <c>updatedPermissions</c> fails closed, so there's no "Allow for
/// session".</item>
/// <item>PreToolUse and PermissionRequest ignore <c>continue: false</c> (Codex says the hook failed and runs the tool
/// anyway). So Stop is a deny, with a reason that tells the model to stop.</item>
/// <item>There's no question tool, and subagent tool events don't say which agent they're from. So no question cards,
/// and no stopping one subagent.</item>
/// </list>
/// </summary>
public sealed class CodexAdapter(CodexHookInstaller installer) : IAgentAdapter
{
    public const string StopMessage = "The user stopped this session from Notch. Stop now: don't run more tools, and report what you have done so far.";

    public AgentVendor Vendor => AgentVendor.Codex;

    public string DisplayName => AgentNames.For(AgentVendor.Codex);

    public IHookInstaller Installer => installer;

    public bool CanHoldPermissions => true;

    public bool CanAllowForSession => false;

    public bool CanHoldQuestions => false;

    public bool CanStopSubagents => false;

    public HookEvent? Parse(string eventName, string body) => HookEventParser.Parse(eventName, body, AgentVendor.Codex);

    public string PermissionAllow(string? toolNameForSession = null) => HookReplies.PermissionAllow();

    public string PermissionDeny() => HookReplies.PermissionDeny();

    public string? QuestionAnswer(JsonObject originalInput, IReadOnlyDictionary<string, string> answers) => null;

    public string? StopSession(string eventName) => eventName switch
    {
        HookEvents.PreToolUse => Specific(HookEvents.PreToolUse, new JsonObject { ["permissionDecision"] = "deny", ["permissionDecisionReason"] = StopMessage }),
        HookEvents.PermissionRequest => Specific(HookEvents.PermissionRequest, new JsonObject { ["decision"] = new JsonObject { ["behavior"] = "deny", ["message"] = StopMessage } }),
        _ => null,
    };

    public string? StopSubagent(string eventName) => null;

    private static string Specific(string eventName, JsonObject fields)
    {
        fields.Insert(0, "hookEventName", eventName);
        return new JsonObject { ["hookSpecificOutput"] = fields }.ToJsonString();
    }
}
