using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Notch.App.Interop;

/// <summary>The exe names of apps with a visible top-level window, for the "excluded apps" picker.</summary>
internal static class RunningApps
{
    public static IReadOnlyList<string> WithWindows()
    {
        var own = Path.GetFileName(Environment.ProcessPath) ?? string.Empty;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        PInvoke.EnumWindows((hwnd, _) =>
        {
            if (IsAppWindow(hwnd) && ExeOf(hwnd) is { } exe && !string.Equals(exe, own, StringComparison.OrdinalIgnoreCase))
            {
                names.Add(exe);
            }

            return true;
        }, default);

        return [.. names.Order(StringComparer.OrdinalIgnoreCase)];
    }

    internal static unsafe bool IsAppWindow(HWND hwnd)
    {
        if (!PInvoke.IsWindowVisible(hwnd) || PInvoke.GetWindowTextLength(hwnd) == 0)
        {
            return false;
        }

        // "Visible" but cloaked: suspended UWP frames, the touch keyboard host, windows on other virtual desktops.
        uint cloaked = 0;
        if (PInvoke.DwmGetWindowAttribute(hwnd, DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &cloaked, sizeof(uint)).Succeeded && cloaked != 0)
        {
            return false;
        }

        var ex = (WINDOW_EX_STYLE)PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        return !ex.HasFlag(WINDOW_EX_STYLE.WS_EX_TOOLWINDOW);
    }

    private static unsafe string? ExeOf(HWND hwnd)
    {
        uint pid;
        return PInvoke.GetWindowThreadProcessId(hwnd, &pid) == 0 ? null : ProcessNames.ExeName(pid);
    }
}
