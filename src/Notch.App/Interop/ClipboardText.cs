using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;

namespace Notch.App.Interop;

/// <summary>Puts text on the clipboard (Copy last message, Copy /hooks).</summary>
internal static class ClipboardText
{
    /// <summary>False if another app is hogging the clipboard.</summary>
    public static bool Set(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        try
        {
            Clipboard.SetContent(package);
            Clipboard.Flush(); // stays after Notch quits
            return true;
        }
        catch (COMException)
        {
            return false;
        }
    }
}
