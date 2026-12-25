using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Notch.App.Controls;
using Notch.App.ViewModels;

namespace Notch.App.Views.Agents;

/// <summary>The agent manager: the session list and the detail of the one you picked.</summary>
public sealed partial class AgentManagerView : UserControl, INotchContentView, IFocusableContentView
{
    private AgentRowViewModel? _lastOpened;

    public AgentManagerView(AgentManagerViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Detail.ViewModel = viewModel;
        viewModel.PageChanged += OnPageChanged;
        Bindings.Update();
    }

    public AgentManagerViewModel ViewModel { get; }

    public static Visibility Not(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    public static Brush RowEdge(bool needsYou) => (Brush)Application.Current.Resources[needsYou ? "AmberBrush" : "ButtonEdgeBrush"];

    public static Brush StepBrush(bool needsYou, bool failed) =>
        (Brush)Application.Current.Resources[needsYou ? "AmberBrush" : failed ? "RedBrush" : "TextTertiaryBrush"];

    public void SetShown(bool shown) => ViewModel.SetShown(shown);

    public void FocusDefault() => FocusRow(0, FocusState.Keyboard);

    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        ViewModel.Interacted(); // reading with the keyboard doesn't count as idle
        base.OnKeyDown(e);
    }

    /// <summary>
    /// Keeps the keyboard somewhere sensible: on Back when a session opens, and on its row again when the list comes
    /// back.
    /// </summary>
    private void OnPageChanged(object? sender, EventArgs e)
    {
        Scroller.ChangeView(null, 0, null, disableAnimation: true);
        if (XamlRoot is null || FocusManager.GetFocusedElement(XamlRoot) is not Control focused)
        {
            _lastOpened = ViewModel.Selected ?? _lastOpened;
            return;
        }

        // The focus ring is for the keyboard. A mouse click moves focus without showing it.
        var how = focused.FocusState == FocusState.Pointer ? FocusState.Pointer : FocusState.Keyboard;
        if (ViewModel.ShowDetail)
        {
            _lastOpened = ViewModel.Selected;
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => Detail.FocusBack(how));
        }
        else
        {
            var index = _lastOpened is null ? 0 : Math.Max(0, ViewModel.Rows.IndexOf(_lastOpened));
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => FocusRow(index, how));
        }
    }

    private void FocusRow(int index, FocusState how)
    {
        if (SessionList.ContainerFromIndex(index) is ContentPresenter row && VisualTreeHelper.GetChildrenCount(row) > 0
            && VisualTreeHelper.GetChild(row, 0) is Control button)
        {
            button.Focus(how);
        }
    }
}
