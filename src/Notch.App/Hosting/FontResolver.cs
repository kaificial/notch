using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using Serilog;

namespace Notch.App.Hosting;

/// <summary>
/// Picks the mono font: Cascadia Mono if it's installed (it comes with Windows 11 and Windows Terminal), otherwise
/// Consolas. We don't bundle one. It checks the registered font names (machine and per-user), which is just a registry
/// read, so you won't notice it at startup. Then it writes <c>MonoFontFamily</c> / <c>CodeFontFamily</c> before any
/// window loads.
/// </summary>
internal static class FontResolver
{
    public const string Preferred = "Cascadia Mono";
    public const string Fallback = "Consolas";

    private const string FontsKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts";

    public static string Resolve()
    {
        var family = IsInstalled(Preferred) ? Preferred : Fallback;
        var resources = Application.Current.Resources;
        resources["MonoFontFamily"] = new FontFamily(family);
        resources["CodeFontFamily"] = new FontFamily(family);
        Log.Information("Mono font: {Family}", family);
        return family;
    }

    private static bool IsInstalled(string family)
    {
        try
        {
            return HasFont(Registry.LocalMachine, family) || HasFont(Registry.CurrentUser, family);
        }
#pragma warning disable CA1031 // Can't read the registry? Use Consolas, that's no reason to fail startup.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Log.Warning(ex, "Could not read the installed fonts; using {Fallback}", Fallback);
            return false;
        }
    }

    // The names look like "Cascadia Mono Regular (TrueType)", or "Cascadia Mono (TrueType)" for the variable font.
    private static bool HasFont(RegistryKey hive, string family)
    {
        using var key = hive.OpenSubKey(FontsKey);
        return key?.GetValueNames().Any(n => n.StartsWith(family + " ", StringComparison.OrdinalIgnoreCase)
            && !n.StartsWith(family + " PL", StringComparison.OrdinalIgnoreCase)) == true;
    }
}
