using System.Numerics;
using Notch.App.Controls.Dots;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;

namespace Notch.App.Controls;

/// <summary>One segment of a <see cref="SegmentedToolbar"/>.</summary>
/// <remarks>
/// This is a class with get-only properties and not a positional record, because the XAML type-info generator writes
/// setters for public properties and can't assign init-only ones.
/// </remarks>
public sealed class ToolbarSegment(string label, string glyph = "")
{
    public string Label { get; } = label;

    /// <summary>A Segoe Fluent Icons glyph, or empty for just text.</summary>
    public string Glyph { get; } = glyph;
}

/// <summary>
/// The expanded toolbar row: text-only segments in a Raised track (soft rectangle, 3 px inset). One lifted
/// soft-cornered rectangle (SegmentActive fill, 1 px highlight) marks the active segment. The compositor draws it and
/// it springs across when the selection changes, so segments don't each paint their own fill.
/// <see cref="TrailingContent"/> goes on the right (mono status line + gear). Segments are RadioButtons in one group:
/// Tab gets you in, arrow keys move between them, Space/Enter selects, and Narrator reads "radio button, n of m".
/// </summary>
public sealed partial class SegmentedToolbar : Control
{
    private FrameworkElement? _indicatorHost;
    private ShapeVisual? _indicator;
    private CompositionRoundedRectangleGeometry? _indicatorGeometry;
    private CompositionSpriteShape? _indicatorShape;
    private bool _indicatorPlaced;
    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(
        nameof(Segments), typeof(IList<ToolbarSegment>), typeof(SegmentedToolbar), new PropertyMetadata(null, (d, _) => ((SegmentedToolbar)d).BuildSegments()));

    public static readonly DependencyProperty SelectedIndexProperty = DependencyProperty.Register(
        nameof(SelectedIndex), typeof(int), typeof(SegmentedToolbar), new PropertyMetadata(0, (d, _) => ((SegmentedToolbar)d).SyncSelection()));

    public static readonly DependencyProperty TrailingContentProperty = DependencyProperty.Register(
        nameof(TrailingContent), typeof(object), typeof(SegmentedToolbar), new PropertyMetadata(null));

    private static int _groupCounter;
    private readonly string _group = $"SegmentedToolbar{Interlocked.Increment(ref _groupCounter)}";
    private readonly List<RadioButton> _buttons = [];
    private StackPanel? _panel;

    public SegmentedToolbar()
    {
        Style = (Style)Application.Current.Resources["SegmentedToolbarStyle"];
        IsTabStop = false;
        ActualThemeChanged += (_, _) => PaintIndicator();
        Unloaded += (_, _) => _indicatorPlaced = false; // reopening the panel puts it in place without a slide
    }

    /// <summary>The user picked a segment.</summary>
    public event EventHandler<int>? SelectionChanged;

