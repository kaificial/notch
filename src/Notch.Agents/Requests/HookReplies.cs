using System.Text.Json.Nodes;

namespace Notch.Agents.Requests;

/// <summary>
/// The JSON bodies we answer held hooks with (code.claude.com/docs/en/hooks). A null reply means "200, empty body", so
/// Claude Code just shows its own prompt in the terminal.
/// </summary>
public static class HookReplies
{
    public const string StopReason = "Stopped from Notch";
    public const string DenyMessage = "The user denied this from Notch.";
    public const string SubagentStopReason = "The user stopped this subagent from Notch. Stop now and report back what you have so far.";

    public static string PermissionAllow(string? toolNameForSession = null)
    {
        var decision = new JsonObject { ["behavior"] = "allow" };
        if (toolNameForSession is not null)
        {
            decision["updatedPermissions"] = new JsonArray(new JsonObject
            {
                ["type"] = "addRules",
                ["rules"] = new JsonArray(new JsonObject { ["toolName"] = toolNameForSession }),
                ["behavior"] = "allow",
                ["destination"] = "session",
            });
        }

        return Specific("PermissionRequest", new JsonObject { ["decision"] = decision });
    }

    public static string PermissionDeny() =>
        Specific("PermissionRequest", new JsonObject { ["decision"] = new JsonObject { ["behavior"] = "deny", ["message"] = DenyMessage } });

    /// <summary>
    /// Answers an AskUserQuestion call. That's an allow with the original input sent back plus <c>answers</c> (question
    /// text → chosen label, multi-select labels joined with commas).
    /// </summary>
    public static string QuestionAnswer(JsonObject originalInput, IReadOnlyDictionary<string, string> answers)
    {
        ArgumentNullException.ThrowIfNull(originalInput);
        ArgumentNullException.ThrowIfNull(answers);
        var input = (JsonObject)originalInput.DeepClone();
        var map = new JsonObject();
        foreach (var (question, answer) in answers)
        {
            map[question] = answer;
        }

        input["answers"] = map;
        return Specific("PreToolUse", new JsonObject { ["permissionDecision"] = "allow", ["updatedInput"] = input });
    }

    /// <summary>Stops the whole session at this hook (<c>continue: false</c> works everywhere).</summary>
    public static string StopSession() => new JsonObject { ["continue"] = false, ["stopReason"] = StopReason }.ToJsonString();

    /// <summary>Says no to a subagent's next tool, with a message telling it to stop.</summary>
    public static string StopSubagent() =>
        Specific("PreToolUse", new JsonObject { ["permissionDecision"] = "deny", ["permissionDecisionReason"] = SubagentStopReason });

    private static string Specific(string eventName, JsonObject fields)
    {
        var output = new JsonObject { ["hookEventName"] = eventName };
        foreach (var (key, value) in fields.ToList())
        {
            fields.Remove(key);
            output[key] = value;
        }

        return new JsonObject { ["hookSpecificOutput"] = output }.ToJsonString();
    }
}
