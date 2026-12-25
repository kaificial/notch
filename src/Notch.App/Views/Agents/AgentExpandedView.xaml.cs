using System.ComponentModel;
using Notch.App.Controls;
using Notch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Notch.App.Views.Agents;

/// <summary>
/// The permission card or the question card. We build the command text here out of runs, so the risky parts can be
/// amber. On the keyboard (after the open hotkey focuses the notch), Enter presses the focused button (Allow first) and
/// Esc hands the card back to the terminal.
/// </summary>
public sealed partial class AgentExpandedView : UserControl, INotchContentView, IFocusableContentView
{
    public AgentExpandedView(AgentSessionViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        viewModel.PropertyChanged += OnViewModelChanged;
        BuildDetail();
        Bindings.Update();
    }

    public AgentSessionViewModel ViewModel { get; }

    /// <summary>Permission and question cards stay plain. Only a failed session gets the error wash.</summary>
    public static bool IsError(bool hasCard, bool failed) => !hasCard && failed;

    public static Brush AllowBrush(bool risky) => (Brush)Application.Current.Resources[risky ? "AmberBrush" : "AccentBrush"];

    public void SetShown(bool shown)
    {
    }

    public void FocusDefault()
    {
        if (ViewModel.HasPermission)
        {
            AllowButton.Focus(FocusState.Keyboard);
        }
        else if (ViewModel.HasQuestion && OptionsList.ContainerFromIndex(0) is Control first)
        {
            first.Focus(FocusState.Keyboard);
        }
    }

    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Key == VirtualKey.Escape && ViewModel.HasCard)
        {
            ViewModel.TerminalCommand.Execute(null);
            e.Handled = true;
        }

        base.OnKeyDown(e);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AgentSessionViewModel.PermissionDetail) or nameof(AgentSessionViewModel.Risks))
        {
            BuildDetail();
        }
    }

    /// <summary>The command as runs: plain text in the secondary colour, risky parts amber and semibold.</summary>
    private void BuildDetail()
    {
        var text = ViewModel.PermissionDetail;
        DetailText.Inlines.Clear();
        var amber = (Brush)Application.Current.Resources["AmberBrush"];
        var at = 0;
        foreach (var span in ViewModel.Risks.Where(s => s.Start >= 0 && s.Start + s.Length <= text.Length).OrderBy(s => s.Start))
        {
            if (span.Start < at)
            {
                continue;
            }

            if (span.Start > at)
            {
                DetailText.Inlines.Add(new Run { Text = text[at..span.Start] });
            }

            DetailText.Inlines.Add(new Run
            {
                Text = text.Substring(span.Start, span.Length),
                Foreground = amber,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            });
            at = span.Start + span.Length;
        }

        if (at < text.Length)
        {
            DetailText.Inlines.Add(new Run { Text = text[at..] });
        }
    }
}