    /// <summary>The segments.</summary>
    public IList<ToolbarSegment>? Segments
    {
        get => (IList<ToolbarSegment>?)GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    public int SelectedIndex
    {
        get => (int)GetValue(SelectedIndexProperty);
        set => SetValue(SelectedIndexProperty, value);
    }

    public object? TrailingContent
    {
        get => GetValue(TrailingContentProperty);
        set => SetValue(TrailingContentProperty, value);
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _panel = GetTemplateChild("PART_Segments") as StackPanel;
        if (_panel is not null)
        {
            _panel.XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled;
            _panel.TabFocusNavigation = KeyboardNavigationMode.Once;
            AutomationProperties.SetName(_panel, "Sections");
            _panel.SizeChanged += (_, _) => MoveIndicator(animate: false);
        }

        _indicatorHost = GetTemplateChild("PART_Indicator") as FrameworkElement;
        if (_indicatorHost is not null)
        {
            var compositor = ElementCompositionPreview.GetElementVisual(_indicatorHost).Compositor;
            _indicatorGeometry = compositor.CreateRoundedRectangleGeometry();
            _indicatorShape = compositor.CreateSpriteShape(_indicatorGeometry);
            _indicatorShape.StrokeThickness = 1;
            _indicator = compositor.CreateShapeVisual();
            _indicator.Shapes.Add(_indicatorShape);
            _indicator.Opacity = 0; // until we've placed it once
            ElementCompositionPreview.SetElementChildVisual(_indicatorHost, _indicator);
            _indicatorHost.SizeChanged += (_, _) => MoveIndicator(animate: false);
            PaintIndicator();
        }

        BuildSegments();
    }

    private void PaintIndicator()
    {
        if (_indicatorShape is null)
        {
            return;
        }

        var c = _indicatorShape.Compositor;
        _indicatorShape.FillBrush = c.CreateColorBrush(BrushColor("SegmentActiveBrush"));
        _indicatorShape.StrokeBrush = c.CreateColorBrush(BrushColor("SegmentActiveBorderBrush"));
    }

    private static Windows.UI.Color BrushColor(string key) =>
        DotResources.TryBrush(key) is Microsoft.UI.Xaml.Media.SolidColorBrush b ? b.Color : Microsoft.UI.Colors.Transparent;

    /// <summary>
    /// Puts the pill under the selected segment. With <paramref name="animate"/> (the selection changed) and animations
    /// on, it springs over. Otherwise (layout, first show, Animation effects off) it jumps.
    /// </summary>
    private void MoveIndicator(bool animate)
    {
        if (_indicator is null || _indicatorGeometry is null || _indicatorHost is null || _panel is null)
        {
            return;
        }

        var index = SelectedIndex;
        if (index < 0 || index >= _buttons.Count || _buttons[index].ActualWidth <= 0)
        {
            _indicator.Opacity = 0;
            return;
        }

        var button = _buttons[index];
        var origin = button.TransformToVisual(_indicatorHost).TransformPoint(default);
        _indicator.Size = new Vector2((float)_indicatorHost.ActualWidth, (float)_indicatorHost.ActualHeight);
        // Inset by half the 1 px stroke so it lands on whole pixels.
        var offset = new Vector2((float)origin.X + 0.5f, (float)origin.Y + 0.5f);
        var size = new Vector2((float)button.ActualWidth - 1, (float)button.ActualHeight - 1);
        var token = Application.Current.Resources.TryGetValue("SegmentRadius", out var r) && r is CornerRadius cr ? (float)cr.TopLeft : size.Y / 2;
        var radius = Math.Min(token, size.Y / 2);
        _indicatorGeometry.CornerRadius = new Vector2(radius, radius);

        if (animate && _indicatorPlaced && Motion.Enabled)
        {
            var c = _indicatorGeometry.Compositor;
            _indicatorGeometry.StartAnimation("Offset", Motion.SpringVector2(c, "SegmentSpringDampingRatio", "SegmentSpringPeriodMs", offset));
            _indicatorGeometry.StartAnimation("Size", Motion.SpringVector2(c, "SegmentSpringDampingRatio", "SegmentSpringPeriodMs", size));
        }
        else
        {
            _indicatorGeometry.StopAnimation("Offset");
            _indicatorGeometry.StopAnimation("Size");
            _indicatorGeometry.Offset = offset;
            _indicatorGeometry.Size = size;
        }

        _indicator.Opacity = 1;
        _indicatorPlaced = true;
    }

    private void BuildSegments()
    {
        if (_panel is null)
        {
            return;
        }

        foreach (var b in _buttons)
        {
            b.Checked -= OnChecked;
        }

        _panel.Children.Clear();
        _buttons.Clear();
        var style = (Style)Application.Current.Resources["SegmentRadioButtonStyle"];
        var segments = Segments ?? [];
        for (var i = 0; i < segments.Count; i++)
        {
            var s = segments[i];
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = DotResources.Double("Space1") + 2 };
            if (s.Glyph.Length > 0)
            {
                content.Children.Add(new FontIcon
                {
                    Glyph = s.Glyph,
                    FontFamily = (Microsoft.UI.Xaml.Media.FontFamily)Application.Current.Resources["NotchIconFontFamily"],
                    FontSize = DotResources.Double("SegmentIconSize"),
                });
            }

            content.Children.Add(new TextBlock { Text = s.Label, VerticalAlignment = VerticalAlignment.Center });
            var button = new RadioButton
            {
                Style = style,
                GroupName = _group,
                Tag = i,
                Content = content,
            };
            AutomationProperties.SetName(button, s.Label);
            AutomationProperties.SetPositionInSet(button, i + 1);
            AutomationProperties.SetSizeOfSet(button, segments.Count);
            button.Checked += OnChecked;
            button.SizeChanged += (_, _) => MoveIndicator(animate: false);
            _panel.Children.Add(button);
            _buttons.Add(button);
        }

        _indicatorPlaced = false;
        SyncSelection();
    }

    private void SyncSelection()
    {
        for (var i = 0; i < _buttons.Count; i++)
        {
            _buttons[i].IsChecked = i == SelectedIndex;
        }

        MoveIndicator(animate: true);
    }

    private void OnChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: int index } && index != SelectedIndex)
        {
            SelectedIndex = index;
            SelectionChanged?.Invoke(this, index);
        }
    }
}
