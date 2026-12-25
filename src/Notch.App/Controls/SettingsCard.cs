using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Notch.App.Controls;

/// <summary>
/// One settings row: a header and maybe a description on the left, the control (Content) on the right. It's only for
/// looks, so the control inside keeps its own <c>AutomationProperties.Name</c>. The template is in
/// Themes/Controls.xaml.
/// </summary>
public sealed partial class SettingsCard : ContentControl
{
    public static readonly DependencyProperty HeaderProperty =
        DependencyProperty.Register(nameof(Header), typeof(string), typeof(SettingsCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty DescriptionProperty =
        DependencyProperty.Register(nameof(Description), typeof(string), typeof(SettingsCard), new PropertyMetadata(null, OnDescriptionChanged));

    public static readonly DependencyProperty IsStackedProperty =
        DependencyProperty.Register(nameof(IsStacked), typeof(bool), typeof(SettingsCard), new PropertyMetadata(false, (d, _) => ((SettingsCard)d).UpdateLayoutMode()));

    public static readonly DependencyProperty DescriptionVisibilityProperty =
        DependencyProperty.Register(nameof(DescriptionVisibility), typeof(Visibility), typeof(SettingsCard), new PropertyMetadata(Visibility.Collapsed));

    public SettingsCard()
    {
        DefaultStyleKey = typeof(SettingsCard);
        IsTabStop = false;
    }

    public string Header
    {
        get => (string)GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    public string? Description
    {
        get => (string?)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    /// <summary>Gives the content its own row under the text (for wide controls like the hotkey editor).</summary>
    public bool IsStacked
    {
        get => (bool)GetValue(IsStackedProperty);
        set => SetValue(IsStackedProperty, value);
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        UpdateLayoutMode();
    }

    private void UpdateLayoutMode()
    {
        if (GetTemplateChild("PART_Content") is FrameworkElement content)
        {
            Grid.SetRow(content, IsStacked ? 1 : 0);
            Grid.SetColumn(content, IsStacked ? 0 : 1);
            Grid.SetColumnSpan(content, IsStacked ? 2 : 1);
            content.Margin = IsStacked ? (Thickness)Application.Current.Resources["SettingsStackedContentMargin"] : default;
        }
    }

    /// <summary>Collapsed if there's no description (set for you).</summary>
    public Visibility DescriptionVisibility
    {
        get => (Visibility)GetValue(DescriptionVisibilityProperty);
        private set => SetValue(DescriptionVisibilityProperty, value);
    }

    private static void OnDescriptionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((SettingsCard)d).DescriptionVisibility = string.IsNullOrEmpty(e.NewValue as string) ? Visibility.Collapsed : Visibility.Visible;
}
