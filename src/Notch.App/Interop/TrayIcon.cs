using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Notch.App.Interop;

/// <summary>
/// The icon in the notification area. Left click or Enter toggles Show/Hide. Right click or the context-menu key opens
/// Show/Hide, Hide for 1 hour, Settings, Quit. It has its own hidden window, so the pill's window never has to come to
/// the foreground for the menu. It adds itself back when Explorer restarts (<c>TaskbarCreated</c>). Has to be made on
/// the UI thread (its message loop drives the hidden window). It only raises events, and the App decides what they do.
/// </summary>
internal sealed partial class TrayIcon : IDisposable
{
    private const string ClassName = "Notch.TrayIcon";
    private const uint CallbackMessage = PInvoke.WM_APP + 1;
    private const uint IconId = 1;
    private const int KeySelectDebounceMs = 300; // Enter can come in as two NIN_KEYSELECTs
    private const uint NinKeySelect = PInvoke.NIN_SELECT | 0x1; // NIN_SELECT | NINF_KEY (not in the metadata)

    private enum Command : uint
    {
        ToggleHidden = 1,
        HideForHour = 2,
        Settings = 3,
        Quit = 4,
    }

    private readonly ILogger _logger;
    private readonly WNDPROC _proc; // keep this alive, the OS holds a raw pointer to it
    private readonly uint _taskbarCreated;
    private readonly string _iconPath;
    private HWND _hwnd;
    private HICON _icon;
    private bool _added;
    private long _lastSelect;

    public TrayIcon(string iconPath, ILogger logger)
    {
        _iconPath = iconPath;
        _logger = logger;
        _proc = WndProc;
        _taskbarCreated = PInvoke.RegisterWindowMessage("TaskbarCreated");
    }

    /// <summary>Left click / Enter, or the Show/Hide menu item.</summary>
    public event EventHandler? ToggleRequested;

    public event EventHandler? HideForHourRequested;

    public event EventHandler? SettingsRequested;

    public event EventHandler? QuitRequested;

    /// <summary>We ask this when the menu opens, so the first item says "Show" while the notch is hidden.</summary>
    public Func<bool>? IsHidden { get; set; }

    public unsafe void Show()
    {
        var instance = PInvoke.GetModuleHandle(null);
        fixed (char* className = ClassName)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(), // native size: the WNDPROC delegate field marshals to a function pointer
                lpfnWndProc = _proc,
                hInstance = (HINSTANCE)instance.DangerousGetHandle(),
                lpszClassName = className,
            };

