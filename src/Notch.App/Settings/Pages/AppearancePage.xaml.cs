using Notch.App.ViewModels;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Notch.App.Settings.Pages;

public sealed partial class AppearancePage : Page
{
    public AppearancePage() => InitializeComponent();

    public SettingsViewModel ViewModel { get; private set; } = null!;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = (SettingsViewModel)e.Parameter;
        Bindings.Update();
        base.OnNavigatedTo(e);
    }

#pragma warning disable CA1822 // x:Bind functions have to be instance members
    public bool Not(bool value) => !value;
#pragma warning restore CA1822
}
