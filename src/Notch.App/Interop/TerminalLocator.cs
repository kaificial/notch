using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Notch.Agents;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Diagnostics.ToolHelp;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Notch.App.Interop;

/// <summary>
/// Finds the terminal an agent runs in. It walks up from the hook shim's process to the first ancestor with a window
/// (shim → agent → shell → Windows Terminal / VS Code). A Windows Terminal window can have lots of tabs. We bring up
/// the right window, but not the tab.
/// </summary>
internal sealed partial class TerminalLocator(ILogger<TerminalLocator> logger) : ITerminalLocator
{
    private const int MaxDepth = 16;

    /// <summary>Above these there's no terminal, only Windows itself.</summary>
    private static readonly HashSet<string> Roots = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "svchost.exe", "services.exe", "winlogon.exe", "wininit.exe", "sihost.exe", "userinit.exe",
    };

    /// <summary>Windows that might have the session in their title, for when we have to guess.</summary>
    private static readonly HashSet<string> Terminals = new(StringComparer.OrdinalIgnoreCase)
    {
        "WindowsTerminal.exe", "OpenConsole.exe", "conhost.exe", "cmd.exe", "powershell.exe", "pwsh.exe", "bash.exe", "mintty.exe",
        "wezterm-gui.exe", "alacritty.exe", "Code.exe", "Code - Insiders.exe", "Cursor.exe", "Windsurf.exe",
    };

    public nint FindWindow(int processId)
    {
        var ancestors = Ancestors((uint)processId);
        var best = (Depth: int.MaxValue, Window: default(HWND));
        PInvoke.EnumWindows((hwnd, _) =>
        {
            // Start at the top of the z-order, so the first match at a depth is the window used last.
            if (RunningApps.IsAppWindow(hwnd) && ancestors.IndexOf(OwnerOf(hwnd)) is >= 0 and var depth && depth < best.Depth)
            {
                best = (depth, hwnd);
            }

            return true;
        }, default);
        return best.Window;
    }

    public void Show(nint window, string? title, string label, string folder)
    {
        var target = new HWND(window);
        if (window == 0 || !PInvoke.IsWindow(target) || !RunningApps.IsAppWindow(target))
        {
            target = FindByTitle(title, label);
        }

        if (!target.IsNull)
        {
            if (PInvoke.IsIconic(target))
            {
                PInvoke.ShowWindow(target, SHOW_WINDOW_CMD.SW_RESTORE);
            }

            if (PInvoke.SetForegroundWindow(target))
            {
                return;
            }
        }

        OpenNew(folder);
    }

    /// <summary>The process and its ancestors, nearest first. Stops before it gets to Windows' own processes.</summary>
    private static List<uint> Ancestors(uint pid)
    {
        var parents = Parents();
        var chain = new List<uint>();
        while (chain.Count < MaxDepth && pid != 0 && parents.TryGetValue(pid, out var p) && !Roots.Contains(p.Exe) && !chain.Contains(pid))
        {
            chain.Add(pid);
            if (!StartedBefore(p.Parent, pid))
            {
                break; // the parent is gone and a newer process got its id
            }

            pid = p.Parent;
        }

        return chain;
    }

    private static unsafe Dictionary<uint, (uint Parent, string Exe)> Parents()
    {
        var result = new Dictionary<uint, (uint, string)>();
        using var snapshot = PInvoke.CreateToolhelp32Snapshot_SafeHandle(CREATE_TOOLHELP_SNAPSHOT_FLAGS.TH32CS_SNAPPROCESS, 0);
        if (snapshot.IsInvalid)
        {
            return result;
        }

        var entry = new PROCESSENTRY32W { dwSize = (uint)sizeof(PROCESSENTRY32W) };
        for (var ok = PInvoke.Process32FirstW(snapshot, ref entry); ok; ok = PInvoke.Process32NextW(snapshot, ref entry))
        {
            result[entry.th32ProcessID] = (entry.th32ParentProcessID, entry.szExeFile.ToString());
        }

        return result;
    }

    private static bool StartedBefore(uint parent, uint child)
    {
        try
        {
            using var p = Process.GetProcessById((int)parent);
            using var c = Process.GetProcessById((int)child);
            return p.StartTime <= c.StartTime;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return true; // an elevated terminal won't tell us its start time
        }
        catch (ArgumentException)
        {
            return false; // that process is gone
        }
    }

    private static unsafe uint OwnerOf(HWND hwnd)
    {
        uint pid = 0;
        _ = PInvoke.GetWindowThreadProcessId(hwnd, &pid);
        return pid;
    }

    private static HWND FindByTitle(string? title, string label)
    {
        var found = default(HWND);
        string?[] names = [title, label];
        foreach (var name in names.Where(n => !string.IsNullOrWhiteSpace(n)))
        {
            PInvoke.EnumWindows((hwnd, _) =>
            {
                if (RunningApps.IsAppWindow(hwnd) && TitleOf(hwnd).Contains(name!, StringComparison.OrdinalIgnoreCase)
                    && ProcessNames.ExeName(OwnerOf(hwnd)) is { } exe && Terminals.Contains(exe))
                {
                    found = hwnd;
                    return false;
                }

                return true;
            }, default);
            if (!found.IsNull)
            {
                break;
            }
        }

        return found;
    }

    private static string TitleOf(HWND hwnd)
    {
        Span<char> buffer = stackalloc char[512];
        var length = PInvoke.GetWindowText(hwnd, buffer);
        return new string(buffer[..length]);
    }

    /// <summary>
    /// Opens a new terminal in the folder. The folder goes in as the working directory and never on the command line,
    /// because Windows Terminal reads ';' there as the start of another command.
    /// </summary>
    private void OpenNew(string folder)
    {
        if (!Directory.Exists(folder))
        {
            folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        if (!TryStart("wt.exe", "-d .", folder) && !TryStart("powershell.exe", string.Empty, folder))
        {
            LogNoTerminal(logger);
        }
    }

    private static bool TryStart(string program, string arguments, string folder)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(program, arguments) { WorkingDirectory = folder, UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException or COMException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Open terminal: no terminal could be started")]
    private static partial void LogNoTerminal(ILogger logger);
}
