using Notch.App.Interop;
using Notch.App.Settings;
using Notch.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;

namespace Notch.App.Hosting;

/// <summary>
/// Opens the settings and first-run windows. There's one of each, made when you ask for it and dropped when you close
/// it, so they cost nothing while closed (we're watching idle memory). Each window gets its own
/// <see cref="SettingsViewModel"/>. UI thread only.
/// </summary>
public sealed partial class AppWindows(IServiceProvider services, DispatcherQueue dispatcher, ILogger<AppWindows> logger)
{
    private static readonly TimeSpan TrimDelay = TimeSpan.FromSeconds(2);

    private SettingsWindow? _settings;
    private FirstRunWindow? _firstRun;

    /// <param name="page">The page to open on, if you care (General, Appearance, Agents, About).</param>
    public void OpenSettings(string? page = null)
    {
        if (_settings is null)
        {
            _settings = new SettingsWindow(ActivatorUtilities.CreateInstance<SettingsViewModel>(services));
            _settings.Closed += (_, _) =>
            {
                _settings = null;
                LogClosed(logger, "settings");
                TrimSoon();
            };
            LogOpened(logger, "settings");
        }

        if (page is not null)
        {
            _settings.Navigate(page);
        }

        _settings.Activate();
    }

    public void ShowFirstRun()
    {
        if (_firstRun is null)
        {
            _firstRun = new FirstRunWindow(ActivatorUtilities.CreateInstance<SettingsViewModel>(services));
            _firstRun.Closed += (_, _) =>
            {
                _firstRun = null;
                LogClosed(logger, "first-run");
                TrimSoon();
            };
            LogOpened(logger, "first-run");
        }

        _firstRun.Activate();
    }

    /// <summary>
    /// A settings window drags in NavigationView, ColorPicker and friends. Once it closes, give those pages back (the
    /// same one-time trim we do after startup, see <see cref="MemoryTrim"/>). This isn't a polling timer.
    /// </summary>
    private void TrimSoon()
    {
        var timer = dispatcher.CreateTimer();
        timer.IsRepeating = false;
        timer.Interval = TrimDelay;
        timer.Tick += (_, _) =>
        {
            if (_settings is null && _firstRun is null)
            {
                MemoryTrim.TrimNow();
            }
        };
        timer.Start();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Opened the {Window} window")]
    private static partial void LogOpened(ILogger logger, string window);

    [LoggerMessage(Level = LogLevel.Information, Message = "Closed the {Window} window")]
    private static partial void LogClosed(ILogger logger, string window);
}
