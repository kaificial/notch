using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Notch.Core.Settings;

/// <summary>
/// Hotkey modifiers. The values match Win32 <c>MOD_ALT/MOD_CONTROL/MOD_SHIFT/MOD_WIN</c>, so the App can pass them
/// straight through.
/// </summary>
[Flags]
[SuppressMessage("Naming", "CA1714", Justification = "Mirrors Win32 HOT_KEY_MODIFIERS.")]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 0x1,
    Ctrl = 0x2,
    Shift = 0x4,
    Win = 0x8,
}

/// <summary>
/// A global hotkey like <c>Win+Alt+I</c>: at least one modifier that isn't Shift, plus one key.
/// <see cref="VirtualKey"/> is the Win32 virtual-key code (they're plain numbers, so we don't need a Windows
/// reference). The text form is what goes in settings.json.
/// </summary>
public sealed record HotkeyGesture(HotkeyModifiers Modifiers, string Key)
{
    private static readonly (HotkeyModifiers Flag, string Name)[] ModifierOrder =
    [
        (HotkeyModifiers.Win, "Win"),
        (HotkeyModifiers.Ctrl, "Ctrl"),
        (HotkeyModifiers.Alt, "Alt"),
        (HotkeyModifiers.Shift, "Shift"),
    ];

    private static readonly Dictionary<string, int> NamedKeys = BuildKeys();

    /// <summary>Every key a hotkey can use, in the order we show them (letters, digits, F-keys, named keys).</summary>
    public static IReadOnlyList<string> SupportedKeys { get; } = [.. NamedKeys.Keys];

    /// <summary>The Win32 virtual-key code for <see cref="Key"/>.</summary>
    public int VirtualKey => NamedKeys[Key];

    public static HotkeyGesture Parse(string text) =>
        TryParse(text, out var gesture) ? gesture : throw new FormatException($"Not a hotkey: '{text}'.");

    /// <summary>
    /// Reads <c>Mod+Mod+Key</c>. Upper or lower case, spaces are fine, and "Control" and "Windows" work too.
    /// </summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out HotkeyGesture? gesture)
    {
        gesture = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length < 2 || parts.Any(string.IsNullOrEmpty))
        {
            return false;
        }

        var modifiers = HotkeyModifiers.None;
        foreach (var part in parts[..^1])
        {
            var flag = part.ToUpperInvariant() switch
            {
                "WIN" or "WINDOWS" => HotkeyModifiers.Win,
                "CTRL" or "CONTROL" => HotkeyModifiers.Ctrl,
                "ALT" => HotkeyModifiers.Alt,
                "SHIFT" => HotkeyModifiers.Shift,
                _ => HotkeyModifiers.None,
            };

            if (flag == HotkeyModifiers.None || modifiers.HasFlag(flag))
            {
                return false; // we don't know this modifier, or it's in there twice
            }

            modifiers |= flag;
        }

        if ((modifiers & ~HotkeyModifiers.Shift) == HotkeyModifiers.None)
        {
            return false; // Shift alone would swallow normal typing (Shift+A is just "A")
        }

        var key = NamedKeys.Keys.FirstOrDefault(k => string.Equals(k, parts[^1], StringComparison.OrdinalIgnoreCase));
        if (key is null)
        {
            return false;
        }

        gesture = new HotkeyGesture(modifiers, key);
        return true;
    }

    /// <summary>The tidy version: modifiers in Win, Ctrl, Alt, Shift order, then the key.</summary>
    public override string ToString() =>
        string.Join('+', ModifierOrder.Where(m => Modifiers.HasFlag(m.Flag)).Select(m => m.Name).Append(Key));

    private static Dictionary<string, int> BuildKeys()
    {
        var keys = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var c = 'A'; c <= 'Z'; c++)
        {
            keys[c.ToString()] = c;
        }

        for (var c = '0'; c <= '9'; c++)
        {
            keys[c.ToString()] = c;
        }

        for (var f = 1; f <= 24; f++)
        {
            keys["F" + f.ToString(CultureInfo.InvariantCulture)] = 0x70 + f - 1; // VK_F1 = 0x70
        }

        keys["Space"] = 0x20;
        keys["Up"] = 0x26;
        keys["Down"] = 0x28;
        keys["Left"] = 0x25;
        keys["Right"] = 0x27;
        keys["Home"] = 0x24;
        keys["End"] = 0x23;
        keys["PageUp"] = 0x21;
        keys["PageDown"] = 0x22;
        keys["Insert"] = 0x2D;
        return keys;
    }
}
