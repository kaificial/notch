using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Notch.App.Interop;

/// <summary>
/// The pill usually has no focus, so we catch "Esc" and "click outside" with low-level hooks. They're only installed
/// while Expanded and come off on collapse. They never swallow input.
/// </summary>
internal sealed class LowLevelInputHooks : IDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private readonly HOOKPROC _mouseProc; // keep these alive, the OS holds raw pointers to them
    private readonly HOOKPROC _keyboardProc;
    private UnhookWindowsHookExSafeHandle? _mouseHook;
    private UnhookWindowsHookExSafeHandle? _keyboardHook;
    private Func<int, int, bool>? _isInside;

    public LowLevelInputHooks(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        _mouseProc = OnMouse;
        _keyboardProc = OnKeyboard;
    }

    /// <summary>A mouse button went down outside the pill (raised async on the UI thread).</summary>
    public event EventHandler? ClickedOutside;

    /// <summary>Someone pressed Esc, anywhere (raised async on the UI thread).</summary>
    public event EventHandler? EscapePressed;

    public bool IsActive => _mouseHook is { IsInvalid: false };

    /// <param name="isInsideScreenPoint">Is this screen point (physical px) on the pill?</param>
    public void Start(Func<int, int, bool> isInsideScreenPoint)
    {
        _isInside = isInsideScreenPoint;
        if (IsActive)
        {
            return;
        }

        _mouseHook = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_MOUSE_LL, _mouseProc, null, 0);
        _keyboardHook = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_KEYBOARD_LL, _keyboardProc, null, 0);
    }

    public void Stop()
    {
        _mouseHook?.Dispose();
        _keyboardHook?.Dispose();
        _mouseHook = null;
        _keyboardHook = null;
    }

    private LRESULT OnMouse(int code, WPARAM wParam, LPARAM lParam)
    {
        if (code >= 0)
        {
            var msg = (uint)wParam.Value;
            if (msg is PInvoke.WM_LBUTTONDOWN or PInvoke.WM_RBUTTONDOWN or PInvoke.WM_MBUTTONDOWN or PInvoke.WM_NCLBUTTONDOWN)
            {
                var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                if (_isInside is { } inside && !inside(data.pt.X, data.pt.Y))
                {
                    // Get out fast, because the OS drops slow LL hooks. Deal with it on the next dispatcher turn.
                    _dispatcher.TryEnqueue(() => ClickedOutside?.Invoke(this, EventArgs.Empty));
                }
            }
        }

        return PInvoke.CallNextHookEx(null, code, wParam, lParam);
    }

    private LRESULT OnKeyboard(int code, WPARAM wParam, LPARAM lParam)
    {
        if (code >= 0)
        {
            var msg = (uint)wParam.Value;
            if (msg is PInvoke.WM_KEYDOWN or PInvoke.WM_SYSKEYDOWN)
            {
                var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                if (data.vkCode == (uint)VIRTUAL_KEY.VK_ESCAPE)
                {
                    _dispatcher.TryEnqueue(() => EscapePressed?.Invoke(this, EventArgs.Empty));
                }
            }
        }

        return PInvoke.CallNextHookEx(null, code, wParam, lParam);
    }

    public void Dispose() => Stop();
}
