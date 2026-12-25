using Windows.Win32;
using Windows.Win32.System.Threading;

namespace Notch.App.Interop;

/// <summary>Process id → exe file name. It's cheap, and doesn't need access to the process's modules.</summary>
internal static class ProcessNames
{
    /// <summary>
    /// The exe file name of <paramref name="pid"/> (e.g. <c>vlc.exe</c>), or null if we can't read it.
    /// </summary>
    public static string? ExeName(uint pid)
    {
        if (pid == 0)
        {
            return null;
        }

        // Limited information works for elevated processes too (reading MainModule doesn't).
        using var process = PInvoke.OpenProcess_SafeHandle(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process.IsInvalid)
        {
            return null;
        }

        Span<char> buffer = stackalloc char[1024];
        var size = (uint)buffer.Length;
        if (!PInvoke.QueryFullProcessImageName(process, PROCESS_NAME_FORMAT.PROCESS_NAME_WIN32, buffer, ref size))
        {
            return null;
        }

        return Path.GetFileName(new string(buffer[..(int)size]));
    }
}
