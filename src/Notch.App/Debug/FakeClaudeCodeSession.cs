#if DEBUG
using Notch.Core.Agents;

namespace Notch.App.Debug;

/// <summary>How the demo answers a card by itself (through the real view model, as if you clicked).</summary>
internal enum FakeAnswer
{
    None,

    /// <summary>Allow, then "Allow anyway" (the risky two-click flow).</summary>
    Permission,

    /// <summary>Page 1: pick an option. Page 2: tick two options and Submit.</summary>
    Question,
}

/// <summary>
/// One scripted hook: its event, its body, how long to wait after it, and how the demo answers it (if it's held).
/// </summary>
internal sealed record FakeHook(string Name, string Body, int PauseMs = 0, FakeAnswer Answer = FakeAnswer.None, AgentVendor Vendor = AgentVendor.Claude)
{
    public bool Held => Answer != FakeAnswer.None;
}

/// <summary>
/// A ~26 s scripted Claude Code session for the Debug menu (Ctrl+Alt+Shift+C). It goes through the real provider, so
/// every agent state, mood and dither glyph shows up once: thinking, reading, planning, two subagents, browsing, a
/// risky permission (Allow → Allow anyway), a command, a two-page question (answered), editing, compacting, done,
/// waiting. The hook shapes follow code.claude.com/docs/en/hooks. Most states hold for ~2 s (thinking and delegating
/// ~1.2 s). The smoother keeps every state up for at least 600 ms, so with no pause between two of them the first would
/// get cut short.
/// </summary>
internal static class FakeClaudeCodeSession
{
    private const string Common = "\"session_id\":\"fake-session\",\"cwd\":\"C:\\\\src\\\\lintel\",\"permission_mode\":\"default\"";
    private const string App = "C:\\\\src\\\\lintel\\\\src\\\\Notch.App\\\\";

    private const string CodexCommon = "\"session_id\":\"fake-codex\",\"cwd\":\"C:\\\\src\\\\api\",\"turn_id\":\"t1\"";
    private const string GrokCommon = "\"sessionId\":\"fake-grok\",\"cwd\":\"C:\\\\src\\\\notes\",\"workspaceRoot\":\"C:\\\\src\\\\notes\"";

    // These have to come before Script. Static initialisers run in order, and Script uses both.
    public static FakeHook Permission { get; } =
        Hook("PermissionRequest", Tool("Bash", "{\"command\":\"git push --force origin main\",\"description\":\"Push the branch\"}"), answer: FakeAnswer.Permission);

    public static FakeHook Question { get; } = Hook(
        "PreToolUse",
        "\"tool_name\":\"AskUserQuestion\",\"tool_use_id\":\"fake-q\",\"tool_input\":{\"questions\":["
        + "{\"question\":\"Two sessions each hold a lock the other needs. What should the tracker do?\",\"header\":\"Deadlock\",\"multiSelect\":false,\"options\":["
        + "{\"label\":\"Time out the newer one\",\"description\":\"Breaks the cycle; it retries later\"},"
        + "{\"label\":\"Wait for both\",\"description\":\"Simple, but can wait forever\"}]},"
        + "{\"question\":\"Which inputs should the hook parser reject?\",\"header\":\"Edge cases\",\"multiSelect\":true,\"options\":["
        + "{\"label\":\"Missing session id\",\"description\":\"Can't be tied to a session\"},"
        + "{\"label\":\"Unknown event name\",\"description\":\"Newer Claude Code versions add events\"},"
        + "{\"label\":\"Empty body\",\"description\":\"Nothing to read\"}]}]}",
        answer: FakeAnswer.Question);

