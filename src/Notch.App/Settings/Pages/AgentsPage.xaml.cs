using Notch.App.ViewModels;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Notch.App.Settings.Pages;

public sealed partial class AgentsPage : Page
{
    public AgentsPage() => InitializeComponent();

    public SettingsViewModel ViewModel { get; private set; } = null!;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = (SettingsViewModel)e.Parameter;
        Bindings.Update();
        base.OnNavigatedTo(e);
    }
}
