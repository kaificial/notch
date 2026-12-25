using System.Drawing;
using Notch.Core.Layout;
using Notch.Core.Settings;
using Windows.Win32;
using Windows.Win32.Devices.Display;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.HiDpi;

namespace Notch.App.Interop;

/// <summary>A monitor's bounds, work area and DPI scale, in physical pixels.</summary>
/// <param name="Id">
/// An id that stays the same, for saving settings per monitor (the monitor's device interface path).
/// </param>
internal readonly record struct MonitorSnapshot(nint Handle, string Id, PixelRect Bounds, PixelRect WorkArea, double Scale);

/// <summary>Looks up monitors so we can place the pill (per-monitor DPI v2). UI thread only.</summary>
internal static class MonitorPlacement
{
    private const uint EddGetDeviceInterfaceName = 0x1;

    /// <summary>
    /// Adapter name → stable id. EnumDisplayDevices asks the driver, and that's too slow to do on every move of a drag.
    /// </summary>
    private static readonly Dictionary<string, string> StableIds = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Monitors got plugged in, removed or moved around, so adapter names might mean different monitors now.
    /// </summary>
    public static void ForgetDevices() => StableIds.Clear();

    /// <summary>The primary monitor (the one with the virtual-screen origin in it).</summary>
    public static MonitorSnapshot Primary() =>
        Describe(PInvoke.MonitorFromPoint(new Point(0, 0), MONITOR_FROM_FLAGS.MONITOR_DEFAULTTOPRIMARY));

    /// <summary>
    /// The monitor that <c>placement.monitor</c> names. The primary one if the setting says so, or while the chosen one
    /// isn't plugged in.
    /// </summary>
    public static MonitorSnapshot Chosen(string setting)
    {
        if (!string.Equals(setting, PlacementSettings.PrimaryMonitor, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var monitor in All())
            {
                if (string.Equals(monitor.Id, setting, StringComparison.OrdinalIgnoreCase))
                {
                    return monitor;
                }
            }
        }

        return Primary();
    }

    /// <summary>Every monitor that's plugged in.</summary>
    public static unsafe IReadOnlyList<MonitorSnapshot> All()
    {
        var handles = new List<HMONITOR>();
        PInvoke.EnumDisplayMonitors(default, null, (monitor, _, _, _) =>
        {
            handles.Add(monitor);
            return true;
        }, default);
        return [.. handles.Select(Describe)];
    }

    /// <summary>
    /// The monitor under a screen point (the nearest one if there isn't any). Cheap if it's still
    /// <paramref name="current"/>.
    /// </summary>
    public static MonitorSnapshot AtPoint(int x, int y, MonitorSnapshot current)
    {
        var monitor = PInvoke.MonitorFromPoint(new Point(x, y), MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        return monitor == current.Handle ? current : Describe(monitor);
    }

    /// <summary>The monitor a window is mostly on.</summary>
    public static MonitorSnapshot ForWindow(nint hwnd) =>
        Describe(PInvoke.MonitorFromWindow(new HWND(hwnd), MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST));

    /// <summary>Just the bounds of the monitor a window is mostly on (no DPI or device lookup).</summary>
    public static unsafe PixelRect BoundsForWindow(nint hwnd)
    {
        var info = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        PInvoke.GetMonitorInfo(PInvoke.MonitorFromWindow(new HWND(hwnd), MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST), &info);
        return ToRect(info.rcMonitor);
    }

    /// <summary>
    /// Monitor id → the name Windows Settings shows ("LG ULTRAGEAR"). Monitors that don't give a name are left out.
    /// </summary>
    public static unsafe IReadOnlyDictionary<string, string> Names()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        const QUERY_DISPLAY_CONFIG_FLAGS Active = QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS;
        if (PInvoke.GetDisplayConfigBufferSizes(Active, out var pathCount, out var modeCount) != WIN32_ERROR.ERROR_SUCCESS)
        {
            return names;
        }

        var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
        var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
        fixed (DISPLAYCONFIG_PATH_INFO* p = paths)
        fixed (DISPLAYCONFIG_MODE_INFO* m = modes)
        {
            if (PInvoke.QueryDisplayConfig(Active, &pathCount, p, &modeCount, m, null) != WIN32_ERROR.ERROR_SUCCESS)
            {
                return names; // the monitors changed on us, but the picker asks again when it opens
            }
        }

        foreach (var path in paths.AsSpan(0, (int)pathCount))
        {
            var target = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
            target.header.type = DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
            target.header.size = (uint)sizeof(DISPLAYCONFIG_TARGET_DEVICE_NAME);
            target.header.adapterId = path.targetInfo.adapterId;
            target.header.id = path.targetInfo.id;
            if (PInvoke.DisplayConfigGetDeviceInfo(&target.header) != 0)
            {
                continue;
            }

            var name = target.monitorFriendlyDeviceName.ToString();
            if (name.Length == 0 && target.outputTechnology is DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL
                or DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED
                or DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_LVDS)
            {
                name = "Built-in display";
            }

            if (name.Length > 0)
            {
                names[target.monitorDevicePath.ToString()] = name;
            }
        }

        return names;
    }

    private static unsafe MonitorSnapshot Describe(HMONITOR monitor)
    {
        var info = new MONITORINFOEXW();
        info.monitorInfo.cbSize = (uint)sizeof(MONITORINFOEXW);
        PInvoke.GetMonitorInfo(monitor, (MONITORINFO*)&info);

        var scale = 1.0;
        if (PInvoke.GetDpiForMonitor(monitor, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out var dpiX, out _).Succeeded && dpiX > 0)
        {
            scale = dpiX / 96.0;
        }

        var device = info.szDevice.ToString();
        return new MonitorSnapshot(monitor, StableId(device), ToRect(info.monitorInfo.rcMonitor), ToRect(info.monitorInfo.rcWork), scale);
    }

    /// <summary>
    /// Names like <c>\\.\DISPLAY1</c> get renumbered if you plug monitors in in a different order. The monitor's device
    /// interface path (it has the EDID model and connector in it) survives that. If we can't get it, we use the adapter
    /// name.
    /// </summary>
    private static unsafe string StableId(string adapterDevice)
    {
        if (StableIds.TryGetValue(adapterDevice, out var known))
        {
            return known;
        }

        var dd = new DISPLAY_DEVICEW { cb = (uint)sizeof(DISPLAY_DEVICEW) };
        if (PInvoke.EnumDisplayDevices(adapterDevice, 0, ref dd, EddGetDeviceInterfaceName))
        {
            var id = dd.DeviceID.ToString();
            if (!string.IsNullOrEmpty(id))
            {
                StableIds[adapterDevice] = id;
                return id;
            }
        }

        return adapterDevice; // don't remember this one, the monitor may still be starting up
    }

    internal static PixelRect ToRect(RECT r) => new(r.left, r.top, r.right - r.left, r.bottom - r.top);
}
