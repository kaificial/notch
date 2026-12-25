using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Notch.Agents;
using Notch.Agents.Adapters;
using Notch.App.Interop;
using Notch.Core.Agents;
using Notch.Core.Settings;

namespace Notch.App.ViewModels;

/// <summary>
/// One agent in Settings → Agents and in the first run: do its sessions show, how's its connection doing (in plain
/// words), Connect / Disconnect, and exactly what Connect adds. <see cref="AgentConnector"/> does the actual work. UI
/// thread only.
/// </summary>
public sealed partial class AgentCardViewModel : ObservableObject, IDisposable
{
    private readonly IAgentAdapter _adapter;
    private readonly AgentConnector _connector;
    private readonly SettingsService _settings;
    private readonly DispatcherQueue _dispatcher;
    private bool _loading;

    public AgentCardViewModel(IAgentAdapter adapter, AgentConnector connector, SettingsService settings, DispatcherQueue dispatcher)
    {
        _adapter = adapter;
        _connector = connector;
        _settings = settings;
        _dispatcher = dispatcher;
        Preview = adapter.Installer.Preview();
        _connector.Changed += OnConnectionChanged;
        Load(settings.Current);
    }

    public AgentVendor Vendor => _adapter.Vendor;

    public string Name => _adapter.DisplayName;

    public string ShowLabel => $"Show {Name} sessions";

    public string ConnectAutomationName => $"{ConnectLabel} {Name}";

    public string DisconnectAutomationName => $"Disconnect {Name}";

    public string PreviewAutomationName => $"Hooks Notch adds for {Name}";

    public string PreviewButtonAutomationName => $"Show the hooks Notch adds for {Name}";

    /// <summary>What Notch can do with this agent, and which file Connect edits.</summary>
    public string About => Vendor switch
    {
        AgentVendor.Codex => $"Sessions, subagents, permission cards and Stop. Connect edits {_adapter.Installer.ConfigPath} (backed up first).",
        AgentVendor.Grok => $"Sessions, subagents and Stop (Grok has no permission prompts for Notch to answer). Connect writes Notch's own file, {_adapter.Installer.ConfigPath}; Disconnect deletes it.",
        _ => $"Sessions, subagents, permission and question cards, and Stop. Connect edits {_adapter.Installer.ConfigPath} (backed up first).",
    };

    public string ConfigPath => _adapter.Installer.ConfigPath;

    /// <summary>The exact JSON that Connect adds.</summary>
    public string Preview { get; }

    [ObservableProperty]
    public partial bool Enabled { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectLabel), nameof(ConnectAutomationName), nameof(CanConnect), nameof(CanDisconnect), nameof(HasTrustStep), nameof(CopyTrustLabel))]
    public partial AgentConnection Connection { get; private set; } = new(AgentVendor.Claude, AgentConnectionState.NotInstalled, IsConnected: false);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConnect), nameof(CanDisconnect))]
    public partial bool Busy { get; private set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowPreview { get; private set; }

    public string ConnectLabel => Connection.State == AgentConnectionState.Attention ? "Try again" : "Connect";

    public bool CanConnect => !Busy && Connection.State is AgentConnectionState.Ready or AgentConnectionState.Attention;

    public bool CanDisconnect => !Busy && Connection.IsConnected;

    public bool HasTrustStep => Connection.State == AgentConnectionState.NeedsTrust;

    public string CopyTrustLabel => $"Copy {Connection.TrustCommand}";

    public void Load(NotchSettings s)
    {
        _loading = true;
        try
        {
            Enabled = s.Agents.For(Vendor).Enabled;
        }
        finally
        {
            _loading = false;
        }

        Refresh();
    }

    public void Dispose() => _connector.Changed -= OnConnectionChanged;

    /// <summary>How a connection is doing, in plain words. The manager uses this too when it's empty.</summary>
    public static string Describe(AgentConnection c, string name) => c.State switch
    {
        AgentConnectionState.Off => "Off.",
        AgentConnectionState.NotInstalled => "Not found on this PC. Notch offers to connect it once it's installed.",
        AgentConnectionState.Ready => "Found. Not connected yet.",
        AgentConnectionState.Waiting => $"Connected. Waiting for {name}'s next activity.",
        AgentConnectionState.NeedsTrust => $"One step left: type {c.TrustCommand} in {name} and trust Notch's hooks. {name} skips new hooks until you do.",
        AgentConnectionState.Attention => c.Problem ?? "Something is wrong with the connection.",
        _ => c.LastActivity is { } at
            ? string.Create(CultureInfo.CurrentCulture, $"Connected and working. Last activity {at.ToLocalTime():t}.")
            : "Connected and working.",
    };

    private void OnConnectionChanged(object? sender, EventArgs e) => _dispatcher.TryEnqueue(Refresh);

    private void Refresh()
    {
        Connection = _connector.Get(Vendor);
        StatusText = Describe(Connection, Name);
    }

    /// <summary>Connect or try again: back up the config, add our hooks, test the connection.</summary>
    [RelayCommand]
    private Task ConnectAsync() => Run(() => _connector.ConnectAsync([Vendor]));

    /// <summary>Takes out only Notch's entries.</summary>
    [RelayCommand]
    private Task DisconnectAsync() => Run(() => _connector.DisconnectAsync(Vendor));

    [RelayCommand]
    private void TogglePreview() => ShowPreview = !ShowPreview;

    [RelayCommand]
    private void CopyTrust()
    {
        if (Connection.TrustCommand is { } command)
        {
            ClipboardText.Set(command);
        }
    }

    private async Task Run(Func<Task> work)
    {
        Busy = true;
        try
        {
            await Task.Run(work);
        }
        finally
        {
            Busy = false;
            Refresh();
        }
    }

    partial void OnEnabledChanged(bool value)
    {
        if (!_loading)
        {
            _settings.Update(s => s with { Agents = s.Agents.With(Vendor, s.Agents.For(Vendor) with { Enabled = value }) });
        }
    }
}
