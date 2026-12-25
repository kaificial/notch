using Notch.Core.Layout;
using Microsoft.Extensions.Logging;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Notch.App.Interop;

/// <summary>
/// Spots fullscreen apps by listening for events. It checks again on EVENT_SYSTEM_FOREGROUND, and on
/// EVENT_OBJECT_LOCATIONCHANGE for the foreground window only (that catches F11 / in-place fullscreen, where the
/// foreground doesn't change). No timers. Has to be made on a thread with a message loop.
/// </summary>
internal sealed partial class ForegroundWatcher : IDisposable
{
    private static readonly string[] ShellClasses = ["Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd"];

    private readonly HWND _ownHwnd;
    private readonly ILogger _logger;
    private readonly WINEVENTPROC _proc; // keep this alive, the OS holds a raw pointer to it
    private UnhookWinEventSafeHandle? _foregroundHook;
    private UnhookWinEventSafeHandle? _locationHook;
    private HWND _foreground;

    public ForegroundWatcher(nint ownHwnd, ILogger logger)
    {
        _ownHwnd = new HWND(ownHwnd);
        _logger = logger;
        _proc = OnWinEvent;
    }

    /// <summary>Fullscreen just turned on or off. Always on the UI thread.</summary>
    public event EventHandler<bool>? FullscreenChanged;

    /// <summary>A different window is in front now. Always on the UI thread.</summary>
    public event EventHandler? ForegroundChanged;

    public bool IsFullscreen { get; private set; }

    /// <summary>
    /// The file name of the foreground window's process (e.g. <c>vlc.exe</c>). Null for our own windows, or if we don't
    /// know.
    /// </summary>
    public string? ForegroundExe { get; private set; }

    public void Start()
    {
        _foregroundHook = PInvoke.SetWinEventHook(
            PInvoke.EVENT_SYSTEM_FOREGROUND, PInvoke.EVENT_SYSTEM_FOREGROUND, null, _proc, 0, 0,
            PInvoke.WINEVENT_OUTOFCONTEXT | PInvoke.WINEVENT_SKIPOWNPROCESS);
        if (_foregroundHook.IsInvalid)
        {
            LogHookFailed(_logger, "EVENT_SYSTEM_FOREGROUND");
        }

        TrackForeground(PInvoke.GetForegroundWindow());
        Evaluate();
    }

    private void OnWinEvent(HWINEVENTHOOK hook, uint evt, HWND hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (evt == PInvoke.EVENT_SYSTEM_FOREGROUND)
        {
            TrackForeground(hwnd);
            ForegroundChanged?.Invoke(this, EventArgs.Empty);
            Evaluate();
        }
        else if (evt == PInvoke.EVENT_OBJECT_LOCATIONCHANGE
                 && hwnd == _foreground && idObject == (int)OBJECT_IDENTIFIER.OBJID_WINDOW && idChild == 0)
        {
            // Dragging a window sends these non-stop. Moving can only turn fullscreen on by covering the monitor, so
            // don't bother the shell about every step.
            if (IsFullscreen || (PInvoke.GetWindowRect(hwnd, out var r)
                && FullscreenPolicy.Covers(MonitorPlacement.ToRect(r), MonitorPlacement.BoundsForWindow(hwnd))))
            {
                Evaluate();
            }
        }
    }

    /// <summary>
    /// Limits the location-change hook to the foreground window's thread, so we only hear about that one.
    /// </summary>
    private void TrackForeground(HWND hwnd)
    {
        _foreground = hwnd;
        ForegroundExe = null;
        _locationHook?.Dispose();
        _locationHook = null;
        if (hwnd.IsNull || hwnd == _ownHwnd)
        {
            return;
        }

        uint pid;
        uint tid;
        unsafe
        {
            tid = PInvoke.GetWindowThreadProcessId(hwnd, &pid);
        }

        if (tid == 0)
        {
            return;
        }

        ForegroundExe = ProcessNames.ExeName(pid);
        _locationHook = PInvoke.SetWinEventHook(
            PInvoke.EVENT_OBJECT_LOCATIONCHANGE, PInvoke.EVENT_OBJECT_LOCATIONCHANGE, null, _proc, pid, tid,
            PInvoke.WINEVENT_OUTOFCONTEXT | PInvoke.WINEVENT_SKIPOWNPROCESS);
    }

    private void Evaluate()
    {
        PInvoke.SHQueryUserNotificationState(out var quns);

        PixelRect? fgRect = null;
        PixelRect? monRect = null;
        var shellOrSelf = true;
        if (!_foreground.IsNull)
        {
            shellOrSelf = _foreground == _ownHwnd || IsShellWindow(_foreground);
            if (PInvoke.GetWindowRect(_foreground, out var r))
            {
                fgRect = MonitorPlacement.ToRect(r);
                monRect = MonitorPlacement.BoundsForWindow(_foreground);
            }
        }

        var fullscreen = FullscreenPolicy.IsFullscreen((UserNotificationState)(int)quns, fgRect, monRect, shellOrSelf);
        if (fullscreen != IsFullscreen)
        {
            IsFullscreen = fullscreen;
            LogFullscreen(_logger, fullscreen, (int)quns);
            FullscreenChanged?.Invoke(this, fullscreen);
        }
    }

    private static bool IsShellWindow(HWND hwnd)
    {
        Span<char> buffer = stackalloc char[64];
        var len = PInvoke.GetClassName(hwnd, buffer);
        if (len <= 0)
        {
            return false;
        }

        var name = buffer[..len];
        foreach (var shell in ShellClasses)
        {
            if (name.SequenceEqual(shell))
            {
                return true;
            }
        }

        return false;
    }

    public void Dispose()
    {
        _locationHook?.Dispose();
        _foregroundHook?.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "SetWinEventHook failed for {Event}")]
    private static partial void LogHookFailed(ILogger logger, string @event);

    [LoggerMessage(Level = LogLevel.Information, Message = "Fullscreen = {Fullscreen} (QUNS {State})")]
    private static partial void LogFullscreen(ILogger logger, bool fullscreen, int state);
}
