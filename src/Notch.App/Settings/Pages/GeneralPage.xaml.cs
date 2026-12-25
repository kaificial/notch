using Notch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Notch.App.Settings.Pages;

public sealed partial class GeneralPage : Page
{
    public GeneralPage() => InitializeComponent();

    public SettingsViewModel ViewModel { get; private set; } = null!;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = (SettingsViewModel)e.Parameter;
        Bindings.Update();
        base.OnNavigatedTo(e);
    }

    private void OnMonitorBoxOpened(object sender, object e) => ViewModel.RefreshMonitorsCommand.Execute(null);

    private void OnAppBoxOpened(object sender, object e) => ViewModel.RefreshRunningAppsCommand.Execute(null);

    private void OnRemoveExcluded(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string exe })
        {
            ViewModel.RemoveExcludedAppCommand.Execute(exe);
        }
    }
}
