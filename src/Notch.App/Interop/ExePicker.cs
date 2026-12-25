using Windows.Storage.Pickers;

namespace Notch.App.Interop;

/// <summary>
/// A file picker for choosing an .exe to exclude. Desktop pickers need to know which window owns them.
/// </summary>
internal static class ExePicker
{
    public static async Task<string?> PickAsync(nint ownerHwnd)
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.ComputerFolder,
            ViewMode = PickerViewMode.List,
        };
        picker.FileTypeFilter.Add(".exe");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, ownerHwnd);
        var file = await picker.PickSingleFileAsync();
        return file?.Name;
    }
}
