using System.Text.Json;
using System.Text.Json.Nodes;
using Notch.Core.Agents;

namespace Notch.Agents.Hooks;

/// <summary>
/// Hook event names (code.claude.com/docs/en/hooks). Codex and Grok use the same names, though each has only some of
/// them plus a few of its own.
/// </summary>
public static class HookEvents
{
    public const string UserPromptSubmit = nameof(UserPromptSubmit);
    public const string PreToolUse = nameof(PreToolUse);
    public const string PostToolUse = nameof(PostToolUse);
    public const string PostToolUseFailure = nameof(PostToolUseFailure);
    public const string PermissionRequest = nameof(PermissionRequest);
    public const string Notification = nameof(Notification);
    public const string SubagentStart = nameof(SubagentStart);
    public const string SubagentStop = nameof(SubagentStop);
    public const string TaskCreated = nameof(TaskCreated);
    public const string TaskCompleted = nameof(TaskCompleted);
    public const string Stop = nameof(Stop);
    public const string StopFailure = nameof(StopFailure);
    public const string PreCompact = nameof(PreCompact);
    public const string PostCompact = nameof(PostCompact);
    public const string SessionEnd = nameof(SessionEnd);

    /// <summary>A session opened or resumed, before any prompt.</summary>
    public const string SessionStart = nameof(SessionStart);

    /// <summary>Codex: the user cut the turn short.</summary>
    public const string Interrupt = nameof(Interrupt);

    /// <summary>Grok: its own permission system said no to a tool call.</summary>
    public const string PermissionDenied = nameof(PermissionDenied);

    /// <summary>
    /// Not from an agent. This is our own connection test, run through the hook shim (<see cref="AgentConnector"/>).
    /// </summary>
    public const string NotchPing = nameof(NotchPing);

    /// <summary>
    /// A tool finished. Notch never answers these, so Claude Code runs them in the background and doesn't wait. That
    /// means they can show up after things that happened later.
    /// </summary>
    public static bool IsAfterTool(string name) => name is PostToolUse or PostToolUseFailure;

    /// <summary>Every event we hook in Claude Code, in the order we write them to settings.json.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        SessionStart, UserPromptSubmit, PreToolUse, PostToolUse, PostToolUseFailure, PermissionRequest, Notification, SubagentStart,
        SubagentStop, TaskCreated, TaskCompleted, Stop, StopFailure, PreCompact, PostCompact, SessionEnd,
    ];
}

/// <summary>
/// One hook call from a coding agent, in Claude Code's terms (the adapters translate Codex and Grok). It has the common
/// fields plus the event-specific ones Notch reads, and ignores anything it doesn't know. We keep
/// <see cref="ToolInput"/> whole because an AskUserQuestion answer has to send it back.
/// </summary>
public sealed record HookEvent(
    string Name,
    string SessionId,
    string Cwd,
    string? AgentId = null,
    string? AgentType = null,
    string? ToolName = null,
    JsonObject? ToolInput = null,
    string? ToolUseId = null,
    string? NotificationType = null,
    string? Error = null,
    string? LastAssistantMessage = null,
    string? TaskId = null,
    string? TaskSubject = null,
    string? SessionTitle = null,
    string? Trigger = null,
    AgentVendor Vendor = AgentVendor.Claude);

/// <summary>Reads a hook POST body. Null if it isn't a JSON object with a session id.</summary>
public static class HookEventParser
{
    public static HookEvent? Parse(string eventName, string body, AgentVendor vendor = AgentVendor.Claude)
    {
        ArgumentNullException.ThrowIfNull(eventName);
        return ParseObject(eventName, ParseRoot(body), vendor);
    }

    /// <summary>The body as a JSON object, or null.</summary>
    internal static JsonObject? ParseRoot(string body)
    {
        try
        {
            return JsonNode.Parse(body) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static HookEvent? ParseObject(string eventName, JsonObject? root, AgentVendor vendor)
    {
        if (root is null || Str(root, "session_id") is not { Length: > 0 } sessionId)
        {
            return null;
        }

        // The URL names the event, but if the body has a hook_event_name, that wins.
        var name = Str(root, "hook_event_name") is { Length: > 0 } n ? n : eventName;
        return new HookEvent(
            name,
            sessionId,
            Str(root, "cwd") ?? string.Empty,
            AgentId: Str(root, "agent_id"),
            AgentType: Str(root, "agent_type"),
            ToolName: Str(root, "tool_name"),
            ToolInput: root["tool_input"] as JsonObject,
            ToolUseId: Str(root, "tool_use_id"),
            NotificationType: Str(root, "notification_type"),
            Error: Str(root, "error"),
            LastAssistantMessage: Str(root, "last_assistant_message"),
            TaskId: Str(root, "task_id"),
            TaskSubject: Str(root, "task_subject"),
            SessionTitle: Str(root, "session_title"),
            Trigger: Str(root, "trigger"),
            Vendor: vendor);
    }

    internal static string? Str(JsonObject? obj, string name) =>
        obj?[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}
