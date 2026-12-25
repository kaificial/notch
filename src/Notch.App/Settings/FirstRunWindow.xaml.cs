using Notch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using WinUIEx;

namespace Notch.App.Settings;

/// <summary>
/// The welcome flow. Which step you're on is view state, and every setting it touches goes through the view model.
/// </summary>
public sealed partial class FirstRunWindow : Window
{
    private readonly UIElement[] _steps;
    private int _step;

    public FirstRunWindow(SettingsViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        _steps = [StepWelcome, StepAgents, StepHotkey];

        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Notch.ico"));
        var width = (double)Application.Current.Resources["FirstRunWindowWidth"];
        var height = (double)Application.Current.Resources["FirstRunWindowHeight"];
        this.SetWindowSize(width, height);
        this.CenterOnScreen();
        this.SetIsResizable(false);
        this.SetIsMaximizable(false);

        // Closing the window counts as done no matter how you do it, so it doesn't nag on every launch.
        Closed += (_, _) =>
        {
            ViewModel.CompleteFirstRun();
            ViewModel.Dispose();
        };

        ShowStep(0);
    }

    public SettingsViewModel ViewModel { get; }

#pragma warning disable CA1822 // x:Bind functions have to be instance members
    public string HotkeyTip(string hotkey) => $"Press {hotkey} in any app to open Notch's controls while it's showing a session; with a permission or question waiting, the card takes the keyboard.";

    public string HideTip(string hotkey) => $"If it covers something, such as a browser tab, right-click it or press {hotkey}. It hides for a few seconds, then comes back.";
#pragma warning restore CA1822

    private void ShowStep(int step)
    {
        _step = step;
        for (var i = 0; i < _steps.Length; i++)
        {
            _steps[i].Visibility = i == step ? Visibility.Visible : Visibility.Collapsed;
        }

        var last = step == _steps.Length - 1;
        BackButton.Visibility = step == 0 ? Visibility.Collapsed : Visibility.Visible;
        SkipButton.Visibility = last ? Visibility.Collapsed : Visibility.Visible;
        NextButton.Content = last ? "Done" : "Next";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(NextButton, last ? "Done" : "Next");
        StepText.Text = $"Step {step + 1} of {_steps.Length}";
        ((_steps[step] == StepAgents && ViewModel.CanConnectAll) ? ConnectAllButton : NextButton).Focus(FocusState.Programmatic);
    }

    private void OnNext(object sender, RoutedEventArgs e)
    {
        if (_step == _steps.Length - 1)
        {
            Close();
        }
        else
        {
            ShowStep(_step + 1);
        }
    }

    private void OnBack(object sender, RoutedEventArgs e) => ShowStep(Math.Max(0, _step - 1));

    private void OnSkip(object sender, RoutedEventArgs e) => Close();
}
