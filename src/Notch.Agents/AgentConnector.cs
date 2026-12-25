using System.Text.Json;
using Microsoft.Extensions.Logging;
using Notch.Agents.Adapters;
using Notch.Agents.Install;
using Notch.Core.Agents;
using Notch.Core.Settings;

namespace Notch.Agents;

/// <summary>How one agent's connection is doing.</summary>
public enum AgentConnectionState
{
    /// <summary>The user switched this agent off.</summary>
    Off,

    /// <summary>We couldn't find a config folder or a program.</summary>
    NotInstalled,

    /// <summary>Found it, just not connected yet.</summary>
    Ready,

    /// <summary>Hooks are in and tested, but we haven't heard from the agent yet.</summary>
    Waiting,

    /// <summary>Like <see cref="Waiting"/>, but the agent won't run the hooks until the user trusts them.</summary>
    NeedsTrust,

    /// <summary>We've had a real event, so it works.</summary>
    Working,

    /// <summary>Something's wrong, and <see cref="AgentConnection.Problem"/> says what.</summary>
    Attention,
}

/// <summary>One agent's connection, for the settings card, the first run and the manager.</summary>
/// <param name="IsConnected">Are Notch's hooks in the agent's config?</param>
/// <param name="LastActivity">When we last heard from it, since Notch started.</param>
/// <param name="Problem">What went wrong in plain words, for <see cref="AgentConnectionState.Attention"/>.</param>
/// <param name="TrustCommand">What to type in the agent, for <see cref="AgentConnectionState.NeedsTrust"/>.</param>
public sealed record AgentConnection(
    AgentVendor Vendor,
    AgentConnectionState State,
    bool IsConnected,
    DateTimeOffset? LastActivity = null,
    string? Problem = null,
    string? TrustCommand = null);

/// <summary>
/// Hooks agents up to Notch and keeps them that way. It finds the installed agents, writes their hooks (only once the
/// user clicks Connect), tests the hook shim, fixes hooks that went stale, and says how each agent is doing. If one
/// agent fails, the others don't care. All edits go through that agent's <see cref="IHookInstaller"/>.
/// </summary>
public sealed partial class AgentConnector : IAsyncDisposable
{
    public static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// If only <see cref="AgentConnection.LastActivity"/> moved, don't raise <see cref="Changed"/> more often than
    /// this.
    /// </summary>
    private static readonly TimeSpan ActivityNotice = TimeSpan.FromMinutes(1);

    private readonly AgentProvider _provider;
    private readonly IHookTokenStore _tokens;
    private readonly SettingsService _settings;
    private readonly IHookHelper _helper;
    private readonly IAgentPrograms _programs;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly string? _watchFolder;
    private readonly Dictionary<AgentVendor, IAgentAdapter> _adapters;
    private readonly SemaphoreSlim _serial = new(1, 1);
    private readonly Lock _gate = new();
    private readonly Dictionary<AgentVendor, string> _problems = [];
    private readonly Dictionary<AgentVendor, DateTimeOffset> _lastActivity = [];
    private readonly Dictionary<AgentVendor, DateTimeOffset> _noticed = [];
    private readonly HashSet<AgentVendor> _present = [];
    private FileSystemWatcher? _watcher;

    /// <param name="watchFolder">
    /// Where new agents' config folders show up (the user profile), or null to not watch.
    /// </param>
    public AgentConnector(
        AgentProvider provider,
        IHookTokenStore tokens,
        SettingsService settings,
        IHookHelper helper,
        IAgentPrograms programs,
        TimeProvider time,
        ILogger<AgentConnector> logger,
        string? watchFolder)
    {
        _provider = provider;
        _tokens = tokens;
        _settings = settings;
        _helper = helper;
        _programs = programs;
        _time = time;
        _logger = logger;
        _watchFolder = watchFolder;
        _adapters = provider.Adapters.ToDictionary(a => a.Vendor);
        _provider.HookReceived += OnHookReceived;
        _provider.StatusChanged += OnProviderStatusChanged;
    }

    /// <summary>An agent's <see cref="AgentConnection"/> may have changed. Can come from any thread.</summary>
    public event EventHandler? Changed;

    /// <summary>Every agent, in the order the UI lists them.</summary>
    public IReadOnlyList<AgentConnection> All => [.. _adapters.Keys.Order().Select(Get)];

