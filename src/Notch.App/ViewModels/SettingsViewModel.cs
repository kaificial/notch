using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Notch.App.Hosting;
using Notch.App.Interop;
using Notch.Core.Collections;
using Notch.Core.Layout;
using Notch.Core.Reactive;
using Notch.Core.Settings;
using Microsoft.UI.Dispatching;
using Windows.UI;

namespace Notch.App.ViewModels;

/// <summary>
/// Everything the settings window and the first run show. Each property reads from <see cref="SettingsService"/> and
/// writes back through it, and the service waits a moment before saving the file. Changes made elsewhere (a floating
/// drag, the startup setting) come back in through <see cref="SettingsService.Changes"/>. UI thread only.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly SettingsService _settings;
    private readonly StartupTaskService _startup;
    private readonly ThemeService _theme;
    private readonly AppWindows _windows;
    private readonly DispatcherQueue _dispatcher;
    private readonly IDisposable _subscription;
    private readonly UpdateService _updates;
    private bool _loading;

    public SettingsViewModel(
        SettingsService settings,
        HotkeyService hotkeys,
        StartupTaskService startup,
        ThemeService theme,
        AppWindows windows,
        Notch.Agents.AgentProvider agents,
        Notch.Agents.AgentConnector connector,
        UpdateService updates,
        DispatcherQueue dispatcher)
    {
        _updates = updates;
        _agents = agents;
        _connector = connector;
        _settings = settings;
        _startup = startup;
        _theme = theme;
        _windows = windows;
        _dispatcher = dispatcher;

        InitAgents();
        Load(settings.Current);
        OpenHotkey = new HotkeyEditorViewModel(
            hotkeys,
            NotchHotkey.Open,
            "Open the notch",
            "Opens the notch from any app while it is showing an activity.",
            settings.Current.Hotkey,
            NotchSettings.DefaultHotkey,
            text => Save(s => s with { Hotkey = text }));
        HideHotkey = new HotkeyEditorViewModel(
            hotkeys,
            NotchHotkey.Hide,
            "Hide for a moment",
            $"Hides the notch for {NotchVisibility.QuickHideLength.TotalSeconds:0} seconds in any app, so you can reach what's under it. Press it again to bring the notch back sooner. Right-clicking the notch hides it too.",
            settings.Current.HideHotkey,
            NotchSettings.DefaultHideHotkey,
            text => Save(s => s with { HideHotkey = text }));
        _subscription = settings.Changes.Subscribe(new DelegateObserver<SettingsChange>(c => _dispatcher.TryEnqueue(() => Load(c.New))));
        _ = RefreshStartupAsync();
        Version = updates.Version;
        _updates.StatusChanged += OnUpdateStatusChanged;
    }

    /// <summary>The window that owns our pickers (the settings window sets this).</summary>
    public nint OwnerHwnd { get; set; }

    // ---------------- General ----------------

    /// <summary>0 = docked, 1 = floating.</summary>
    [ObservableProperty]
    public partial int PlacementIndex { get; set; }

    /// <summary>
    /// The monitors the notch can stay on: the primary one, then each connected one (refreshed when the box opens).
    /// </summary>
    public ObservableCollection<MonitorChoice> MonitorChoices { get; } = [];

    /// <summary>Index into <see cref="MonitorChoices"/>.</summary>
    [ObservableProperty]
    public partial int MonitorIndex { get; set; } = -1;

    [ObservableProperty]
    public partial bool HideInFullscreen { get; set; }

    public ObservableCollection<ExcludedAppRow> ExcludedApps { get; } = [];

    /// <summary>The running apps we offer in the "Add" box (refreshed when the box opens).</summary>
    public ObservableCollection<string> RunningAppChoices { get; } = [];

    [ObservableProperty]
    public partial string ExcludedAppInput { get; set; } = string.Empty;

    /// <summary>"Open the notch".</summary>
    public HotkeyEditorViewModel OpenHotkey { get; }

    /// <summary>"Hide for a moment".</summary>
    public HotkeyEditorViewModel HideHotkey { get; }

    // Start with Windows
    [ObservableProperty]
    public partial bool StartWithWindows { get; set; }

    [ObservableProperty]
    public partial bool CanChangeStartup { get; set; }

    [ObservableProperty]
    public partial string? StartupMessage { get; set; }

    // ---------------- Appearance ----------------

    /// <summary>0 = hardware, 1 = acrylic.</summary>
    [ObservableProperty]
    public partial int StyleIndex { get; set; }

    [ObservableProperty]
    public partial bool UseSystemAccent { get; set; }

    [ObservableProperty]
    public partial Color CustomAccent { get; set; }

    /// <summary>"Keep Claude on the notch".</summary>
    [ObservableProperty]
    public partial bool ShowMascot { get; set; }

    // ---------------- About ----------------

    public string Version { get; }

    /// <summary>The update line on the About page: "Up to date", "Restart to update", …</summary>
    public string UpdateText => _updates.Status switch
    {
        UpdateStatus.UpToDate => "Up to date",
        UpdateStatus.Checking => "Checking for updates…",
        UpdateStatus.Downloading => "Downloading an update…",
        UpdateStatus.ReadyToRestart => "Restart to update",
        UpdateStatus.Failed => "Couldn't check for updates. Notch tries again later.",
        UpdateStatus.NotInstalled => "Updates come with the installed app",
        _ => "Updates are off in this build",
    };

    private void OnUpdateStatusChanged(object? sender, EventArgs e) =>
        _dispatcher.TryEnqueue(() => OnPropertyChanged(nameof(UpdateText)));

    public string LogsFolder => NotchLogging.LogDirectory;

    public string SettingsFile => FileSettingsStorage.DefaultPath;

    public bool SettingsReadOnly => _settings.IsReadOnly;

    public string Licenses { get; } = ReadLicenses();

    // ---------------- Load ----------------

    private void Load(NotchSettings s)
    {
        _loading = true;
        try
        {
            PlacementIndex = s.Placement.Mode == PlacementMode.Floating ? 1 : 0;
            SelectMonitor(s.Placement.Monitor);
            HideInFullscreen = s.HideInFullscreen;
            if (!ExcludedApps.Select(r => r.Exe).SequenceEqual(s.ExcludedApps))
            {
                ExcludedApps.Clear();
                foreach (var app in s.ExcludedApps)
                {
                    ExcludedApps.Add(new ExcludedAppRow(app));
                }
            }

            StartWithWindows = s.StartWithWindows;
            StyleIndex = s.Theme.Style == PillStyle.Acrylic ? 1 : 0;
            UseSystemAccent = s.Theme.UsesSystemAccent;
            ShowMascot = s.Theme.ShowMascot;
            CustomAccent = SettingsSerializer.TryParseColor(s.Theme.Accent, out var rgb)
                ? Color.FromArgb(255, rgb.R, rgb.G, rgb.B)
                : _theme.SystemAccent;

            LoadAgents(s);
        }
        finally
        {
            _loading = false;
        }
    }

    private void Save(Func<NotchSettings, NotchSettings> change)
    {
        if (!_loading)
        {
            _settings.Update(change);
        }
    }

    private void SaveAgents(Func<AgentsSettings, AgentsSettings> change) =>
        Save(s => s with { Agents = change(s.Agents) });

    // ---------------- Writes ----------------

    partial void OnPlacementIndexChanged(int value) =>
        Save(s => s with { Placement = s.Placement with { Mode = value == 1 ? PlacementMode.Floating : PlacementMode.Docked } });

    partial void OnMonitorIndexChanged(int value)
    {
        if (value >= 0 && value < MonitorChoices.Count) // -1 while we swap the box's items
        {
            var id = MonitorChoices[value].Id;
            Save(s => s with { Placement = s.Placement with { Monitor = id } });
        }
    }

    partial void OnHideInFullscreenChanged(bool value) => Save(s => s with { HideInFullscreen = value });

    partial void OnStyleIndexChanged(int value) =>
        Save(s => s with { Theme = s.Theme with { Style = value == 1 ? PillStyle.Acrylic : PillStyle.Hardware } });

    partial void OnUseSystemAccentChanged(bool value) =>
        Save(s => s with { Theme = s.Theme with { Accent = value ? ThemeSettings.SystemAccent : ToHex(CustomAccent) } });

    partial void OnShowMascotChanged(bool value) => Save(s => s with { Theme = s.Theme with { ShowMascot = value } });

    partial void OnCustomAccentChanged(Color value)
    {
        if (!UseSystemAccent)
        {
            Save(s => s with { Theme = s.Theme with { Accent = ToHex(value) } });
        }
    }

    // ---------------- Monitor ----------------

    /// <summary>Lists the connected monitors again and keeps the chosen one selected.</summary>
    [RelayCommand]
    private void RefreshMonitors()
    {
        var names = MonitorPlacement.Names();
        var monitors = MonitorPlacement.All();
        var labels = MonitorLabels.For([.. monitors.Select(m => (names.GetValueOrDefault(m.Id) ?? "Display", m.Bounds))]);
        List<MonitorChoice> choices =
        [
            new(PlacementSettings.PrimaryMonitor, "Main display"),
            .. monitors.Select((m, i) => new MonitorChoice(m.Id, labels[i])),
        ];
        var chosen = _settings.Current.Placement.Monitor;
        if (!choices.Any(c => c.Is(chosen)))
        {
            choices.Add(new MonitorChoice(chosen, NotConnected));
        }

        if (choices.SequenceEqual(MonitorChoices))
        {
            return;
        }

        var wasLoading = _loading;
        _loading = true;
        try
        {
            MonitorChoices.Clear();
            foreach (var choice in choices)
            {
                MonitorChoices.Add(choice);
            }

            MonitorIndex = -1;
            SelectMonitor(chosen);
        }
        finally
        {
            _loading = wasLoading;
        }
    }

    private const string NotConnected = "Chosen display (not connected)";

    private void SelectMonitor(string id)
    {
        for (var i = 0; i < MonitorChoices.Count; i++)
        {
            if (MonitorChoices[i].Is(id))
            {
                MonitorIndex = i;
                return;
            }
        }

        RefreshMonitors(); // first load, or someone plugged in a monitor since. The chosen one is always on the list
    }

    // ---------------- Excluded apps ----------------

    [RelayCommand]
    private void RefreshRunningApps()
    {
        RunningAppChoices.Clear();
        foreach (var app in RunningApps.WithWindows().Where(a => !ExcludedApps.Any(r => string.Equals(r.Exe, a, StringComparison.OrdinalIgnoreCase))))
        {
            RunningAppChoices.Add(app);
        }
    }

    [RelayCommand]
    private void AddExcludedApp()
    {
        if (SettingsSerializer.NormalizeExeName(ExcludedAppInput) is not { } exe)
        {
            return;
        }

        AddExe(exe);
        ExcludedAppInput = string.Empty;
    }

    [RelayCommand]
    private async Task BrowseExcludedAppAsync()
    {
        if (await ExePicker.PickAsync(OwnerHwnd) is { } exe)
        {
            AddExe(exe);
        }
    }

    [RelayCommand]
    private void RemoveExcludedApp(string exe) =>
        Save(s => s with { ExcludedApps = new EquatableList<string>(s.ExcludedApps.Where(a => !string.Equals(a, exe, StringComparison.OrdinalIgnoreCase))) });

    private void AddExe(string exe) => Save(s => s.ExcludedApps.Contains(exe, StringComparer.OrdinalIgnoreCase)
        ? s
        : s with { ExcludedApps = new EquatableList<string>(s.ExcludedApps.Append(exe)) });

    // ---------------- Start with Windows ----------------

    partial void OnStartWithWindowsChanged(bool value)
    {
        if (!_loading)
        {
            _ = SetStartupAsync(value);
        }
    }

    private async Task RefreshStartupAsync()
    {
        var state = await _startup.GetStateAsync();
        ShowStartup(state);
    }

    private async Task SetStartupAsync(bool enabled)
    {
        var state = await _startup.SetEnabledAsync(enabled);
        Save(s => s with { StartWithWindows = StartupTaskService.IsOn(state) });
        ShowStartup(state);
    }

    private void ShowStartup(StartupState state)
    {
        CanChangeStartup = state != StartupState.Unsupported;
        StartupMessage = state switch
        {
            StartupState.Unsupported => "Windows didn't let Notch change its startup entry.",
            StartupState.DisabledByUser => "Turned off in Task Manager. Turn Notch back on in Task Manager → Startup apps.",
            _ => null,
        };

        if (state != StartupState.Unsupported)
        {
            _loading = true;
            StartWithWindows = StartupTaskService.IsOn(state);
            _loading = false;
        }
    }

    // ---------------- About ----------------

    [RelayCommand]
    private void OpenLogsFolder()
    {
        Directory.CreateDirectory(LogsFolder);
        OpenFolder(LogsFolder);
    }

    [RelayCommand]
    private void OpenSettingsFolder()
    {
        var folder = Path.GetDirectoryName(SettingsFile)!;
        Directory.CreateDirectory(folder);
        OpenFolder(folder);
    }

    [RelayCommand]
    private void ShowWelcomeAgain()
    {
        Save(s => s with { FirstRunCompleted = false });
        _windows.ShowFirstRun();
    }

    /// <summary>The first run calls this when it's finished or skipped.</summary>
    public void CompleteFirstRun() => _settings.Update(s => s with { FirstRunCompleted = true });

    // ---------------- Helpers ----------------

    private static void OpenFolder(string folder) =>
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();

    private static string ToHex(Color c) => string.Create(CultureInfo.InvariantCulture, $"#{c.R:X2}{c.G:X2}{c.B:X2}");

    private static string ReadLicenses()
    {
        try
        {
            return File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ThirdPartyNotices.txt"));
        }
        catch (IOException)
        {
            return "Third-party notices are missing from this build.";
        }
    }

    public void Dispose()
    {
        OpenHotkey.Dispose();
        HideHotkey.Dispose();
        _updates.StatusChanged -= OnUpdateStatusChanged;
        DisposeAgents();
        _subscription.Dispose();
    }
}

/// <summary>One entry in the Monitor box.</summary>
/// <param name="Id">What <c>placement.monitor</c> gets set to.</param>
public sealed record MonitorChoice(string Id, string Label)
{
    public bool Is(string id) => string.Equals(Id, id, StringComparison.OrdinalIgnoreCase);

    public override string ToString() => Label; // what the box and Narrator show
}

/// <summary>One excluded app in the settings list.</summary>
public sealed record ExcludedAppRow(string Exe)
{
    public string RemoveLabel => $"Remove {Exe}";
}
