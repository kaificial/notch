using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Notch.Core.Collections;

namespace Notch.Core.Settings;

/// <summary>
/// Turns settings.json into <see cref="NotchSettings"/> and back. Reading is forgiving: if a value is missing, the
/// wrong type or out of range, that key gets its default and the rest of the file still counts. We wrote it by hand (no
/// reflection or source-gen) so each key gets checked right where it's read.
/// </summary>
public static class SettingsSerializer
{
    /// <summary>The version of the file format. A higher one in the file means it's from a newer Notch.</summary>
    public const int CurrentVersion = 10;

    // Relaxed escaping, so people can still edit the file by hand ("Win+Alt+N", not "Win\u002BAlt\u002BN"). It never
    // ends up in HTML.
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The document's <c>version</c>, or 0 if it's missing or isn't a whole number from 0 up.</summary>
    public static int ReadVersion(JsonObject root)
    {
        ArgumentNullException.ThrowIfNull(root);
        return root["version"] is JsonValue v && v.TryGetValue<int>(out var version) && version >= 0 ? version : 0;
    }

    public static NotchSettings Read(JsonObject root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var d = NotchSettings.Default;

        var placement = Obj(root, "placement");
        var theme = Obj(root, "theme");

        return new NotchSettings(
            ReadPlacement(placement),
            new ThemeSettings(
                Enum(theme, "style", d.Theme.Style),
                ReadAccent(theme) ?? d.Theme.Accent,
                Bool(theme, "showMascot") ?? d.Theme.ShowMascot),
            ReadHotkey(root, "hotkey") ?? d.Hotkey,
            ReadHotkey(root, "hideHotkey") ?? d.HideHotkey,
            Bool(root, "hideInFullscreen") ?? d.HideInFullscreen,
            ReadExeList(root, "excludedApps") ?? d.ExcludedApps,
            ReadAgents(Obj(root, "agents")),
            Bool(root, "startWithWindows") ?? d.StartWithWindows,
            Bool(root, "firstRunCompleted") ?? d.FirstRunCompleted);
    }

    public static string Write(NotchSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var a = settings.Agents;

        var floating = new JsonObject();
        foreach (var (monitorId, pos) in settings.Placement.Floating.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            floating[monitorId] = new JsonObject { ["x"] = Math.Round(pos.X, 1), ["y"] = Math.Round(pos.Y, 1) };
        }

        var root = new JsonObject
        {
            ["version"] = CurrentVersion,
            ["placement"] = new JsonObject
            {
                ["mode"] = Camel(settings.Placement.Mode),
                ["monitor"] = settings.Placement.Monitor,
                ["floating"] = floating,
            },
            ["theme"] = new JsonObject
            {
                ["style"] = Camel(settings.Theme.Style),
                ["accent"] = settings.Theme.Accent,
                ["showMascot"] = settings.Theme.ShowMascot,
            },
            ["hotkey"] = settings.Hotkey,
            ["hideHotkey"] = settings.HideHotkey,
            ["hideInFullscreen"] = settings.HideInFullscreen,
            ["excludedApps"] = new JsonArray([.. settings.ExcludedApps.Select(app => (JsonNode)app)]),
            ["agents"] = new JsonObject
            {
                ["port"] = a.Port,
                ["approveFromNotch"] = a.ApproveFromNotch,
                ["answerFromNotch"] = a.AnswerFromNotch,
                ["claude"] = Vendor(a.Claude),
                ["codex"] = Vendor(a.Codex),
                ["grok"] = Vendor(a.Grok),
            },
            ["startWithWindows"] = settings.StartWithWindows,
            ["firstRunCompleted"] = settings.FirstRunCompleted,
        };

        return root.ToJsonString(WriteOptions);

        static JsonObject Vendor(AgentVendorSettings v) => new()
        {
            ["enabled"] = v.Enabled,
            ["connected"] = v.Connected,
            ["confirmed"] = v.Confirmed,
            ["offerDismissed"] = v.OfferDismissed,
        };
    }

    // ---- Sections ----

    private static PlacementSettings ReadPlacement(JsonObject? placement)
    {
        var d = PlacementSettings.Default;
        var floating = new List<KeyValuePair<string, FloatingPosition>>();
        if (Obj(placement, "floating") is { } map)
        {
            foreach (var (monitorId, node) in map)
            {
                if (node is JsonObject pos && Number(pos, "x") is { } x && Number(pos, "y") is { } y && !string.IsNullOrWhiteSpace(monitorId))
                {
                    floating.Add(new(monitorId, new FloatingPosition(x, y)));
                }
            }
        }

        return new PlacementSettings(
            Enum(placement, "mode", d.Mode),
            Str(placement, "monitor") is { } monitor && !string.IsNullOrWhiteSpace(monitor) ? monitor : d.Monitor,
            floating.Count == 0 ? d.Floating : new EquatableDictionary<string, FloatingPosition>(floating, StringComparer.Ordinal));
    }

