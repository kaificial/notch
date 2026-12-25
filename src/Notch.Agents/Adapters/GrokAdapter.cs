using System.Text;
using System.Text.Json.Nodes;
using Notch.Agents.Hooks;
using Notch.Agents.Install;
using Notch.Core.Agents;

namespace Notch.Agents.Adapters;

/// <summary>
/// xAI Grok Build (docs.grok.com/build/features/hooks), through the hook shim. Its bodies are camelCase
/// (<c>hookEventName</c>, <c>sessionId</c>, <c>toolName</c>, <c>toolInput</c>), so we rewrite them to Claude Code's
/// snake_case and let the shared parser read them. Grok has no permission event and no question tool, and a hook can
/// only allow or deny a tool call. So Notch can watch Grok and stop it (by denying the next tool call), and that's it.
/// </summary>
/// <remarks>
/// TODO: Grok doesn't document its tool names or input field names. <see cref="ToolNames"/> maps the likely ones to
/// Claude Code's names so the steps read well. A tool we don't know still shows up, just under its own name. Check this
/// against a real Grok session and add what's missing.
/// </remarks>
public sealed class GrokAdapter(GrokHookInstaller installer) : IAgentAdapter
{
    public const string StopReason = "Stopped from Notch. Stop now and report what you have done so far.";

    /// <summary>Grok's tool name (lower case) → the Claude Code name the step classifier knows.</summary>
    public static IReadOnlyDictionary<string, string> ToolNames { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["bash"] = "Bash", ["shell"] = "Bash", ["run_command"] = "Bash", ["run_terminal_cmd"] = "Bash",
        ["read"] = "Read", ["read_file"] = "Read", ["view"] = "Read",
        ["edit"] = "Edit", ["edit_file"] = "Edit", ["str_replace"] = "Edit", ["search_replace"] = "Edit",
        ["write"] = "Write", ["write_file"] = "Write", ["create_file"] = "Write",
        ["grep"] = "Grep", ["search"] = "Grep", ["glob"] = "Glob", ["list_files"] = "Glob", ["list_dir"] = "Glob",
        ["web_search"] = "WebSearch", ["web_fetch"] = "WebFetch", ["fetch"] = "WebFetch",
        ["task"] = "Task", ["agent"] = "Task", ["todo_write"] = "TodoWrite",
    };

    public AgentVendor Vendor => AgentVendor.Grok;

    public string DisplayName => AgentNames.For(AgentVendor.Grok);

    public IHookInstaller Installer => installer;

    public bool CanHoldPermissions => false;

    public bool CanAllowForSession => false;

    public bool CanHoldQuestions => false;

    public bool CanStopSubagents => false;

    public HookEvent? Parse(string eventName, string body)
    {
        if (HookEventParser.ParseRoot(body) is not { } root)
        {
            return null;
        }

        var snake = new JsonObject();
        foreach (var (key, value) in root.ToList())
        {
            root.Remove(key);
            snake[SnakeCase(key)] = key == "toolInput" && value is JsonObject input ? SnakeKeys(input) : value;
        }

        if (HookEventParser.Str(snake, "tool_name") is { } tool && ToolNames.TryGetValue(tool, out var mapped))
        {
            snake["tool_name"] = mapped;
        }

        return HookEventParser.ParseObject(eventName, snake, AgentVendor.Grok);
    }

    public string PermissionAllow(string? toolNameForSession = null) => throw new NotSupportedException("Grok has no permission event.");

    public string PermissionDeny() => throw new NotSupportedException("Grok has no permission event.");

    public string? QuestionAnswer(JsonObject originalInput, IReadOnlyDictionary<string, string> answers) => null;

    public string? StopSession(string eventName) =>
        eventName == HookEvents.PreToolUse ? new JsonObject { ["decision"] = "deny", ["reason"] = StopReason }.ToJsonString() : null;

    public string? StopSubagent(string eventName) => null;

    /// <summary>"sessionId" → "session_id". Keys that are already snake_case stay as they are.</summary>
    public static string SnakeCase(string key)
    {
        var sb = new StringBuilder(key.Length + 4);
        foreach (var c in key)
        {
            if (char.IsUpper(c))
            {
                if (sb.Length > 0)
                {
                    sb.Append('_');
                }

                sb.Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    private static JsonObject SnakeKeys(JsonObject input)
    {
        var copy = new JsonObject();
        foreach (var (key, value) in input.ToList())
        {
            input.Remove(key);
            copy[SnakeCase(key)] = value;
        }

        return copy;
    }
}
