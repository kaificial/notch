using System.Text.Json.Nodes;
using Notch.Agents.Hooks;

namespace Notch.Agents.Install;

/// <summary>
/// Adds and removes Notch's command hooks in Codex's user <c>hooks.json</c> (<c>$CODEX_HOME</c>, or
/// <c>%USERPROFILE%\.codex</c>; developers.openai.com/codex/hooks). Codex only runs command hooks, so each one runs the
/// hook shim, which passes the event on to Notch. Our entries are the commands that run the shim with <c>codex</c>, and
/// we leave everything else in the file alone. Codex skips a new or changed hook until the user trusts it once in
/// <c>/hooks</c>.
/// </summary>
public sealed class CodexHookInstaller(string codexHome, string shimPath, TimeProvider time) : IHookInstaller
{
    public const string Slug = "codex";

    /// <summary>The events we hook, in the order we write them.</summary>
    public static IReadOnlyList<string> Events { get; } =
    [
        HookEvents.SessionStart, HookEvents.UserPromptSubmit, HookEvents.PreToolUse, HookEvents.PermissionRequest,
        HookEvents.PostToolUse, HookEvents.SubagentStart, HookEvents.SubagentStop, HookEvents.Stop, HookEvents.PreCompact,
        HookEvents.PostCompact, HookEvents.Interrupt, HookEvents.SessionEnd,
    ];

    /// <summary><c>CODEX_HOME</c>, or <c>%USERPROFILE%\.codex</c> if that's not set.</summary>
    public static string DefaultCodexHome =>
        Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } dir
            ? dir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");

    public string ConfigPath => Path.Combine(codexHome, "hooks.json");

    public bool IsAgentPresent => Directory.Exists(codexHome);

    public string? TrustCommand => "/hooks";

    public JsonObject HooksFor()
    {
        var hooks = new JsonObject();
        foreach (var name in Events)
        {
            var hook = new JsonObject
            {
                ["type"] = "command",
                ["command"] = ShimCommand.For(shimPath, Slug, name),
                ["timeout"] = TimeoutFor(name),
            };
            hooks[name] = new JsonArray(new JsonObject { ["hooks"] = new JsonArray(hook) });
        }

        return hooks;
    }

    public string Preview() => JsonConfigFile.ToText(new JsonObject { ["hooks"] = HooksFor() });

    public bool IsInstalled()
    {
        var ours = HookGroups.Ours(JsonConfigFile.Read(ConfigPath), IsOurs).Select(o => (o.Event, Command: Command(o.Hook))).ToList();
        return ours.Count == Events.Count && Events.All(name => ours.Contains((name, ShimCommand.For(shimPath, Slug, name))));
    }

    public bool HasAnyOfOurs() => HookGroups.Ours(JsonConfigFile.Read(ConfigPath), IsOurs).Any();

    /// <summary>
    /// Always false. Codex turns hooks off in <c>config.toml</c> (<c>[features] hooks = false</c>), and Notch doesn't
    /// read that. The card just stays on its "one step left" text.
    /// </summary>
    public bool AreHooksDisabled() => false;

    public HookInstallResult Install()
    {
        if (IsInstalled())
        {
            return HookInstallResult.AlreadyInstalled;
        }

        var root = JsonConfigFile.Read(ConfigPath) ?? new JsonObject();
        JsonConfigFile.Backup(ConfigPath, time);
        HookGroups.Remove(root, IsOurs);
        HookGroups.Add(root, HooksFor());
        JsonConfigFile.Write(ConfigPath, root);
        return HookInstallResult.Installed;
    }

    /// <summary>Takes out only Notch's hooks, and deletes the file if there was never anything else in it.</summary>
    public HookInstallResult Uninstall()
    {
        var root = JsonConfigFile.Read(ConfigPath);
        if (root is null || !HookGroups.Ours(root, IsOurs).Any())
        {
            return HookInstallResult.NotInstalled;
        }

        JsonConfigFile.Backup(ConfigPath, time);
        HookGroups.Remove(root, IsOurs);
        if (root.Count == 0)
        {
            File.Delete(ConfigPath);
        }
        else
        {
            JsonConfigFile.Write(ConfigPath, root);
        }

        return HookInstallResult.Removed;
    }

    internal static int TimeoutFor(string name) => name switch
    {
        HookEvents.PermissionRequest => HookWaits.TimeoutAbove(HookWaits.Permission),
        HookEvents.UserPromptSubmit or HookEvents.PreToolUse => 10,
        HookEvents.SessionEnd => 2, // Codex allows 1–3 s here
        HookEvents.Interrupt => 1,
        _ => 5,
    };

    private static bool IsOurs(JsonObject hook) => ShimCommand.IsOurs(Command(hook), Slug);

    private static string? Command(JsonObject hook) => HookEventParser.Str(hook, "command");
}