    /// <summary>
    /// Agents that turned up after the user connected another one, and that they haven't connected or turned down.
    /// Worth offering.
    /// </summary>
    public IReadOnlyList<AgentConnection> Offers
    {
        get
        {
            var agents = _settings.Current.Agents;
            var all = All;
            return all.Any(c => c.IsConnected)
                ? [.. all.Where(c => c.State == AgentConnectionState.Ready && !agents.For(c.Vendor).OfferDismissed)]
                : [];
        }
    }

    public AgentConnection Get(AgentVendor vendor)
    {
        var settings = _settings.Current.Agents.For(vendor);
        lock (_gate)
        {
            DateTimeOffset? last = _lastActivity.TryGetValue(vendor, out var at) ? at : null;
            var problem = _problems.GetValueOrDefault(vendor);
            if (!settings.Enabled)
            {
                return new(vendor, AgentConnectionState.Off, settings.Connected);
            }

            if (settings.Connected && problem is null && _provider.Status == HookServerStatus.PortBusy)
            {
                problem = "Notch couldn't open a local connection on this PC. Restart Notch to try again.";
            }

            if (problem is not null)
            {
                return new(vendor, AgentConnectionState.Attention, settings.Connected, last, problem);
            }

            if (!settings.Connected)
            {
                return new(vendor, _present.Contains(vendor) ? AgentConnectionState.Ready : AgentConnectionState.NotInstalled, false);
            }

            if (settings.Confirmed || last is not null)
            {
                return new(vendor, AgentConnectionState.Working, true, last);
            }

            return _adapters[vendor].Installer.TrustCommand is { } trust
                ? new(vendor, AgentConnectionState.NeedsTrust, true, TrustCommand: trust)
                : new(vendor, AgentConnectionState.Waiting, true);
        }
    }

    /// <summary>
    /// At launch: finds the agents and checks the hooks of each one the user connected. Stale hooks (older Notch, or
    /// Notch moved) get rewritten. If the user deleted the hooks by hand they stay deleted, and the agent shows as not
    /// connected.
    /// </summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        await _serial.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Detect();
            StartWatching();
            foreach (var vendor in Connected())
            {
                Attempt(vendor, installer =>
                {
                    if (!installer.HasAnyOfOurs())
                    {
                        LogRemovedByHand(_logger, vendor);
                        Save(vendor, v => v with { Connected = false, Confirmed = false });
                    }
                });
            }

            var connected = Connected();
            if (connected.Count > 0 && await PrepareAsync(connected, ct).ConfigureAwait(false))
            {
                foreach (var vendor in connected)
                {
                    Attempt(vendor, installer => WriteHooks(vendor, installer));
                }
            }

