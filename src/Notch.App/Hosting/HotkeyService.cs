using Notch.App.Interop;
using Notch.Core.Settings;
using Microsoft.Extensions.Logging;

namespace Notch.App.Hosting;

/// <summary>Which global hotkey we're talking about.</summary>
public enum NotchHotkey
{
    /// <summary>Opens the notch (<c>hotkey</c>, Win+Alt+N).</summary>
    Open,

    /// <summary>Hides the notch for a few seconds (<c>hideHotkey</c>, Win+Alt+H).</summary>
    Hide,
}

/// <summary>
/// Looks after the notch's RegisterHotKey registrations on the pill window. When one changes we try the new gesture
/// first and only then let go of the old one. So if it's taken, the working one stays put and the settings page can say
/// so.
/// </summary>
public sealed partial class HotkeyService(ILogger<HotkeyService> logger) : IDisposable
{
    /// <summary>The WM_HOTKEY id of the open hotkey.</summary>
    public const int OpenHotkeyId = 0x4945;

    /// <summary>The WM_HOTKEY id of the hide hotkey.</summary>
    public const int HideHotkeyId = 0x4947;

    private const int ProbeHotkeyId = 0x4946;
    private readonly Dictionary<NotchHotkey, Slot> _slots = new()
    {
        [NotchHotkey.Open] = new Slot(OpenHotkeyId),
        [NotchHotkey.Hide] = new Slot(HideHotkeyId),
    };

    private nint _hwnd;

    /// <summary>The gesture that's registered right now, or null if that failed (another app has it).</summary>
    public HotkeyGesture? Registered(NotchHotkey hotkey) => _slots[hotkey].Registered;

    /// <summary>The gesture from settings that we couldn't register, if there is one.</summary>
    public HotkeyGesture? Unavailable(NotchHotkey hotkey) => _slots[hotkey].Unavailable;

    /// <summary>A registration changed. Always on the UI thread.</summary>
    public event EventHandler? StatusChanged;

    /// <summary>Remembers the pill window and registers both hotkeys on it. Call it once, from the window.</summary>
    internal void Attach(nint hwnd, HotkeyGesture open, HotkeyGesture hide)
    {
        _hwnd = hwnd;
        Register(NotchHotkey.Open, open);
        Register(NotchHotkey.Hide, hide);
    }

    /// <summary>
    /// Switches <paramref name="hotkey"/> to <paramref name="gesture"/>. If it's taken you get false and keep the
    /// current one.
    /// </summary>
    public bool TryApply(NotchHotkey hotkey, HotkeyGesture gesture)
    {
        ArgumentNullException.ThrowIfNull(gesture);
        if (_hwnd == 0)
        {
            return false;
        }

        var slot = _slots[hotkey];
        if (gesture.Equals(slot.Registered))
        {
            return true;
        }

        if (_slots.Any(s => s.Key != hotkey && gesture.Equals(s.Value.Registered)))
        {
            return false; // already ours, for the other hotkey
        }

        // Try it with a spare id first, so the hotkey that works stays registered if the new one is taken.
        var probe = GlobalHotkey.TryRegister(_hwnd, ProbeHotkeyId, gesture);
        if (probe is null)
        {
            LogTaken(logger, gesture);
            return false;
        }

        probe.Dispose();
        slot.Release();
        var ok = slot.TryRegister(_hwnd, gesture);
        LogChanged(logger, hotkey, gesture);
        StatusChanged?.Invoke(this, EventArgs.Empty);
        return ok;
    }

    public void Dispose()
    {
        foreach (var slot in _slots.Values)
        {
            slot.Release();
        }
    }

    private void Register(NotchHotkey hotkey, HotkeyGesture gesture)
    {
        if (!_slots[hotkey].TryRegister(_hwnd, gesture))
        {
            LogTaken(logger, gesture);
        }

        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed class Slot(int id)
    {
        private GlobalHotkey? _registration;

        public HotkeyGesture? Registered { get; private set; }

        public HotkeyGesture? Unavailable { get; private set; }

        public bool TryRegister(nint hwnd, HotkeyGesture gesture)
        {
            _registration = GlobalHotkey.TryRegister(hwnd, id, gesture);
            Registered = _registration is null ? null : gesture;
            Unavailable = _registration is null ? gesture : null;
            return _registration is not null;
        }

        public void Release()
        {
            _registration?.Dispose();
            _registration = null;
            Registered = null;
            Unavailable = null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Hotkey {Gesture} is taken by another app")]
    private static partial void LogTaken(ILogger logger, HotkeyGesture gesture);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Hotkey} hotkey is now {Gesture}")]
    private static partial void LogChanged(ILogger logger, NotchHotkey hotkey, HotkeyGesture gesture);
}
