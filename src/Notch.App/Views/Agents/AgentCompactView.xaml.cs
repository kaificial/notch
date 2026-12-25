using Notch.App.Controls;
using Notch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Notch.App.Views.Agents;

/// <summary>A compact agent session: folder wing · step wing. The host decides the mascot's mood.</summary>
public sealed partial class AgentCompactView : UserControl, INotchContentView
{
    public AgentCompactView(AgentSessionViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Bindings.Update();
    }

    public AgentSessionViewModel ViewModel { get; }

    public static Brush StepBrush(bool needsYou, bool failed) =>
        (Brush)Application.Current.Resources[needsYou ? "AmberBrush" : failed ? "RedBrush" : "TextPrimaryBrush"];

    public static Visibility Has(string text) => string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;

    public void SetShown(bool shown)
    {
    }
}