    private static AgentsSettings ReadAgents(JsonObject? agents)
    {
        var d = AgentsSettings.Default;
        var port = Int(agents, "port");
        return new AgentsSettings(
            port is 0 or (>= AgentsSettings.MinPort and <= AgentsSettings.MaxPort) ? port.Value : d.Port,
            Bool(agents, "approveFromNotch") ?? d.ApproveFromNotch,
            Bool(agents, "answerFromNotch") ?? d.AnswerFromNotch)
        {
            Claude = ReadVendor(Obj(agents, "claude"), d.Claude),
            Codex = ReadVendor(Obj(agents, "codex"), d.Codex),
            Grok = ReadVendor(Obj(agents, "grok"), d.Grok),
        };
    }

    private static AgentVendorSettings ReadVendor(JsonObject? vendor, AgentVendorSettings d) =>
        new(Bool(vendor, "enabled") ?? d.Enabled, Bool(vendor, "connected") ?? d.Connected, Bool(vendor, "confirmed") ?? d.Confirmed, Bool(vendor, "offerDismissed") ?? d.OfferDismissed);

    private static string? ReadHotkey(JsonObject root, string key) =>
        Str(root, key) is { } text && HotkeyGesture.TryParse(text, out var gesture) ? gesture.ToString() : null;

    private static string? ReadAccent(JsonObject? theme)
    {
        var accent = Str(theme, "accent");
        if (accent is null)
        {
            return null;
        }

        if (string.Equals(accent, ThemeSettings.SystemAccent, StringComparison.OrdinalIgnoreCase))
        {
            return ThemeSettings.SystemAccent;
        }

        return TryParseColor(accent, out _) ? accent.ToUpperInvariant() : null;
    }

    private static EquatableList<string>? ReadExeList(JsonObject? parent, string name)
    {
        if (parent?[name] is not JsonArray array)
        {
            return null;
        }

        var apps = new List<string>();
        foreach (var node in array)
        {
            if (node is JsonValue v && v.TryGetValue<string>(out var app) && NormalizeExeName(app) is { } exe
                && !apps.Contains(exe, StringComparer.OrdinalIgnoreCase))
            {
                apps.Add(exe);
            }
        }

        return new EquatableList<string>(apps);
    }

    /// <summary>
    /// Just the file name of an exe (a full path gets cut down to its name), or null if it isn't one.
    /// </summary>
    public static string? NormalizeExeName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var name = value.Trim();
        var slash = name.LastIndexOfAny(['\\', '/']);
        if (slash >= 0)
        {
            name = name[(slash + 1)..];
        }

        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && name.Length > 4 ? name : null;
    }

    /// <summary>Reads <c>#RRGGBB</c>.</summary>
    public static bool TryParseColor(string? text, out (byte R, byte G, byte B) color)
    {
        color = default;
        if (text is not { Length: 7 } || text[0] != '#'
            || !int.TryParse(text.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
        {
            return false;
        }

        color = ((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return true;
    }

    // ---- Primitive readers: null when missing or the wrong type ----

    private static JsonObject? Obj(JsonObject? parent, string name) => parent?[name] as JsonObject;

    private static bool? Bool(JsonObject? parent, string name) =>
        parent?[name] is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? v.GetValue<bool>() : null;

    private static int? Int(JsonObject? parent, string name) =>
        parent?[name] is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    private static double? Number(JsonObject? parent, string name) =>
        parent?[name] is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<double>(out var d) && double.IsFinite(d) ? d : null;

    private static string? Str(JsonObject? parent, string name) =>
        parent?[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static TEnum Enum<TEnum>(JsonObject? parent, string name, TEnum fallback)
        where TEnum : struct, Enum =>
        Str(parent, name) is { } s && System.Enum.TryParse<TEnum>(s, ignoreCase: true, out var value) && System.Enum.IsDefined(value)
            && !int.TryParse(s, out _) // "1" would parse as an enum value, but we only want names here
            ? value
            : fallback;

    private static string Camel<TEnum>(TEnum value)
        where TEnum : struct, Enum
    {
        var s = value.ToString();
        return char.ToLowerInvariant(s[0]) + s[1..];
    }
}
