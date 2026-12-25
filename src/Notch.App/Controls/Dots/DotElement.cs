using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Notch.App.Controls.Dots;

/// <summary>
/// The base for the dot controls the compositor draws. It owns a <see cref="ContainerVisual"/> under the element,
/// rebuilds it when the size, theme or a property changes, and starts/stops animations when <see cref="DotMotion"/>
/// says so (nothing runs while it's unloaded, hidden or "Animation effects" is off). It's only there to look at, so
/// it's not a tab stop. The parent tells Narrator the state.
/// </summary>
public abstract partial class DotElement : Control
{
    private bool _loaded;
    private bool _rebuildQueued;
    private XamlRoot? _xamlRoot;
    private double _scale;

    protected DotElement()
    {
        IsTabStop = false;
        Root = ElementCompositionPreview.GetElementVisual(this).Compositor.CreateContainerVisual();
        ElementCompositionPreview.SetElementChildVisual(this, Root);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += (_, _) => Invalidate();
        ActualThemeChanged += (_, _) => Invalidate();
        RegisterPropertyChangedCallback(ForegroundProperty, (_, _) => Invalidate());
    }

    protected ContainerVisual Root { get; }

    protected Compositor Compositor => Root.Compositor;

    /// <summary>True while it's loaded, in a live window, with animations on.</summary>
    protected bool IsLive => _loaded && DotMotion.Instance.IsLive(XamlRoot);

    /// <summary>Rebuilds the visuals on the next tick (so a bunch of property changes only cost one rebuild).</summary>
    protected void Invalidate()
    {
        if (!_loaded || _rebuildQueued)
        {
            return;
        }

        _rebuildQueued = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            _rebuildQueued = false;
            if (_loaded)
            {
                Root.Size = new Vector2((float)ActualWidth, (float)ActualHeight);
                Rebuild();
                ApplyMotion();
            }
        });
    }

    /// <summary>Makes the visuals again for the current size and properties. Has to leave animations stopped.</summary>
    protected abstract void Rebuild();

    /// <summary>Starts animations if <see cref="IsLive"/>, otherwise stops them and shows the still version.</summary>
    protected abstract void ApplyMotion();

    /// <summary>The colour of a brush property, or a theme resource colour if the brush isn't a plain colour.</summary>
    protected Color ColorOf(Brush? brush, string fallbackBrushKey) =>
        brush is SolidColorBrush solid ? WithOpacity(solid.Color, solid.Opacity) : ResourceColor(fallbackBrushKey);

    /// <summary>The colour of a theme brush for whatever theme the element is in (contrast themes too).</summary>
    protected Color ResourceColor(string brushKey) =>
        DotResources.TryBrush(this, brushKey) is SolidColorBrush b ? WithOpacity(b.Color, b.Opacity) : Colors.White;

    protected static double Token(string key) => DotResources.Double(key);

    protected static Color WithOpacity(Color c, double opacity) =>
        opacity >= 1 ? c : Color.FromArgb((byte)Math.Round(c.A * Math.Clamp(opacity, 0, 1)), c.R, c.G, c.B);

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        DotMotion.Instance.Changed += OnMotionChanged;
        _xamlRoot = XamlRoot;
        if (_xamlRoot is not null)
        {
            _xamlRoot.Changed += OnXamlRootChanged; // DPI changed, so the surfaces need drawing again
            _scale = _xamlRoot.RasterizationScale;
        }

        Root.Size = new Vector2((float)ActualWidth, (float)ActualHeight);
        Rebuild();
        ApplyMotion();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _loaded = false;
        DotMotion.Instance.Changed -= OnMotionChanged;
        if (_xamlRoot is not null)
        {
            _xamlRoot.Changed -= OnXamlRootChanged;
            _xamlRoot = null;
        }

        ApplyMotion(); // IsLive is false now, so this stops everything
    }

    private void OnMotionChanged(object? sender, EventArgs e) => ApplyMotion();

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (sender.RasterizationScale != _scale)
        {
            _scale = sender.RasterizationScale;
            Invalidate();
        }
    }
}

/// <summary>Keeps colour brushes per compositor, so lots of shapes can share a few objects.</summary>
internal sealed class DotBrushes
{
    private static readonly ConditionalWeakTable<Compositor, DotBrushes> Cache = [];

    private readonly Compositor _compositor;
    private readonly Dictionary<Color, CompositionColorBrush> _colors = [];

    private DotBrushes(Compositor compositor) => _compositor = compositor;

    public static DotBrushes For(Compositor compositor) => Cache.GetValue(compositor, c => new DotBrushes(c));

    public CompositionColorBrush Color(Color color)
    {
        if (!_colors.TryGetValue(color, out var brush))
        {
            brush = _compositor.CreateColorBrush(color);
            _colors[color] = brush;
        }

        return brush;
    }
}

/// <summary>Looks up tokens for controls built in code-behind.</summary>
internal static class DotResources
{
    private static readonly Windows.UI.ViewManagement.AccessibilitySettings Accessibility = new();

    public static bool HighContrast => Accessibility.HighContrast;

    public static double Double(string key) =>
        Application.Current.Resources.TryGetValue(key, out var v) ? Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture) : 0;

    /// <summary>
    /// A theme brush for the element's theme. Looking in Application.Resources doesn't pick the HighContrast dictionary
    /// by itself, so we check the active theme dictionary first.
    /// </summary>
    public static Brush? TryBrush(FrameworkElement element, string key)
    {
        ArgumentNullException.ThrowIfNull(element);
        return TryBrush(key);
    }

    /// <inheritdoc cref="TryBrush(FrameworkElement, string)"/>
    public static Brush? TryBrush(string key)
    {
        var resources = Application.Current.Resources;
        var themeKey = HighContrast ? "HighContrast" : "Default";
        if (resources.ThemeDictionaries.TryGetValue(themeKey, out var dict) && dict is ResourceDictionary theme
            && theme.TryGetValue(key, out var themed) && themed is Brush themedBrush)
        {
            return themedBrush;
        }

        return resources.TryGetValue(key, out var value) ? value as Brush : null;
    }
}
