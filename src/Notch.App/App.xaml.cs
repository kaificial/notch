using Notch.App.Hosting;
using Notch.App.Interop;
using Notch.App.ViewModels;
using Notch.Core.Manager;
using Notch.Core.Providers;
using Notch.Core.Settings;
using Notch.Media;
using Notch.Media.Windows;
using Notch.Agents;
using Notch.Agents.Adapters;
using Notch.Agents.Install;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Serilog;
using ILogger = Microsoft.Extensions.Logging.ILogger;

namespace Notch.App;

/// <summary>Where it all starts: builds the generic host (DI, logging), then opens the main window.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "App lives for the whole process and nothing disposes an Application; Quit() disposes _tray and the host.")]
public sealed partial class App : Application
{
    private IHost? _host;
    private NotchWindow? _window;
    private TrayIcon? _tray;
    private bool _quitting;

    public App()
    {
        Log.Logger = NotchLogging.CreateLogger();
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Fatal(e.ExceptionObject as Exception, "Unhandled exception (AppDomain)");
        TaskScheduler.UnobservedTaskException += (_, e) =>
            Log.Error(e.Exception, "Unobserved task exception");
        UnhandledException += (_, e) =>
            Log.Error(e.Exception, "Unhandled exception (XAML)");

        InitializeComponent();
    }

    /// <summary>The app's DI container. Only works after <see cref="OnLaunched"/>.</summary>
    public static IServiceProvider Services =>
        ((App)Current)._host?.Services ?? throw new InvalidOperationException("Host not started.");

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            // Settings go first, since they decide which providers start and where the window goes.
            var settings = await SettingsService.LoadAsync(
                new FileSettingsStorage(FileSettingsStorage.DefaultPath),
                TimeProvider.System,
                new Serilog.Extensions.Logging.SerilogLoggerFactory(Log.Logger).CreateLogger("Notch.Settings"));

            _host = BuildHost(settings);
            await _host.StartAsync();

            var services = _host.Services;
            var logger = services.GetRequiredService<ILogger<App>>();
            var providerCount = services.GetServices<IActivityProvider>().Count();
            LogStarted(logger, providerCount);

            FontResolver.Resolve(); // before any window loads its StaticResource fonts
            services.GetRequiredService<ThemeService>().Start();
            _window = services.GetRequiredService<NotchWindow>();
            _window.Closed += OnMainWindowClosed;
            _window.Start(); // shows itself only when there's something to show, and never activates (so it never steals focus)

            StartTray(services);
            await MirrorStartupTaskAsync(services);

            var launchedAtSignIn = StartupTaskService.LaunchedAtSignIn;
            if (!settings.Current.FirstRunCompleted && !launchedAtSignIn)
            {
                services.GetRequiredService<AppWindows>().ShowFirstRun();
            }
#if DEBUG
            // Handy for testing: `Notch.exe --open-settings[=Page]` opens the settings window at launch.
            if (Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith("--open-settings", StringComparison.Ordinal)) is { } open)
            {
                var page = open.Contains('=', StringComparison.Ordinal) ? open[(open.IndexOf('=', StringComparison.Ordinal) + 1)..] : null;
                services.GetRequiredService<AppWindows>().OpenSettings(page);
            }