            await StopIfUnusedAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _serial.Release();
        }

        RaiseChanged();
    }

    /// <summary>Connects every agent that's installed and switched on.</summary>
    public async Task ConnectAllAsync(CancellationToken ct = default)
    {
        await RefreshAsync(ct).ConfigureAwait(false);
        await ConnectAsync([.. All.Where(c => c.State is not (AgentConnectionState.Off or AgentConnectionState.NotInstalled)).Select(c => c.Vendor)], ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The user clicked Connect, so hook these agents up. We test the shim first, then back up each config and write
    /// Notch's hooks. If the shim doesn't work, we don't touch any config. If one agent fails, that becomes its
    /// <see cref="AgentConnection.Problem"/> and the rest carry on.
    /// </summary>
    public async Task ConnectAsync(IReadOnlyCollection<AgentVendor> vendors, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(vendors);
        await _serial.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (vendors.Count > 0 && await PrepareAsync(vendors, ct).ConfigureAwait(false))
            {
                foreach (var vendor in vendors)
                {
                    Attempt(vendor, installer =>
                    {
                        WriteHooks(vendor, installer);
                        Save(vendor, v => v with { Connected = true });
                        LogConnected(_logger, vendor);
                    });
                }
            }

            await StopIfUnusedAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _serial.Release();
        }

        RaiseChanged();
    }

    /// <summary>
    /// Disconnects one agent: takes out only Notch's hooks and ends its sessions. If that was the last one, the token
    /// leaves the environment and we stop listening too.
    /// </summary>
    public async Task DisconnectAsync(AgentVendor vendor, CancellationToken ct = default)
    {
        await _serial.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Attempt(vendor, installer => installer.Uninstall()))
            {
                Save(vendor, v => v with { Connected = false, Confirmed = false });
                lock (_gate)
                {
                    _lastActivity.Remove(vendor);
                }

                _provider.EndSessions(vendor);
                LogDisconnected(_logger, vendor);
                await StopIfUnusedAsync(ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _serial.Release();
        }

        RaiseChanged();
    }

    /// <summary>Looks for installed agents again (the user opened Settings).</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        await _serial.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Detect();
        }
        finally
        {
            _serial.Release();
        }

        RaiseChanged();
    }

    /// <summary>The user said no thanks, so don't ask again.</summary>
    public void DismissOffer(AgentVendor vendor)
    {
        Save(vendor, v => v with { OfferDismissed = true });
        RaiseChanged();
    }

    public ValueTask DisposeAsync()
    {
        _provider.HookReceived -= OnHookReceived;
        _provider.StatusChanged -= OnProviderStatusChanged;
        _watcher?.Dispose();
        _serial.Dispose();
        return ValueTask.CompletedTask;
    }

    // ---- Steps ----

    private List<AgentVendor> Connected() => [.. _adapters.Keys.Where(v => _settings.Current.Agents.For(v).Connected)];

    /// <summary>Nobody's connected, so take the token out of the environment and stop listening.</summary>
    private async Task StopIfUnusedAsync(CancellationToken ct)
    {
        if (Connected().Count == 0 && _provider.Status is not (HookServerStatus.NotConnected or HookServerStatus.Off))
        {
            _tokens.RemoveFromEnvironment();
            await _provider.StopListeningAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Puts the hooks in (does nothing if they're up to date) and notes if the config switches hooks off.
    /// </summary>
    private void WriteHooks(AgentVendor vendor, IHookInstaller installer)
    {
        if (installer.Install() == HookInstallResult.Installed)
        {
            LogHooksWritten(_logger, vendor);
            Save(vendor, v => v with { Confirmed = false }); // new hooks have to prove themselves
            lock (_gate)
            {
                _lastActivity.Remove(vendor);
            }
        }

        if (installer.AreHooksDisabled())
        {
            SetProblem(vendor, $"Hooks are turned off in {installer.ConfigPath} (disableAllHooks). Turn them on so {AgentNames.For(vendor)} can reach Notch.");
        }
    }

    /// <summary>
    /// Publishes the token, starts listening, saves the port and tests the shim. False means that didn't work out. Then
    /// it's a problem for every agent in <paramref name="vendors"/>, and we have to leave their configs alone.
    /// </summary>
    private async Task<bool> PrepareAsync(IReadOnlyCollection<AgentVendor> vendors, CancellationToken ct)
    {
        string? problem;
        try
        {
            _tokens.PublishToEnvironment(_tokens.GetOrCreate());
            var port = await _provider.ListenAsync(ct).ConfigureAwait(false);
            if (port != 0 && _settings.Current.Agents.Port != port)
            {
                _settings.Update(s => s with { Agents = s.Agents with { Port = port } });
            }

            problem = port == 0
                ? "Notch couldn't open a local connection on this PC. Restart Notch to try again."
                : await TestAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            problem = $"Notch couldn't finish connecting: {ex.Message}";
        }

        if (problem is null)
        {
            return true;
        }

        LogTestFailed(_logger, problem);
        foreach (var vendor in vendors)
        {
            SetProblem(vendor, problem);
        }

        return false;
    }

    /// <summary>
    /// Runs the shim like an agent would and waits for its call. Null if it works, otherwise what's wrong.
    /// </summary>
    internal async Task<string?> TestAsync(CancellationToken ct)
    {
        if (!_helper.Exists)
        {
            return $"{ShimCommand.FileName} is missing from Notch's folder. Reinstall Notch to put it back.";
        }

        var id = Guid.NewGuid().ToString("N");
        var arrived = false;
        void OnPing(string body) => arrived |= body.Contains(id, StringComparison.Ordinal);

        _provider.PingReceived += OnPing;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TestTimeout);
        try
        {
            var exit = await _helper.RunAsync(ClaudeHookInstaller.Slug, Hooks.HookEvents.NotchPing, $"{{\"id\":\"{id}\"}}", timeout.Token).ConfigureAwait(false);
            if (exit != 0) // the shim always exits 0 itself, so it never got to run
            {
                return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{ShimCommand.FileName} can't start (error 0x{exit:X8}). Reinstall Notch to fix it.");
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Timed out. We report it below.
        }
        finally
        {
            _provider.PingReceived -= OnPing;
        }

        return arrived ? null : $"{ShimCommand.FileName} ran but couldn't reach Notch. Security software may be blocking local connections.";
    }

    /// <summary>Does one agent's step. If it blows up, that becomes the agent's problem. True if it worked.</summary>
    private bool Attempt(AgentVendor vendor, Action<IHookInstaller> step)
    {
        var installer = _adapters[vendor].Installer;
        lock (_gate)
        {
            _problems.Remove(vendor);
        }

        try
        {
            step(installer);
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException)
        {
            LogStepFailed(_logger, ex, vendor);
            SetProblem(vendor, $"{installer.ConfigPath} isn't valid JSON, so Notch left it alone. Fix it, then connect again.");
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            LogStepFailed(_logger, ex, vendor);
            SetProblem(vendor, $"Notch couldn't change {installer.ConfigPath}: {ex.Message}");
        }

        return false;
    }

    private static bool IsExpected(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.Runtime.InteropServices.COMException;

    private void SetProblem(AgentVendor vendor, string problem)
    {
        lock (_gate)
        {
            _problems[vendor] = problem;
        }
    }

    private void Save(AgentVendor vendor, Func<AgentVendorSettings, AgentVendorSettings> change) =>
        _settings.Update(s => s with { Agents = s.Agents.With(vendor, change(s.Agents.For(vendor))) });

    // ---- Finding agents ----

    private void Detect()
    {
        var found = _adapters.Values.Where(a => a.Installer.IsAgentPresent || _programs.IsInstalled(a.Vendor)).Select(a => a.Vendor).ToList();
        lock (_gate)
        {
            _present.Clear();
            _present.UnionWith(found);
        }
    }

    /// <summary>
    /// An agent makes its config folder in the user profile the first time it runs, so that's when we offer to connect
    /// it.
    /// </summary>
    private void StartWatching()
    {
        if (_watcher is not null || _watchFolder is null || !Directory.Exists(_watchFolder))
        {
            return;
        }

        _watcher = new FileSystemWatcher(_watchFolder) { NotifyFilter = NotifyFilters.DirectoryName };
        foreach (var vendor in _adapters.Keys)
        {
            _watcher.Filters.Add("." + AgentNames.Slug(vendor));
        }

        _watcher.Created += (_, _) => _ = Task.Run(async () =>
        {
            try
            {
                await RefreshAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // Notch is closing.
            }
        });
        _watcher.EnableRaisingEvents = true;
    }

    // ---- Provider events ----

    private void OnHookReceived(AgentVendor vendor)
    {
        var now = _time.GetUtcNow();
        bool notify;
        lock (_gate)
        {
            var first = !_lastActivity.ContainsKey(vendor);
            _lastActivity[vendor] = now;
            var cleared = _problems.Remove(vendor); // whatever it was, it works now
            notify = first || cleared || now - _noticed.GetValueOrDefault(vendor) >= ActivityNotice;
            if (notify)
            {
                _noticed[vendor] = now;
            }
        }

        if (_settings.Current.Agents.For(vendor) is { Connected: true, Confirmed: false })
        {
            LogConfirmed(_logger, vendor);
            Save(vendor, v => v with { Confirmed = true });
        }

        if (notify)
        {
            RaiseChanged();
        }
    }

    private void OnProviderStatusChanged(object? sender, EventArgs e) => RaiseChanged();

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Agent}: connected")]
    private static partial void LogConnected(ILogger logger, AgentVendor agent);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Agent}: disconnected")]
    private static partial void LogDisconnected(ILogger logger, AgentVendor agent);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Agent}: hooks written")]
    private static partial void LogHooksWritten(ILogger logger, AgentVendor agent);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Agent}: first event arrived, connection works")]
    private static partial void LogConfirmed(ILogger logger, AgentVendor agent);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Agent}: Notch's hooks were removed by hand; treating it as not connected")]
    private static partial void LogRemovedByHand(ILogger logger, AgentVendor agent);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Agent}: changing its hooks failed")]
    private static partial void LogStepFailed(ILogger logger, Exception ex, AgentVendor agent);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Agents: the connection test failed: {Problem}")]
    private static partial void LogTestFailed(ILogger logger, string problem);
}
