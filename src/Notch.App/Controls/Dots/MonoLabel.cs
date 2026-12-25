using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Notch.App.Controls.Dots;

/// <summary>How big a <see cref="MonoLabel"/> is: 10 or 11 px.</summary>
public enum MonoLabelSize
{
    Normal,
    Large,
}

/// <summary>What kind of text colour a <see cref="MonoLabel"/> line gets.</summary>
public enum MonoLabelRole
{
    Primary,
    Secondary,
    Tertiary,

    /// <summary>The control's <c>Foreground</c> (set it to a state colour).</summary>
    Accent,
}

/// <summary>
/// A tiny uppercase monospace label, letter-spacing 0.08 em, with an optional second line, <see cref="Status"/> (9 px,
/// tertiary). Narrator reads the text as it was written, not the shouty capitals.
/// </summary>
public sealed partial class MonoLabel : Control
{
    public static readonly DependencyProperty TextProperty = Register(nameof(Text), typeof(string), string.Empty);
    public static readonly DependencyProperty StatusProperty = Register(nameof(Status), typeof(string), string.Empty);
    public static readonly DependencyProperty SizeProperty = Register(nameof(Size), typeof(MonoLabelSize), MonoLabelSize.Normal);
    public static readonly DependencyProperty RoleProperty = Register(nameof(Role), typeof(MonoLabelRole), MonoLabelRole.Secondary);

    private TextBlock? _text;
    private TextBlock? _status;

    public MonoLabel()
    {
        // Template: the implicit MonoLabel style in Themes/Controls.xaml.
        IsTabStop = false;
        RegisterPropertyChangedCallback(ForegroundProperty, (_, _) => Update());
        ActualThemeChanged += (_, _) => Update();
    }

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    /// <summary>Optional second line (always 9 px).</summary>
    public string Status { get => (string)GetValue(StatusProperty); set => SetValue(StatusProperty, value); }

    public MonoLabelSize Size { get => (MonoLabelSize)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }

    public MonoLabelRole Role { get => (MonoLabelRole)GetValue(RoleProperty); set => SetValue(RoleProperty, value); }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _text = GetTemplateChild("PART_Text") as TextBlock;
        _status = GetTemplateChild("PART_Status") as TextBlock;
        Update();
    }

    private static DependencyProperty Register(string name, Type type, object defaultValue) =>
        DependencyProperty.Register(name, type, typeof(MonoLabel), new PropertyMetadata(defaultValue, (d, _) => ((MonoLabel)d).Update()));

    private void Update()
    {
        var name = string.IsNullOrEmpty(Status) ? Text : $"{Text}, {Status}";
        AutomationProperties.SetName(this, name);
        if (_text is null || _status is null)
        {
            return;
        }

        _text.Text = Text.ToUpperInvariant();
        _text.FontSize = DotResources.Double(Size == MonoLabelSize.Large ? "MonoFontSizeLarge" : "MonoFontSize");
        _text.Foreground = BrushFor(Role);
        _status.Text = Status.ToUpperInvariant();
        _status.Visibility = string.IsNullOrEmpty(Status) ? Visibility.Collapsed : Visibility.Visible;
        _status.Foreground = BrushFor(MonoLabelRole.Tertiary);
    }

    private Brush? BrushFor(MonoLabelRole role) => role switch
    {
        MonoLabelRole.Primary => DotResources.TryBrush(this, "TextPrimaryBrush"),
        MonoLabelRole.Tertiary => DotResources.TryBrush(this, "TextTertiaryBrush"),
        MonoLabelRole.Accent => Foreground,
        _ => DotResources.TryBrush(this, "TextSecondaryBrush"),
    };
}