#endif
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Startup failed");
            await Log.CloseAndFlushAsync();
            Exit();
        }
    }

    private void StartTray(IServiceProvider services)
    {
        var visibility = services.GetRequiredService<NotchVisibility>();
        var windows = services.GetRequiredService<AppWindows>();
        _tray = new TrayIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Notch.ico"), services.GetRequiredService<ILogger<TrayIcon>>())
        {
            IsHidden = () => visibility.IsHidden,
        };
        _tray.ToggleRequested += (_, _) => visibility.Toggle();
        _tray.HideForHourRequested += (_, _) => visibility.HideFor(TimeSpan.FromHours(1));
        _tray.SettingsRequested += (_, _) => windows.OpenSettings();
        _tray.QuitRequested += (_, _) => Quit();
        _tray.Show();
    }

    /// <summary>
    /// Windows owns launch-at-sign-in (Task Manager can switch it off), so keep our settings in step with it.
    /// </summary>
    private static async Task MirrorStartupTaskAsync(IServiceProvider services)
    {
        var state = await services.GetRequiredService<StartupTaskService>().GetStateAsync();
        if (state != StartupState.Unsupported)
        {
            services.GetRequiredService<SettingsService>().Update(s => s with { StartWithWindows = StartupTaskService.IsOn(state) });
        }
    }

    /// <summary>Tray → Quit: close every window (settings, first run, the notch) and exit.</summary>
    private void Quit()
    {
        _quitting = true;
        _window?.Close(); // OnMainWindowClosed saves settings, stops the host, then exits
    }

    private static IHost BuildHost(SettingsService settings)
    {
        // Start from empty. The default builder reads and watches appsettings.json files and adds loggers, and Notch
        // doesn't use any of that.
        var builder = Host.CreateEmptyApplicationBuilder(null);
        builder.Services.AddSerilog(dispose: false);
#if DEBUG
        builder.Logging.SetMinimumLevel(LogLevel.Debug); // Serilog decides what gets written, so don't throw Debug away before it gets there.
#endif

        // Core
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(NotchTimings.Default);
        builder.Services.AddSingleton<ProviderSupervisor>();
        // Settings. These go in before the supervisor starts, so anything switched off never starts at all.
        builder.Services.AddSingleton(settings);
        builder.Services.AddHostedService<SettingsApplier>();

        builder.Services.AddSingleton(sp => new ActivityManager(
            sp.GetRequiredService<ProviderSupervisor>().Events,
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<NotchTimings>(),
            sp.GetRequiredService<ILogger<ActivityManager>>()));
        builder.Services.AddSingleton<IActivityManager>(sp => sp.GetRequiredService<ActivityManager>());
        builder.Services.AddSingleton<INotchIntents>(sp => sp.GetRequiredService<ActivityManager>());

        builder.Services.AddSingleton<IActivityCommands>(sp => sp.GetRequiredService<ProviderSupervisor>());
        builder.Services.AddHostedService<ProviderSupervisorService>(); // after SettingsApplier (hosted services start in order)

        // Media controls: whatever Windows is playing, and the speakers' mute.
        builder.Services.AddSingleton<IMediaSession, WindowsMediaSession>();
        builder.Services.AddSingleton<ISystemMute, WindowsMute>();
        builder.Services.AddSingleton<MediaProvider>();
        builder.Services.AddSingleton<IActivityProvider>(sp => sp.GetRequiredService<MediaProvider>());

        // Agent sessions: one local hook server, one adapter per agent. We read settings on every hook, so toggles work
        // right away. Turning an agent on or off restarts the provider (SettingsApplier). Every agent runs the hook
        // shim that ships beside Notch.exe.
        builder.Services.AddSingleton<Func<AgentsSettings>>(sp =>
        {
            var service = sp.GetRequiredService<SettingsService>();
            return () => service.Current.Agents;
        });
        builder.Services.AddSingleton<IHookTokenStore, HookTokenStore>();
        var shim = Path.Combine(AppContext.BaseDirectory, ShimCommand.FileName);
        builder.Services.AddSingleton<IAgentAdapter>(sp =>
            new ClaudeAdapter(new ClaudeHookInstaller(ClaudeHookInstaller.DefaultClaudeDir, shim, sp.GetRequiredService<TimeProvider>())));
        builder.Services.AddSingleton<IAgentAdapter>(sp =>
            new CodexAdapter(new CodexHookInstaller(CodexHookInstaller.DefaultCodexHome, shim, sp.GetRequiredService<TimeProvider>())));
        builder.Services.AddSingleton<IAgentAdapter>(sp =>
            new GrokAdapter(new GrokHookInstaller(GrokHookInstaller.DefaultGrokDir, shim, sp.GetRequiredService<TimeProvider>())));
        builder.Services.AddSingleton(new ShimConfig(ShimConfig.DefaultPath));
        builder.Services.AddSingleton<ITerminalLocator, TerminalLocator>();
        builder.Services.AddSingleton<AgentProvider>();
        builder.Services.AddSingleton<IActivityProvider>(sp => sp.GetRequiredService<AgentProvider>());
        builder.Services.AddSingleton<IHookHelper>(new HookHelper(shim));
        builder.Services.AddSingleton<IAgentPrograms, AgentPrograms>();
        builder.Services.AddSingleton(sp => new AgentConnector(
            sp.GetRequiredService<AgentProvider>(),
            sp.GetRequiredService<IHookTokenStore>(),
            sp.GetRequiredService<SettingsService>(),
            sp.GetRequiredService<IHookHelper>(),
            sp.GetRequiredService<IAgentPrograms>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<AgentConnector>>(),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        builder.Services.AddHostedService<AgentConnectorService>();
#if DEBUG
        builder.Services.AddSingleton<Debug.FakeActivityMenu>();
#endif

        // UI (made on the UI thread in OnLaunched, so the dispatcher we grab here is the UI one)
        builder.Services.AddSingleton(DispatcherQueue.GetForCurrentThread());
        builder.Services.AddSingleton<NotchVisibility>();
        builder.Services.AddSingleton<HotkeyService>();
        builder.Services.AddSingleton<ThemeService>();
        builder.Services.AddSingleton<StartupTaskService>();
        // Updates (Velopack): checks a configured feed in the background and installs on quit.
        builder.Services.AddSingleton<UpdateService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<UpdateService>());
        builder.Services.AddSingleton<AppWindows>();
        builder.Services.AddSingleton<MediaViewModel>();
        builder.Services.AddSingleton<AgentSessionViewModel>();
        builder.Services.AddSingleton<AgentManagerViewModel>();
        builder.Services.AddSingleton<NotchViewModel>();
        builder.Services.AddSingleton<Views.NotchContentSelector>();
        builder.Services.AddSingleton<NotchWindow>();

        return builder.Build();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Notch started with {ProviderCount} providers")]
    private static partial void LogStarted(ILogger logger, int providerCount);

    private async void OnMainWindowClosed(object sender, WindowEventArgs args)
    {
        _tray?.Dispose();
        _tray = null;
        if (_host is not null)
        {
            await _host.Services.GetRequiredService<SettingsService>().FlushAsync();
            if (_quitting)
            {
                // A downloaded update goes in after we exit. We don't restart Notch for it (never in the middle of a
                // permission card).
                _host.Services.GetRequiredService<UpdateService>().ApplyOnExit();
            }

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await _host.StopAsync(cts.Token);
            _host.Dispose();
        }

        await Log.CloseAndFlushAsync();
        if (_quitting)
        {
            Exit(); // also closes the settings / first-run windows if they're open
        }
    }
}
