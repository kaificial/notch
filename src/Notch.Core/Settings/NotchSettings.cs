using Notch.Core.Collections;

namespace Notch.Core.Settings;

/// <summary>Where the pill lives (<c>placement.mode</c>).</summary>
public enum PlacementMode
{
    /// <summary>
    /// Top-center of the monitor: stuck to the top edge, or 8 px below the work area's top if something is docked
    /// there.
    /// </summary>
    Docked,

    /// <summary>Dragged around by the user. Snaps to edges and center, and we save the position per monitor.</summary>
    Floating,
}

/// <summary>How the pill looks (<c>theme.style</c>).</summary>
public enum PillStyle
{
    /// <summary>A solid near-black pill in every system theme.</summary>
    Hardware,

    /// <summary>A see-through pill. It stays dark in the light system theme too, for now.</summary>
    Acrylic,
}

/// <summary>
/// A floating pill's saved spot on one monitor, in DIPs relative to the top-left of its work area (DIPs and not pixels,
/// so the pill looks like it's in the same place if the scale changes). <c>X</c> is the pill's horizontal center.
/// <c>Y</c> is its top edge in the upper half of the work area and its bottom edge in the lower half (see
/// <c>FloatingLayout</c>).
/// </summary>
public sealed record FloatingPosition(double X, double Y);

/// <param name="Monitor">
/// The one monitor the notch stays on: <see cref="PrimaryMonitor"/>, or a monitor id. If that monitor is unplugged, the
/// notch waits on the primary one and goes back when it returns.
/// </param>
/// <param name="Floating">Saved floating positions, by monitor id.</param>
public sealed record PlacementSettings(
    PlacementMode Mode,
    string Monitor,
    EquatableDictionary<string, FloatingPosition> Floating)
{
    /// <summary>Whichever monitor Windows calls the main display.</summary>
    public const string PrimaryMonitor = "primary";

    public static PlacementSettings Default { get; } = new(PlacementMode.Docked, PrimaryMonitor, EquatableDictionary<string, FloatingPosition>.Empty);
}

/// <param name="Accent"><c>"system"</c> or a <c>#RRGGBB</c> color. Blue by default.</param>
/// <param name="ShowMascot">
/// "Keep Claude on the notch": the mascot is there whenever the notch is, and an empty notch stays up small and doesn't
/// hide.
/// </param>
public sealed record ThemeSettings(PillStyle Style, string Accent, bool ShowMascot = true)
{
    public const string SystemAccent = "system";

    /// <summary>Blue.</summary>
    public const string DefaultAccent = "#6E9BFF";

    public static ThemeSettings Default { get; } = new(PillStyle.Hardware, DefaultAccent);

    public bool UsesSystemAccent => string.Equals(Accent, SystemAccent, StringComparison.OrdinalIgnoreCase);
}

/// <summary>The switches for one agent.</summary>
/// <param name="Enabled">Show this agent's sessions on the notch.</param>
/// <param name="Connected">Our hooks are in this agent's config (Connect sets this, Disconnect clears it).</param>
/// <param name="Confirmed">
/// We've had a real event from this agent since we last wrote its hooks, so the connection works.
/// </param>
/// <param name="OfferDismissed">The user said no to the "found · Connect" offer, so never ask again.</param>
public sealed record AgentVendorSettings(bool Enabled = true, bool Connected = false, bool Confirmed = false, bool OfferDismissed = false);

/// <summary>Coding agent sessions on the notch. The hook token is in Credential Locker, never here.</summary>
/// <param name="Port">The local hook port we used last (we try it first at startup). 0 = none yet.</param>
/// <param name="ApproveFromNotch">
/// Hold permission requests for Allow / Deny on the notch (otherwise the terminal asks).
/// </param>
/// <param name="AnswerFromNotch">Hold questions so you can answer them on the notch.</param>
public sealed record AgentsSettings(
    int Port = 0,
    bool ApproveFromNotch = true,
    bool AnswerFromNotch = true)
{
    public const int MinPort = 1024;
    public const int MaxPort = 65535;

    public AgentVendorSettings Claude { get; init; } = new();

    public AgentVendorSettings Codex { get; init; } = new();

    public AgentVendorSettings Grok { get; init; } = new();

    public static AgentsSettings Default { get; } = new();

    public AgentVendorSettings For(Agents.AgentVendor vendor) => vendor switch
    {
        Agents.AgentVendor.Codex => Codex,
        Agents.AgentVendor.Grok => Grok,
        _ => Claude,
    };

    public AgentsSettings With(Agents.AgentVendor vendor, AgentVendorSettings value) => vendor switch
    {
        Agents.AgentVendor.Codex => this with { Codex = value },
        Agents.AgentVendor.Grok => this with { Grok = value },
        _ => this with { Claude = value },
    };
}

/// <summary>
/// Everything in <c>%LOCALAPPDATA%\Notch\settings.json</c>. It never changes in place, so use
/// <see cref="SettingsService.Update"/>. Records compare by value, so "did anything change?" is just an equality check.
/// </summary>
/// <param name="Hotkey">The open hotkey as <see cref="HotkeyGesture"/> text, e.g. <c>Win+Alt+N</c>.</param>
/// <param name="HideHotkey">
/// Hides the notch for a few seconds so you can get at what's under it. Same text form.
/// </param>
/// <param name="ExcludedApps">
/// Exe file names (e.g. <c>vlc.exe</c>). The notch hides while one of them is in front.
/// </param>
/// <param name="FirstRunCompleted">False until the welcome flow has been finished or skipped.</param>
public sealed record NotchSettings(
    PlacementSettings Placement,
    ThemeSettings Theme,
    string Hotkey,
    string HideHotkey,
    bool HideInFullscreen,
    EquatableList<string> ExcludedApps,
    AgentsSettings Agents,
    bool StartWithWindows,
    bool FirstRunCompleted)
{
    public const string DefaultHotkey = "Win+Alt+N";
    public const string DefaultHideHotkey = "Win+Alt+H";

    public static NotchSettings Default { get; } = new(
        PlacementSettings.Default,
        ThemeSettings.Default,
        DefaultHotkey,
        DefaultHideHotkey,
        HideInFullscreen: true,
        new EquatableList<string>([]),
        AgentsSettings.Default,
        StartWithWindows: true,
        FirstRunCompleted: false);
}
