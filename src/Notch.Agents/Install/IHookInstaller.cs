using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Notch.Agents.Hooks;

namespace Notch.Agents.Install;

/// <summary>What an <see cref="IHookInstaller"/> ended up doing.</summary>
public enum HookInstallResult
{
    Installed,
    AlreadyInstalled,
    Removed,
    NotInstalled,
}

/// <summary>
/// Writes and removes Notch's hooks in one agent's config. Every version of this backs the file up before changing it
/// and only removes Notch's own entries. Every agent runs the hook shim, and the shim reads the port and token itself,
/// so neither one ends up in an agent's config.
/// </summary>
public interface IHookInstaller
{
    /// <summary>The file we edit, shown on the settings card.</summary>
    string ConfigPath { get; }

    /// <summary>The agent's config folder is there, so this user has run it before.</summary>
    bool IsAgentPresent { get; }

    /// <summary>
    /// What to type in the agent before it runs new hooks ("/hooks" for Codex), or null if hooks just work once they're
    /// written.
    /// </summary>
    string? TrustCommand { get; }

    /// <summary>Are there any Notch hooks in there, current or not?</summary>
    bool HasAnyOfOurs();

    /// <summary>The user turned off all hooks in this agent's config, so ours can't run.</summary>
    bool AreHooksDisabled();

    HookInstallResult Install();

    HookInstallResult Uninstall();

    /// <summary>The exact JSON that Install adds, for the preview people see before Connect.</summary>
    string Preview();
}

/// <summary>
/// How long we hold each kind of request. The hook timeouts are 10 s longer, so Notch always answers first.
/// </summary>
public static class HookWaits
{
    public static TimeSpan Permission { get; } = TimeSpan.FromSeconds(50);

    public static TimeSpan Question { get; } = TimeSpan.FromSeconds(110);

    /// <summary>The hook timeout (in seconds) for an event we might hold for <paramref name="wait"/>.</summary>
    public static int TimeoutAbove(TimeSpan wait) => (int)wait.TotalSeconds + 10;
}

/// <summary>
/// Reads, backs up and atomically writes a JSON config file (UTF-8, no BOM, fine with comments when reading).
/// </summary>
internal static class JsonConfigFile
{
    // Relaxed escaping, so the user's own text (accents, <, &, quotes) stays readable and doesn't turn into \u escapes.
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The file's root object, an empty object if the file is empty, or null if there's no file.</summary>
    public static JsonObject? Read(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var text = File.ReadAllText(path);
        return string.IsNullOrWhiteSpace(text)
            ? new JsonObject()
            : JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                ?? throw new InvalidDataException($"{path} is not a JSON object.");
    }

    public static void Write(string path, JsonObject root)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".notch-tmp";
        File.WriteAllText(temp, ToText(root), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(temp, path, overwrite: true);
    }

    public static string ToText(JsonObject root) => root.ToJsonString(Indented) + "\n";

    /// <summary>Copies the file to <c>{path}.notch-backup-{UTC stamp}</c>, if it exists.</summary>
    public static void Backup(string path, TimeProvider time)
    {
        if (File.Exists(path))
        {
            var stamp = time.GetUtcNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            File.Copy(path, path + ".notch-backup-" + stamp, overwrite: true);
        }
    }
}

/// <summary>
/// The <c>hooks</c> object that Claude Code and Codex both use: event → groups → hooks. Adds and removes Notch's
/// entries and leaves every other key, event, group and hook exactly how it was.
/// </summary>
internal static class HookGroups
{
    /// <summary>Notch's entries, each with the event it's under.</summary>
    public static IEnumerable<(string Event, JsonObject Hook)> Ours(JsonObject? root, Func<JsonObject, bool> isOurs) =>
        root?["hooks"] is JsonObject hooks
            ? hooks.SelectMany(kv => (kv.Value as JsonArray)?.OfType<JsonObject>()
                .SelectMany(g => (g["hooks"] as JsonArray)?.OfType<JsonObject>() ?? [])
                .Where(isOurs)
                .Select(h => (kv.Key, h)) ?? [])
            : [];

    /// <summary>Adds each group of <paramref name="ours"/> after the user's own groups for that event.</summary>
    public static void Add(JsonObject root, JsonObject ours)
    {
        if (root["hooks"] is not JsonObject hooks)
        {
            hooks = new JsonObject();
            root["hooks"] = hooks;
        }

        foreach (var (name, groups) in ours)
        {
            if (hooks[name] is not JsonArray existing)
            {
                existing = new JsonArray();
                hooks[name] = existing;
            }

            foreach (var group in (JsonArray)groups!)
            {
                existing.Add(group!.DeepClone());
            }
        }
    }

    /// <summary>Takes out only Notch's entries, plus any group, event or <c>hooks</c> key that leaves empty.</summary>
    public static void Remove(JsonObject root, Func<JsonObject, bool> isOurs)
    {
        if (root["hooks"] is not JsonObject hooks)
        {
            return;
        }

        foreach (var (name, value) in hooks.ToList())
        {
            if (value is not JsonArray groups)
            {
                continue;
            }

            foreach (var group in groups.OfType<JsonObject>().ToList())
            {
                if (group["hooks"] is not JsonArray list || list.OfType<JsonObject>().Where(isOurs).ToList() is not { Count: > 0 } ours)
                {
                    continue;
                }

                foreach (var hook in ours)
                {
                    list.Remove(hook);
                }

                if (list.Count == 0)
                {
                    groups.Remove(group);
                }
            }

            if (groups.Count == 0)
            {
                hooks.Remove(name);
            }
        }

        if (hooks.Count == 0)
        {
            root.Remove("hooks");
        }
    }
}

/// <summary>The command line a command hook runs: the hook shim, the vendor and the event.</summary>
public static class ShimCommand
{
    /// <summary>
    /// The shim's file name, right beside Notch.exe. It's also how an installer spots its own entries.
    /// </summary>
    public const string FileName = "notch-hook.exe";

    public static string For(string shimPath, string vendorSlug, string eventName) =>
        $"\"{shimPath}\" {vendorSlug} {eventName}";

    /// <summary>
    /// Did Notch write this command for <paramref name="vendorSlug"/>? Doesn't matter where the shim lived back then.
    /// </summary>
    public static bool IsOurs(string? command, string vendorSlug) =>
        command is not null
        && command.Contains(FileName, StringComparison.OrdinalIgnoreCase)
        && command.Contains($" {vendorSlug} ", StringComparison.Ordinal);

    /// <summary>
    /// Same thing for a hook in exec form: the program is in <c>command</c>, the vendor and event are in <c>args</c>.
    /// </summary>
    internal static bool IsOursExec(JsonObject hook, string vendorSlug) =>
        HookEventParser.Str(hook, "command") is { } command
        && string.Equals(Path.GetFileName(command), FileName, StringComparison.OrdinalIgnoreCase)
        && Args(hook) is [var vendor, _]
        && vendor == vendorSlug;

    internal static IReadOnlyList<string> Args(JsonObject hook) =>
        (hook["args"] as JsonArray)?.Select(a => a is JsonValue v && v.TryGetValue<string>(out var s) ? s : string.Empty).ToList() ?? [];
}
