using System.Text.Json.Nodes;
using Notch.Agents.Hooks;

namespace Notch.Agents.Install;

/// <summary>
/// Writes Notch's hooks to a file of its own, <c>~/.grok/hooks/notch.json</c> (docs.grok.com/build/features/hooks).
/// Grok reads every <c>*.json</c> in that folder, so we never edit anything of the user's, and Disconnect just deletes
/// our file. These are command hooks through the shim, because the shim carries Notch's token and Grok doesn't document
/// a way for HTTP hooks to send one. Grok has no permission event, so these hooks are only for watching and stopping.
/// </summary>
public sealed class GrokHookInstaller(string grokDir, string shimPath, TimeProvider time) : IHookInstaller
{
    public const string Slug = "grok";

    public static IReadOnlyList<string> Events { get; } =
    [
        HookEvents.SessionStart, HookEvents.UserPromptSubmit, HookEvents.PreToolUse, HookEvents.PostToolUse,
        HookEvents.PostToolUseFailure, HookEvents.Notification, HookEvents.SubagentStart, HookEvents.SubagentStop,
        HookEvents.Stop, HookEvents.StopFailure, HookEvents.PreCompact, HookEvents.PostCompact, HookEvents.SessionEnd,
    ];

    /// <summary><c>%USERPROFILE%\.grok</c>.</summary>
    public static string DefaultGrokDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".grok");

    public string ConfigPath => Path.Combine(grokDir, "hooks", "notch.json");

    public bool IsAgentPresent => Directory.Exists(grokDir);

    public string? TrustCommand => null;

    public bool AreHooksDisabled() => false; // no such setting in the docs

    public JsonObject FileFor() => new()
    {
        ["hooks"] = new JsonObject(Events.Select(name => KeyValuePair.Create<string, JsonNode?>(
            name,
            new JsonArray(new JsonObject
            {
                ["hooks"] = new JsonArray(new JsonObject
                {
                    ["type"] = "command",
                    ["command"] = ShimCommand.For(shimPath, Slug, name),
                    ["timeout"] = name == HookEvents.SessionEnd ? 1 : 5,
                }),
            })))),
    };

    public string Preview() => JsonConfigFile.ToText(FileFor());

    public bool IsInstalled() =>
        File.Exists(ConfigPath) && File.ReadAllText(ConfigPath) == JsonConfigFile.ToText(FileFor());

    public bool HasAnyOfOurs() => File.Exists(ConfigPath);

    public HookInstallResult Install()
    {
        if (IsInstalled())
        {
            return HookInstallResult.AlreadyInstalled;
        }

        JsonConfigFile.Backup(ConfigPath, time);
        JsonConfigFile.Write(ConfigPath, FileFor());
        return HookInstallResult.Installed;
    }

    public HookInstallResult Uninstall()
    {
        if (!File.Exists(ConfigPath))
        {
            return HookInstallResult.NotInstalled;
        }

        File.Delete(ConfigPath);
        return HookInstallResult.Removed;
    }
}