    // Thinking and delegating are short (~1.2 s, still above the smoother's 600 ms floor). The rest hold for ~2 s.
    public static IReadOnlyList<FakeHook> Script { get; } =
    [
        Hook("UserPromptSubmit", "\"prompt\":\"(fake)\"", 1200),                                                    // Ponder · orbit
        Hook("PreToolUse", Tool("Read", $"{{\"file_path\":\"{App}App.xaml.cs\"}}"), 2000),                          // Scan · reading bar
        Hook("PreToolUse", Tool("TodoWrite", "{}")),                                                                // Ponder · checklist
        Hook("TaskCreated", "\"task_id\":\"1\",\"task_subject\":\"Find the call sites\""),
        Hook("TaskCreated", "\"task_id\":\"2\",\"task_subject\":\"Update the view\""),
        Hook("TaskCreated", "\"task_id\":\"3\",\"task_subject\":\"Run the tests\"", 1200),
        Hook("PreToolUse", Tool("Agent", "{\"subagent_type\":\"Explore\",\"description\":\"Find call sites\"}")),   // Conduct · fan-out
        Hook("SubagentStart", Agent("fake-explore")),
        Hook("SubagentStart", Agent("fake-review", "code-reviewer")),
        Hook("PreToolUse", Agent("fake-explore") + "," + Tool("Grep", "{\"pattern\":\"SetShown\"}")),
        Hook("PreToolUse", Agent("fake-review", "code-reviewer") + "," + Tool("Read", $"{{\"file_path\":\"{App}NotchWindow.xaml.cs\"}}"), 1300),
        Hook("SubagentStop", Agent("fake-explore") + ",\"last_assistant_message\":\"Found 3 call sites.\""),
        Hook("SubagentStop", Agent("fake-review", "code-reviewer") + ",\"last_assistant_message\":\"Looks fine.\""),
        Hook("TaskCompleted", "\"task_id\":\"1\"", 400),
        Hook("PreToolUse", Tool("WebFetch", "{\"url\":\"https://learn.microsoft.com/windows/apps/winui/\"}"), 2000), // Lookout · globe
        Hook("PreToolUse", Tool("Bash", "{\"command\":\"git push --force origin main\"}")),
        Permission,                                                                                                  // HandUp · ping, card
        Hook("PreToolUse", Tool("Bash", "{\"command\":\"dotnet test tests/Notch.Core.Tests\"}"), 2000),            // Jog · stream
        Question,                                                                                                    // HandUp · ping, cards 1/2, 2/2
        Hook("PreToolUse", Tool("Edit", $"{{\"file_path\":\"{App}Controls\\\\NotchHost.xaml.cs\"}}"), 2000),       // Type · typing
        Hook("TaskCompleted", "\"task_id\":\"2\""),
        Hook("PreCompact", "\"trigger\":\"auto\"", 2000),                                                          // Squash · squeeze
        Hook("PostCompact", "\"trigger\":\"auto\""),
        Hook("TaskCompleted", "\"task_id\":\"3\""),
        Hook("Stop", "\"stop_hook_active\":false,\"last_assistant_message\":\"Done.\"", 2200),                       // Celebrate · check
        Hook("Notification", "\"notification_type\":\"idle_prompt\",\"message\":\"Claude is waiting for your input\"", 1900), // Tap · breathe
        Hook("SessionEnd", "\"reason\":\"prompt_input_exit\""),
    ];

    /// <summary>
    /// A few sessions at once for the agent manager: Claude Code with subagents, tasks and history, a Claude Code
    /// session that's done, Codex at work and Grok waiting. They stick around until <see cref="CrowdEnd"/>.
    /// </summary>
    public static IReadOnlyList<FakeHook> Crowd { get; } =
    [
        Hook("UserPromptSubmit", "\"prompt\":\"(fake)\""),
        Hook("PreToolUse", Tool("Read", $"{{\"file_path\":\"{App}App.xaml.cs\"}}")),
        Hook("TaskCreated", "\"task_id\":\"1\",\"task_subject\":\"Find the call sites\""),
        Hook("TaskCreated", "\"task_id\":\"2\",\"task_subject\":\"Update the view\""),
        Hook("TaskCreated", "\"task_id\":\"3\",\"task_subject\":\"Run the tests\""),
        Hook("TaskCompleted", "\"task_id\":\"1\""),
        Hook("PreToolUse", Tool("Agent", "{\"subagent_type\":\"Explore\",\"description\":\"Find call sites\"}")),
        Hook("SubagentStart", Agent("fake-explore")),
        Hook("SubagentStart", Agent("fake-review", "code-reviewer")),
        Hook("PreToolUse", Agent("fake-explore") + "," + Tool("Grep", "{\"pattern\":\"SetShown\"}")),
        Hook("PreToolUse", Agent("fake-review", "code-reviewer") + "," + Tool("Read", $"{{\"file_path\":\"{App}NotchWindow.xaml.cs\"}}")),
        Hook("SubagentStop", Agent("fake-explore") + ",\"last_assistant_message\":\"Found 3 call sites: the host, the selector and the usage view.\""),
        Other(AgentVendor.Claude, "UserPromptSubmit", "\"session_id\":\"fake-done\",\"cwd\":\"C:\\\\src\\\\website\""),
        Other(AgentVendor.Claude, "Stop", "\"session_id\":\"fake-done\",\"cwd\":\"C:\\\\src\\\\website\",\"last_assistant_message\":\"The form now checks the address before it is sent.\""),
        Other(AgentVendor.Codex, "UserPromptSubmit", CodexCommon),
        Other(AgentVendor.Codex, "PreToolUse", CodexCommon + "," + Tool("Bash", "{\"command\":\"dotnet test\"}")),
        Other(AgentVendor.Grok, "UserPromptSubmit", GrokCommon),
        Other(AgentVendor.Grok, "Stop", GrokCommon),
    ];

