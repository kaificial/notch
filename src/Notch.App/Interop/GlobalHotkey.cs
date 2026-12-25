using Notch.Core.Settings;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Notch.App.Interop;

/// <summary>
/// A RegisterHotKey registration. The window that owns it gets WM_HOTKEY with <see cref="Id"/> in wParam.
/// </summary>
internal sealed class GlobalHotkey : IDisposable
{
    private readonly nint _hwnd;

    private GlobalHotkey(nint hwnd, int id)
    {
        _hwnd = hwnd;
        Id = id;
    }

    public int Id { get; }

    /// <summary>Registers Ctrl+Alt+Shift+<paramref name="key"/>. Null if another app already has it.</summary>
    public static GlobalHotkey? TryRegisterCtrlAltShift(nint hwnd, int id, char key) =>
        TryRegister(hwnd, id, HOT_KEY_MODIFIERS.MOD_CONTROL | HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_SHIFT, key);

    /// <summary>Registers a gesture from settings, like Win+Alt+I. Null if another app already has it.</summary>
    /// <remarks><see cref="HotkeyModifiers"/> values are the Win32 MOD_* flags, so they go straight through.</remarks>
    public static GlobalHotkey? TryRegister(nint hwnd, int id, HotkeyGesture gesture) =>
        TryRegister(hwnd, id, (HOT_KEY_MODIFIERS)(uint)gesture.Modifiers, (uint)gesture.VirtualKey);

    private static GlobalHotkey? TryRegister(nint hwnd, int id, HOT_KEY_MODIFIERS modifiers, char key) =>
        TryRegister(hwnd, id, modifiers, (uint)char.ToUpperInvariant(key)); // for letters/digits the VK code is just the ASCII code

    private static GlobalHotkey? TryRegister(nint hwnd, int id, HOT_KEY_MODIFIERS modifiers, uint vk) =>
        PInvoke.RegisterHotKey(new HWND(hwnd), id, modifiers | HOT_KEY_MODIFIERS.MOD_NOREPEAT, vk)
            ? new GlobalHotkey(hwnd, id)
            : null;

    public void Dispose() => PInvoke.UnregisterHotKey(new HWND(_hwnd), Id);
}
