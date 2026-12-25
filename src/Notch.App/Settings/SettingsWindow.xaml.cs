using Notch.App.Settings.Pages;
using Notch.App.ViewModels;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using WinUIEx;

namespace Notch.App.Settings;

/// <summary>The settings window. It owns its <see cref="SettingsViewModel"/> and disposes it on close.</summary>
public sealed partial class SettingsWindow : Window
{
    private static readonly Dictionary<string, Type> Pages = new(StringComparer.Ordinal)
    {
        ["General"] = typeof(GeneralPage),
        ["Appearance"] = typeof(AppearancePage),
        ["Agents"] = typeof(AgentsPage),
        ["About"] = typeof(AboutPage),
    };

    private readonly SettingsViewModel _viewModel;

    public SettingsWindow(SettingsViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();

        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Notch.ico"));
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;

        var width = (double)Application.Current.Resources["SettingsWindowWidth"];
        var height = (double)Application.Current.Resources["SettingsWindowHeight"];
        this.SetWindowSize(width, height); // WinUIEx: DIPs, scaled for the monitor
        this.CenterOnScreen();

        _viewModel.OwnerHwnd = this.GetWindowHandle();
        Closed += (_, _) => _viewModel.Dispose();
        Navigate("General");
    }

    /// <summary>Shows a page by tag (General, Appearance, Agents, About).</summary>
    public void Navigate(string tag)
    {
        var item = Nav.MenuItems.Concat(Nav.FooterMenuItems)
            .OfType<NavigationViewItem>()
            .FirstOrDefault(i => string.Equals(i.Tag as string, tag, StringComparison.Ordinal));
        if (item is not null)
        {
            Nav.SelectedItem = item; // raises SelectionChanged → navigates
        }
    }

    private void OnSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem { Tag: string tag } && Pages.TryGetValue(tag, out var page)
            && ContentFrame.CurrentSourcePageType != page)
        {
            ContentFrame.Navigate(page, _viewModel, new SuppressNavigationTransitionInfo());
        }
    }
}