    public static IReadOnlyList<FakeHook> CrowdEnd { get; } =
    [
        Hook("SessionEnd", "\"reason\":\"prompt_input_exit\""),
        Other(AgentVendor.Claude, "SessionEnd", "\"session_id\":\"fake-done\",\"cwd\":\"C:\\\\src\\\\website\""),
        Other(AgentVendor.Codex, "SessionEnd", CodexCommon),
        Other(AgentVendor.Grok, "SessionEnd", GrokCommon),
    ];

    /// <summary>
    /// The characters one at a time: Claude, then Codex, then Grok, each alone through every mood and dither glyph for
    /// ~27 s. No cards here. "Needs you" comes from a notification, so there's nothing to answer.
    /// </summary>
    public static IReadOnlyList<FakeHook> Showcase { get; } =
        [.. new[] { AgentVendor.Claude, AgentVendor.Codex, AgentVendor.Grok }.SelectMany(ShowcaseOf)];

    public static IReadOnlyList<FakeHook> ShowcaseEnd { get; } = [.. Showcase.Where(h => h.Name == "SessionEnd")];

    public static string ShowcaseSession(AgentVendor vendor) => $"fake-showcase-{vendor}";

    private static IEnumerable<FakeHook> ShowcaseOf(AgentVendor vendor)
    {
        return
        [
            Step("UserPromptSubmit", "\"prompt\":\"(fake)\"", 2400),                                              // Ponder · orbit
            Step("PreToolUse", Tool("Read", "{\"file_path\":\"App.xaml.cs\"}"), 2400),                            // Scan · reading bar
            Step("PreToolUse", Tool("TodoWrite", "{}"), 1900),                                                    // Ponder · checklist
            Step("PreToolUse", Tool("Agent", "{\"subagent_type\":\"Explore\"}"), 2100),                           // Conduct · fan-out
            Step("PreToolUse", Tool("WebFetch", "{\"url\":\"https://learn.microsoft.com/windows/\"}"), 2800),     // Lookout · globe
            Step("Notification", "\"notification_type\":\"permission_prompt\",\"message\":\"(fake)\"", 2600),   // HandUp · ping
            Step("PreToolUse", Tool("Bash", "{\"command\":\"dotnet test\"}"), 2400),                              // Jog · stream
            Step("PreToolUse", Tool("Edit", "{\"file_path\":\"NotchHost.xaml.cs\"}"), 2200),                      // Type · typing
            Step("PreToolUse", Tool("mcp__notion__search", "{}"), 2200),                                          // Working · ripple
            Step("PreCompact", "\"trigger\":\"auto\"", 2200),                                                     // Squash · squeeze
            Step("Stop", "\"stop_hook_active\":false", 2600),                                                     // Celebrate · check
            Step("Notification", "\"notification_type\":\"idle_prompt\",\"message\":\"(fake)\"", 2400),         // Tap · breathe
            Step("SessionEnd", "\"reason\":\"prompt_input_exit\"", 700),
        ];

        // Named after the agent, so the notch says whose turn it is.
        FakeHook Step(string name, string fields, int pauseMs) =>
            Other(vendor, name, $"\"session_id\":\"{ShowcaseSession(vendor)}\",\"cwd\":\"C:\\\\src\\\\{vendor}\",{fields}") with { PauseMs = pauseMs };
    }

    private static FakeHook Other(AgentVendor vendor, string name, string fields) =>
        new(name, $"{{\"{(vendor == AgentVendor.Grok ? "hookEventName" : "hook_event_name")}\":\"{name}\",{fields}}}", Vendor: vendor);

    private static string Tool(string name, string input) => $"\"tool_name\":\"{name}\",\"tool_input\":{input}";

    private static string Agent(string id, string type = "Explore") => $"\"agent_id\":\"{id}\",\"agent_type\":\"{type}\"";

    private static FakeHook Hook(string name, string fields, int pauseMs = 0, FakeAnswer answer = FakeAnswer.None) =>
        new(name, $"{{{Common},\"hook_event_name\":\"{name}\",{fields}}}", pauseMs, answer);
}
#endif
