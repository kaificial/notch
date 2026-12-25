using Notch.Core.Layout;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Notch.App.Interop;

/// <summary>
/// All the Win32 styling for the pill window in one place: popup style, tool window, no-activate, no DWM border or
/// rounded frame, and the hit-test region.
/// </summary>
internal static class WindowStyler
{
    private const WINDOW_STYLE FrameBits =
        WINDOW_STYLE.WS_CAPTION | WINDOW_STYLE.WS_THICKFRAME | WINDOW_STYLE.WS_SYSMENU |
        WINDOW_STYLE.WS_MINIMIZEBOX | WINDOW_STYLE.WS_MAXIMIZEBOX | WINDOW_STYLE.WS_BORDER |
        WINDOW_STYLE.WS_DLGFRAME;

    /// <summary>Makes the window a borderless tool popup that doesn't activate and that DWM doesn't decorate.</summary>
    public static unsafe void ApplyNotchStyles(nint hwnd)
    {
        var h = new HWND(hwnd);

        var style = (WINDOW_STYLE)PInvoke.GetWindowLongPtr(h, WINDOW_LONG_PTR_INDEX.GWL_STYLE);
        style = (style & ~FrameBits) | WINDOW_STYLE.WS_POPUP;
        PInvoke.SetWindowLongPtr(h, WINDOW_LONG_PTR_INDEX.GWL_STYLE, (nint)style);

        var ex = (WINDOW_EX_STYLE)PInvoke.GetWindowLongPtr(h, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        ex = (ex & ~WINDOW_EX_STYLE.WS_EX_APPWINDOW)
             | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW | WINDOW_EX_STYLE.WS_EX_NOACTIVATE;
        PInvoke.SetWindowLongPtr(h, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (nint)ex);

        // Win11 draws a 1 px border and rounds the corners. Turn both off, and the show/hide fades too.
        var corner = (int)DWM_WINDOW_CORNER_PREFERENCE.DWMWCP_DONOTROUND;
        PInvoke.DwmSetWindowAttribute(h, DWMWINDOWATTRIBUTE.DWMWA_WINDOW_CORNER_PREFERENCE, &corner, sizeof(int));
        var border = PInvoke.DWMWA_COLOR_NONE;
        PInvoke.DwmSetWindowAttribute(h, DWMWINDOWATTRIBUTE.DWMWA_BORDER_COLOR, &border, sizeof(uint));
        BOOL disableTransitions = true;
        PInvoke.DwmSetWindowAttribute(h, DWMWINDOWATTRIBUTE.DWMWA_TRANSITIONS_FORCEDISABLED, &disableTransitions, (uint)sizeof(BOOL));

        PInvoke.SetWindowPos(h, HWND.Null, 0, 0, 0, 0,
            SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER |
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED);
    }


    /// <summary>Moves and resizes without activating or changing Z-order.</summary>
    public static void SetBounds(nint hwnd, PixelRect bounds) =>
        PInvoke.SetWindowPos(new HWND(hwnd), HWND.Null, bounds.X, bounds.Y, bounds.Width, bounds.Height,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);

    /// <summary>
    /// Limits hit-testing (and painting) to a rounded rect, so clicks on the see-through margin go to the window
    /// underneath.
    /// </summary>
    /// <param name="rect">Relative to the window's top-left, in physical pixels.</param>
    /// <param name="radiusPx">The corner radius in physical pixels, or 0 for a plain rectangle.</param>
    public static void SetHitRegion(nint hwnd, PixelRect rect, int radiusPx)
    {
        // CreateRoundRectRgn leaves out the right and bottom edges, so +1.
        var rgn = PInvoke.CreateRoundRectRgn(rect.X, rect.Y, rect.Right + 1, rect.Bottom + 1, radiusPx * 2, radiusPx * 2);

        Apply(hwnd, rgn);
    }

    /// <summary>
    /// Limits hit-testing (and painting) to a polygon: the notch's outline. Clicks just outside its shoulders and
    /// rounded corners go to the window underneath.
    /// </summary>
    /// <param name="points">The outline in physical pixels, relative to the window's top-left.</param>
    public static unsafe void SetHitRegion(nint hwnd, IReadOnlyList<(int X, int Y)> points)
    {
        var buffer = new System.Drawing.Point[points.Count];
        for (var i = 0; i < points.Count; i++)
        {
            buffer[i] = new System.Drawing.Point(points[i].X, points[i].Y);
        }

        fixed (System.Drawing.Point* p = buffer)
        {
            Apply(hwnd, PInvoke.CreatePolygonRgn(p, buffer.Length, CREATE_POLYGON_RGN_MODE.WINDING));
        }
    }

    private static void Apply(nint hwnd, Windows.Win32.Graphics.Gdi.HRGN rgn)
    {
        // If this works the system owns the region, so only free it if the call failed.
        if (PInvoke.SetWindowRgn(new HWND(hwnd), rgn, true) == 0)
        {
            PInvoke.DeleteObject(rgn);
        }
    }
}
