using Microsoft.UI.Xaml.Controls;
using Notch.App.ViewModels;

namespace Notch.App.Settings;

/// <summary>Edits one hotkey (<see cref="HotkeyEditorViewModel"/>).</summary>
public sealed partial class HotkeyEditor : UserControl
{
    public HotkeyEditor() => InitializeComponent();

    public HotkeyEditorViewModel? ViewModel
    {
        get;
        set
        {
            if (!ReferenceEquals(field, value))
            {
                field = value;
                Bindings.Update();
            }
        }
    }

#pragma warning disable CA1822 // x:Bind functions have to be instance members
    public bool HasText(string? text) => !string.IsNullOrEmpty(text);

    public InfoBarSeverity Severity(bool isError) => isError ? InfoBarSeverity.Warning : InfoBarSeverity.Success;
#pragma warning restore CA1822
}
