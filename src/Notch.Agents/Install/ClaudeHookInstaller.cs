using System.Text.Json.Nodes;
using Notch.Agents.Hooks;

namespace Notch.Agents.Install;

/// <summary>
/// Adds and removes Notch's hooks in Claude Code's user <c>settings.json</c>. It backs the file up first and only ever
/// removes Notch's own entries. Each hook runs the hook shim directly (<c>command</c> + <c>args</c>, no shell). The
/// shim finds the port and token by itself, so terminals that were already open before Connect work too. Hooks that run
/// on every tool and that Notch never answers are <c>async</c>, so the agent waits for the shim once per tool instead
/// of twice. We never touch project-level settings.
/// </summary>
public sealed class ClaudeHookInstaller(string claudeDir, string shimPath, TimeProvider time) : IHookInstaller
{
    public const string Slug = "claude";

    public const string TokenVariable = "NOTCH_HOOK_TOKEN";

    /// <summary><c>CLAUDE_CONFIG_DIR</c>, or <c>%USERPROFILE%\.claude</c> if that's not set.</summary>
    public static string DefaultClaudeDir =>
        Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir
            ? dir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");

    public string ConfigPath => Path.Combine(claudeDir, "settings.json");

    public bool IsAgentPresent => Directory.Exists(claudeDir);

    public string? TrustCommand => null;

    /// <summary>The <c>hooks</c> object we add, for the preview people see before Connect.</summary>
    public JsonObject HooksFor()
    {
        var hooks = new JsonObject();
        foreach (var name in HookEvents.All)
        {
            var group = new JsonObject();
            if (HasMatcher(name))
            {
                group["matcher"] = "*";
            }

            var hook = new JsonObject
            {
                ["type"] = "command",
                ["command"] = shimPath,
                ["args"] = new JsonArray(Slug, name),
                ["timeout"] = TimeoutFor(name),
            };
            if (HookEvents.IsAfterTool(name))
            {
                hook["async"] = true;
            }

            group["hooks"] = new JsonArray(hook);
            hooks[name] = new JsonArray(group);
        }

        return hooks;
    }

    public string Preview() => JsonConfigFile.ToText(new JsonObject { ["hooks"] = HooksFor() });

    public bool IsInstalled()
    {
        var ours = HookGroups.Ours(JsonConfigFile.Read(ConfigPath), IsOurs).ToList();
        return ours.Count == HookEvents.All.Count
            && HookEvents.All.All(name => ours.Any(o => o.Event == name && IsCurrent(o.Hook, name)));
    }

    public bool HasAnyOfOurs() => HookGroups.Ours(JsonConfigFile.Read(ConfigPath), IsOurs).Any();

    public bool AreHooksDisabled() =>
        JsonConfigFile.Read(ConfigPath)?["disableAllHooks"] is JsonValue v && v.TryGetValue<bool>(out var off) && off;

    /// <summary>Backs up settings.json, clears out any old Notch hooks and adds the current ones.</summary>
    public HookInstallResult Install()
    {
        if (IsInstalled())
        {
            return HookInstallResult.AlreadyInstalled;
        }

        var settings = JsonConfigFile.Read(ConfigPath) ?? new JsonObject();
        JsonConfigFile.Backup(ConfigPath, time);
        HookGroups.Remove(settings, IsOurs);
        HookGroups.Add(settings, HooksFor());
        JsonConfigFile.Write(ConfigPath, settings);
        return HookInstallResult.Installed;
    }

    /// <summary>Takes out only Notch's hooks (and any group or event that leaves empty). Backs up first.</summary>
    public HookInstallResult Uninstall()
    {
        var settings = JsonConfigFile.Read(ConfigPath);
        if (settings is null || !HookGroups.Ours(settings, IsOurs).Any())
        {
            return HookInstallResult.NotInstalled;
        }

        JsonConfigFile.Backup(ConfigPath, time);
        HookGroups.Remove(settings, IsOurs);
        JsonConfigFile.Write(ConfigPath, settings);
        return HookInstallResult.Removed;
    }

    private bool IsCurrent(JsonObject hook, string name) =>
        ShimCommand.IsOursExec(hook, Slug)
        && string.Equals(HookEventParser.Str(hook, "command"), shimPath, StringComparison.OrdinalIgnoreCase)
        && ShimCommand.Args(hook)[1] == name
        && (hook["async"] is JsonValue v && v.TryGetValue<bool>(out var isAsync) && isAsync) == HookEvents.IsAfterTool(name);

    private static bool IsOurs(JsonObject hook) => ShimCommand.IsOursExec(hook, Slug);

    private static bool HasMatcher(string name) =>
        name is HookEvents.PreToolUse or HookEvents.PostToolUse or HookEvents.PostToolUseFailure or HookEvents.PermissionRequest;

    private static int TimeoutFor(string name) => name switch
    {
        HookEvents.PermissionRequest => HookWaits.TimeoutAbove(HookWaits.Permission),
        HookEvents.PreToolUse => HookWaits.TimeoutAbove(HookWaits.Question),
        HookEvents.UserPromptSubmit => 10,
        HookEvents.SessionEnd => 2,
        _ => 5,
    };
}
