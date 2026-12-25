using Notch.Core.Dots;
using Notch.Core.Reactive;
using Notch.Core.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Notch.App.Hosting;

/// <summary>
/// Puts the <c>theme</c> settings to work. The accent (blue by default, a custom color, or the system
/// <c>AccentLight2</c>, which we follow when it changes) goes into the shared <c>AccentBrush</c>, so every view updates
/// in place. The pill fill depends on the style. Contrast themes keep their system colors.
/// </summary>
/// <remarks>
/// TODO: "Acrylic" is just a see-through fill with no backdrop blur, and it stays dark in the light system theme (every
/// pill view is designed for a dark surface). A real blurred backdrop needs a host-backdrop brush on a transparent
/// window, and nobody has checked that on WinUI 3 yet. Pill views for the light theme would be a design change.
/// </remarks>
public sealed partial class ThemeService : IDisposable
{
    private readonly SettingsService _settings;
    private readonly DispatcherQueue _dispatcher;
    private readonly ILogger _logger;
    private readonly UISettings _ui = new();
    private readonly AccessibilitySettings _accessibility = new();
    private IDisposable? _subscription;

    public ThemeService(SettingsService settings, DispatcherQueue dispatcher, ILogger<ThemeService> logger)
    {
        _settings = settings;
        _dispatcher = dispatcher;
        _logger = logger;
    }

    /// <summary>The accent or pill fill changed. Always on the UI thread.</summary>
    public event EventHandler? Changed;

    public Color PillColor { get; private set; }

    public Color AccentColor { get; private set; }

    /// <summary>Applies the current settings and starts following changes. Call it on the UI thread.</summary>
    public void Start()
    {
        Apply();
        _ui.ColorValuesChanged += OnSystemColorsChanged; // this gets raised on a background thread
        _subscription = _settings.Changes.Subscribe(new DelegateObserver<SettingsChange>(c =>
        {
            if (!c.Old.Theme.Equals(c.New.Theme))
            {
                _dispatcher.TryEnqueue(Apply);
            }
        }));
    }

    /// <summary>The current system accent (for the "System" preview on the settings page).</summary>
    public Color SystemAccent => _ui.GetColorValue(UIColorType.AccentLight2);

    private void OnSystemColorsChanged(UISettings sender, object args) => _dispatcher.TryEnqueue(Apply);

    private void Apply()
    {
        var theme = _settings.Current.Theme;
        AccentColor = theme.UsesSystemAccent || !SettingsSerializer.TryParseColor(theme.Accent, out var rgb)
            ? SystemAccentOrFallback()
            : Color.FromArgb(255, rgb.R, rgb.G, rgb.B);

        var hardware = (Color)Application.Current.Resources["PillBackgroundColor"];
        PillColor = theme.Style == PillStyle.Acrylic ? (Color)Application.Current.Resources["PillAcrylicColor"] : hardware;
        if (_accessibility.HighContrast)
        {
            PillColor = _ui.UIElementColor(UIElementType.Window);
        }

        // Change the shared brush itself, so everything bound to it updates. The HighContrast dictionary keeps its
        // system color.
        if (Application.Current.Resources.ThemeDictionaries.TryGetValue("Default", out var dict)
            && dict is ResourceDictionary defaults
            && defaults.TryGetValue("AccentBrush", out var brush)
            && brush is SolidColorBrush accentBrush)
        {
            accentBrush.Color = AccentColor;
            ApplyAccentTints(defaults);
        }

        LogApplied(_logger, theme.Style, theme.Accent);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The primary button's fill and edge, worked out from the accent.</summary>
    private void ApplyAccentTints(ResourceDictionary defaults)
    {
        var card = Rgb((Color)Application.Current.Resources["CardTopColor"]);
        var text = Rgb((Color)Application.Current.Resources["TextPrimaryColor"]);
        var accent = Rgb(AccentColor);
        if (defaults.TryGetValue("AccentDeepBrush", out var d) && d is SolidColorBrush deep)
        {
            deep.Color = ToColor(AccentTint.Deep(accent, card, text));
        }

        if (defaults.TryGetValue("AccentEdgeBrush", out var e) && e is SolidColorBrush edge)
        {
            edge.Color = ToColor(AccentTint.Mix(accent, card, 0.7));
        }

        static (byte R, byte G, byte B) Rgb(Color c) => (c.R, c.G, c.B);
        static Color ToColor((byte R, byte G, byte B) c) => Color.FromArgb(255, c.R, c.G, c.B);
    }

    private Color SystemAccentOrFallback()
    {
        var accent = _ui.GetColorValue(UIColorType.AccentLight2);
        return accent.A == 0 ? (Color)Application.Current.Resources["AccentFallbackColor"] : accent;
    }

    public void Dispose()
    {
        _ui.ColorValuesChanged -= OnSystemColorsChanged;
        _subscription?.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Theme applied: style={Style} accent={Accent}")]
    private static partial void LogApplied(ILogger logger, PillStyle style, string accent);
}
