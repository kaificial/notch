using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Notch.App.ViewModels;

namespace Notch.App.Controls;

/// <summary>Previous, play/pause, next and mute for whatever Windows says is playing.</summary>
public sealed partial class MediaControls : UserControl
{
    public MediaControls() => InitializeComponent();

    public MediaViewModel? ViewModel
    {
        get;
        set
        {
            field = value;
            Bindings.Update();
        }
    }

    // Pressing between buttons, or on a disabled one, isn't a click on the pill. A right-click is, because that hides
    // the notch.
    private void OnPointerPressed(object sender, PointerRoutedEventArgs e) =>
        e.Handled = !e.GetCurrentPoint(this).Properties.IsRightButtonPressed;
}
