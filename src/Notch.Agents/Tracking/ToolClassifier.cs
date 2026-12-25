using System.Text.Json;
using System.Text.Json.Nodes;
using Notch.Core.Agents;
using Notch.Agents.Hooks;

namespace Notch.Agents.Tracking;

/// <summary>
/// Turns a tool call into what the notch says ("Editing App.xaml.cs", "Running dotnet test"). For a permission request
/// it also gives the summary and the full detail.
/// </summary>
public static class ToolClassifier
{
    private const int TargetMax = 40;
    private const int DetailMax = 4000;

    /// <summary>
    /// Tools that only read. These are the only ones that get "Allow for session". Never Bash, Edit or Write.
    /// </summary>
    public static IReadOnlySet<string> ReadOnlyTools { get; } =
        new HashSet<string>(["Read", "Grep", "Glob", "LS", "NotebookRead"], StringComparer.Ordinal);

    public static AgentStep Step(string toolName, JsonObject? input, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(toolName);
        var (phase, text) = toolName switch
        {
            "Read" or "NotebookRead" => (AgentPhase.Reading, With("Reading", FileName(input, "file_path") ?? FileName(input, "notebook_path"))),
            "Grep" => (AgentPhase.Reading, With("Searching for", Quote(Str(input, "pattern")))),
            "Glob" => (AgentPhase.Reading, With("Finding", Str(input, "pattern"))),
            "LS" => (AgentPhase.Reading, With("Listing", FileName(input, "path"))),
            "Edit" or "MultiEdit" => (AgentPhase.Editing, With("Editing", FileName(input, "file_path"))),
            "Write" => (AgentPhase.Editing, With("Writing", FileName(input, "file_path"))),
            "NotebookEdit" => (AgentPhase.Editing, With("Editing", FileName(input, "notebook_path"))),
            "apply_patch" => (AgentPhase.Editing, With("Editing", PatchFiles(Str(input, "command")) is [var first, ..] ? BaseName(first) : null)),
            "Bash" or "PowerShell" => (AgentPhase.Running, With("Running", FirstLine(Str(input, "command")) ?? Str(input, "description"))),
            "WebFetch" => (AgentPhase.Browsing, With("Browsing", Host(Str(input, "url")))),
            "WebSearch" => (AgentPhase.Browsing, With("Searching", Quote(Str(input, "query")))),
            "Agent" or "Task" or "spawn_agent" => (AgentPhase.Delegating, With("Delegating to", Str(input, "subagent_type") ?? Str(input, "description"))),
            "TodoWrite" or "TaskCreate" or "TaskUpdate" or "TaskList" or "EnterPlanMode" or "ExitPlanMode" or "update_plan" => (AgentPhase.Planning, "Planning"),
            "AskUserQuestion" => (AgentPhase.NeedsAnswer, "Has a question"),
            _ when McpServer(toolName) is { } server => (AgentPhase.Working, "Using " + server),
            _ => (AgentPhase.Working, "Using " + toolName),
        };
        return new AgentStep(phase, text, at);
    }

    /// <summary>"wants to run" and the full command / path / input, for a permission card.</summary>
    public static (string Summary, string Detail) Permission(string toolName, JsonObject? input)
    {
        ArgumentNullException.ThrowIfNull(toolName);
        var (summary, detail) = toolName switch
        {
            "Bash" or "PowerShell" => ("wants to run", Str(input, "command")),
            "Edit" or "MultiEdit" or "NotebookEdit" => ("wants to edit", Str(input, "file_path") ?? Str(input, "notebook_path")),
            "Write" => ("wants to write", Str(input, "file_path")),
            "apply_patch" => (PatchFiles(Str(input, "command")) is [_] ? "wants to edit" : "wants to edit files", Str(input, "command")),
            "Read" => ("wants to read", Str(input, "file_path")),
            "WebFetch" => ("wants to open", Str(input, "url")),
            "WebSearch" => ("wants to search the web for", Str(input, "query")),
            _ when McpServer(toolName) is { } server => ($"wants to use {server}", null),
            _ => ($"wants to use {toolName}", null),
        };

        detail ??= input is null ? string.Empty : input.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        return (summary, detail.Length > DetailMax ? detail[..DetailMax] + "…" : detail);
    }

    /// <summary>
    /// The files a Codex <c>apply_patch</c> body touches, in order. They come from its <c>*** Add File:</c>,
    /// <c>*** Update File:</c> and <c>*** Delete File:</c> lines.
    /// </summary>
    internal static IReadOnlyList<string> PatchFiles(string? patch)
    {
        if (string.IsNullOrEmpty(patch))
        {
            return [];
        }

        var files = new List<string>();
        foreach (var raw in patch.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            foreach (var marker in (ReadOnlySpan<string>)["*** Add File: ", "*** Update File: ", "*** Delete File: "])
            {
                if (line.StartsWith(marker, StringComparison.Ordinal) && line[marker.Length..].Trim() is { Length: > 0 } path)
                {
                    files.Add(path);
                }
            }
        }

        return files;
    }

    /// <summary><c>mcp__notion__search</c> → <c>notion</c>.</summary>
    internal static string? McpServer(string toolName)
    {
        if (!toolName.StartsWith("mcp__", StringComparison.Ordinal))
        {
            return null;
        }

        var rest = toolName["mcp__".Length..];
        var end = rest.IndexOf("__", StringComparison.Ordinal);
        return end > 0 ? rest[..end] : rest;
    }

    private static string With(string verb, string? target) => string.IsNullOrWhiteSpace(target) ? verb : $"{verb} {Trim(target)}";

    private static string Trim(string text) => text.Length > TargetMax ? text[..(TargetMax - 1)] + "…" : text;

    private static string? Quote(string? text) => string.IsNullOrWhiteSpace(text) ? null : $"“{text}”";

    private static string? FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var line = text.Trim();
        var newline = line.IndexOfAny(['\r', '\n']);
        return newline > 0 ? line[..newline] + " …" : line;
    }

    private static string? FileName(JsonObject? input, string key) => BaseName(Str(input, key));

    private static string? BaseName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var trimmed = path.TrimEnd('/', '\\');
        var slash = trimmed.LastIndexOfAny(['/', '\\']);
        return slash >= 0 && slash < trimmed.Length - 1 ? trimmed[(slash + 1)..] : trimmed;
    }

    private static string? Host(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : url;

    private static string? Str(JsonObject? input, string key) => HookEventParser.Str(input, key);
}