            // If an earlier TrayIcon registered it, this fails with "class already exists". That's fine.
            PInvoke.RegisterClassEx(wc);
            _hwnd = PInvoke.CreateWindowEx(0, ClassName, "Notch tray", 0, 0, 0, 0, 0, HWND.Null, null, instance, null);
        }

        if (_hwnd.IsNull)
        {
            LogFailed(_logger, "CreateWindowEx", Marshal.GetLastPInvokeError());
            return;
        }

        var size = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSMICON);
        var handle = PInvoke.LoadImage(null, _iconPath, GDI_IMAGE_TYPE.IMAGE_ICON, size, size, IMAGE_FLAGS.LR_LOADFROMFILE);
        _icon = new HICON(handle.DangerousGetHandle());
        handle.SetHandleAsInvalid(); // we free this ourselves with DestroyIcon
        if (_icon.IsNull)
        {
            LogFailed(_logger, "LoadImage " + _iconPath, Marshal.GetLastPInvokeError());
        }

        Add();
    }

    private unsafe void Add()
    {
        var data = NewData();
        data.uFlags = NOTIFY_ICON_DATA_FLAGS.NIF_MESSAGE | NOTIFY_ICON_DATA_FLAGS.NIF_ICON | NOTIFY_ICON_DATA_FLAGS.NIF_TIP | NOTIFY_ICON_DATA_FLAGS.NIF_SHOWTIP;
        data.uCallbackMessage = CallbackMessage;
        data.hIcon = _icon;
        data.szTip = "Notch";
        _added = PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_ADD, &data);
        if (!_added)
        {
            LogFailed(_logger, "Shell_NotifyIcon(NIM_ADD)", Marshal.GetLastPInvokeError());
            return;
        }

        // Version 4 gets us better callbacks (NIN_SELECT/NIN_KEYSELECT, WM_CONTEXTMENU with anchor coordinates).
        data.Anonymous.uVersion = PInvoke.NOTIFYICON_VERSION_4;
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_SETVERSION, &data);
        LogAdded(_logger);
    }

    private unsafe NOTIFYICONDATAW NewData() => new()
    {
        cbSize = (uint)sizeof(NOTIFYICONDATAW),
        hWnd = _hwnd,
        uID = IconId,
    };

    private LRESULT WndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        if (msg == CallbackMessage)
        {
            // Version 4: LOWORD(lParam) is the event, and wParam has the anchor point (x low, y high).
            var evt = (uint)(lParam.Value & 0xFFFF);
            switch (evt)
            {
                case PInvoke.WM_CONTEXTMENU:
                    ShowMenu((short)(wParam.Value & 0xFFFF), (short)((wParam.Value >> 16) & 0xFFFF));
                    break;
                case PInvoke.NIN_SELECT:
                case NinKeySelect:
                    var now = Environment.TickCount64;
                    if (now - _lastSelect > KeySelectDebounceMs)
                    {
                        _lastSelect = now;
                        ToggleRequested?.Invoke(this, EventArgs.Empty);
                    }

                    break;
            }

            return new LRESULT(0);
        }

        if (msg == _taskbarCreated && _taskbarCreated != 0)
        {
            LogExplorerRestarted(_logger);
            Add();
            return new LRESULT(0);
        }

        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private unsafe void ShowMenu(int x, int y)
    {
        var menu = PInvoke.CreatePopupMenu();
        try
        {
            var hidden = IsHidden?.Invoke() ?? false;
            Append(menu, Command.ToggleHidden, hidden ? "&Show" : "&Hide");
            Append(menu, Command.HideForHour, "Hide for 1 &hour");
            Append(menu, Command.Settings, "&Settings…");
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, default(PCWSTR));
            Append(menu, Command.Quit, "&Quit");

            // The dance the docs tell you to do for tray menus. Bring our (hidden) window to the foreground so the menu
            // closes when the user clicks elsewhere, then post WM_NULL so a second right click works right away.
            PInvoke.SetForegroundWindow(_hwnd);
            var flags = TRACK_POPUP_MENU_FLAGS.TPM_RETURNCMD | TRACK_POPUP_MENU_FLAGS.TPM_RIGHTBUTTON | TRACK_POPUP_MENU_FLAGS.TPM_BOTTOMALIGN;
            var command = (Command)(uint)PInvoke.TrackPopupMenuEx(menu, (uint)flags, x, y, _hwnd, null).Value;
            PInvoke.PostMessage(_hwnd, PInvoke.WM_NULL, default, default);

            switch (command)
            {
                case Command.ToggleHidden:
                    ToggleRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case Command.HideForHour:
                    HideForHourRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case Command.Settings:
                    SettingsRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case Command.Quit:
                    QuitRequested?.Invoke(this, EventArgs.Empty);
                    break;
            }
        }
        finally
        {
            PInvoke.DestroyMenu(menu);
        }
    }

    private static unsafe void Append(HMENU menu, Command command, string text)
    {
        fixed (char* p = text)
        {
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, (nuint)command, new PCWSTR(p));
        }
    }

    public unsafe void Dispose()
    {
        if (_added)
        {
            var data = NewData();
            PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_DELETE, &data);
            _added = false;
        }

        if (!_icon.IsNull)
        {
            PInvoke.DestroyIcon(_icon);
            _icon = HICON.Null;
        }

        if (!_hwnd.IsNull)
        {
            PInvoke.DestroyWindow(_hwnd);
            _hwnd = HWND.Null;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Tray icon added")]
    private static partial void LogAdded(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Explorer restarted; re-adding tray icon")]
    private static partial void LogExplorerRestarted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Tray icon: {Call} failed (error {Error})")]
    private static partial void LogFailed(ILogger logger, string call, int error);
}
