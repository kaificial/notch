using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Notch.Agents;
using Notch.Core.Settings;

namespace Notch.App.ViewModels;

/// <summary>
/// Settings → Agents and the first run: one Connect all for every agent on this PC, an <see cref="AgentCardViewModel"/>
/// per agent, and the approve / answer switches they share.
/// </summary>
public sealed partial class SettingsViewModel
{
    private readonly AgentProvider _agents;
    private readonly AgentConnector _connector;

    /// <summary>Claude Code, Codex, Grok, in that order.</summary>
    public IReadOnlyList<AgentCardViewModel> Agents { get; private set; } = [];

    [ObservableProperty]
    public partial bool AgentsApprove { get; set; }

    [ObservableProperty]
    public partial bool AgentsAnswer { get; set; }

    /// <summary>There's an installed agent left to connect (or one that needs another try).</summary>
    [ObservableProperty]
    public partial bool CanConnectAll { get; private set; }

    [ObservableProperty]
    public partial bool ConnectingAll { get; private set; }

    /// <summary>What Connect all is going to do, or why there's nothing to do.</summary>
    [ObservableProperty]
    public partial string ConnectAllText { get; private set; } = string.Empty;

    [RelayCommand]
    private async Task ConnectAllAsync()
    {
        ConnectingAll = true;
        RefreshConnectAll();
        try
        {
            await Task.Run(() => _connector.ConnectAllAsync());
        }
        finally
        {
            ConnectingAll = false;
            RefreshConnectAll();
        }
    }

    private void InitAgents()
    {
        Agents = [.. _agents.Adapters.OrderBy(a => a.Vendor).Select(a => new AgentCardViewModel(a, _connector, _settings, _dispatcher))];
        _connector.Changed += OnConnectorChanged;
        _ = Task.Run(() => _connector.RefreshAsync()); // someone may have installed an agent since launch
    }

    private void OnConnectorChanged(object? sender, EventArgs e) => _dispatcher.TryEnqueue(RefreshConnectAll);

    private void RefreshConnectAll()
    {
        var all = _connector.All;
        var todo = all.Where(c => c.State is AgentConnectionState.Ready or AgentConnectionState.Attention).ToList();
        CanConnectAll = !ConnectingAll && todo.Count > 0;
        ConnectAllText = ConnectingAll ? "Connecting…"
            : todo.Count > 0 ? "Adds Notch's hooks to " + string.Join(" and ", todo.Select(c => Agents.First(a => a.Vendor == c.Vendor)).Select(a => $"{a.Name} ({a.ConfigPath})")) + ". Each file is backed up first."
            : all.Any(c => c.IsConnected) ? "Every agent found on this PC is connected."
            : "No agents found yet. Install Claude Code, Codex or Grok Build and Notch will offer to connect it.";
    }

    private void LoadAgents(NotchSettings s)
    {
        var a = s.Agents;
        AgentsApprove = a.ApproveFromNotch;
        AgentsAnswer = a.AnswerFromNotch;
        foreach (var card in Agents)
        {
            card.Load(s);
        }

        RefreshConnectAll();
    }

    private void DisposeAgents()
    {
        _connector.Changed -= OnConnectorChanged;
        foreach (var card in Agents)
        {
            card.Dispose();
        }
    }

    partial void OnAgentsApproveChanged(bool value) => SaveAgents(a => a with { ApproveFromNotch = value });

    partial void OnAgentsAnswerChanged(bool value) => SaveAgents(a => a with { AnswerFromNotch = value });

}
