using System.Net.Sockets;
using System.Text.Json.Nodes;
using Notch.Core.Activities;
using Notch.Core.Agents;
using Notch.Core.Collections;
using Notch.Core.Providers;
using Notch.Core.Reactive;
using Notch.Core.Settings;
using Notch.Agents.Adapters;
using Notch.Agents.Hooks;
using Notch.Agents.Install;
using Notch.Agents.Requests;
using Notch.Agents.Tracking;
using Microsoft.Extensions.Logging;

namespace Notch.Agents;

/// <summary>
/// Coding agent sessions on the notch. Hook calls from every agent land on one <see cref="HookServer"/>, and that
/// vendor's <see cref="IAgentAdapter"/> reads them. After that it's all shared: <see cref="SessionTracker"/>, then one
/// activity per session (<c>agent:{vendor}:{sessionId}</c>) while it's working, needs you, or just finished.
/// <see cref="RequestBroker"/> holds permission requests and questions until the user decides on the notch, if the
/// adapter allows it. If time runs out they go back to the terminal. It all runs on events, with a single timer set for
/// the next thing that's due (a held-back step, a Done that's lingering, a session gone quiet).
/// </summary>
public sealed partial class AgentProvider : IActivityProvider, IAsyncDisposable
{
    public const string ActivityIdPrefix = "agent:";
    public static readonly TimeSpan DoneLinger = TimeSpan.FromSeconds(6);
    public static readonly TimeSpan FailedLinger = TimeSpan.FromSeconds(10);

    /// <summary>"Waiting for you" (Claude Code's idle nudge) stays up this long, then goes away.</summary>
    public static readonly TimeSpan WaitingLinger = TimeSpan.FromSeconds(8);

    /// <summary>Quiet for this long and a session leaves the notch. The manager says it went quiet.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Quiet for this long and it leaves the manager too (the terminal was closed without a SessionEnd).
    /// </summary>
    public static readonly TimeSpan ForgetAfter = TimeSpan.FromHours(8);

    /// <summary>We send out the manager's list 4 times a second at most.</summary>
    public static readonly TimeSpan RosterInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>A background after-tool event can still show up this long after its session ended.</summary>
    private static readonly TimeSpan LateEvents = TimeSpan.FromMinutes(1);

    private readonly Func<AgentsSettings> _options;
    private readonly IHookTokenStore _tokens;
    private readonly Dictionary<AgentVendor, IAgentAdapter> _adapters;
    private readonly ShimConfig _shimConfig;
    private readonly RequestBroker _broker;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly EventSubject<ActivityEvent> _events = new();
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _serverGate = new(1, 1);
    private readonly Dictionary<string, Entry> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _ended = new(StringComparer.Ordinal);
    private readonly ITerminalLocator? _terminals;
    private AgentRosterState _roster = AgentRosterState.Empty;
    private DateTimeOffset _rosterAt = DateTimeOffset.MinValue;
    private DateTimeOffset? _rosterDue;
    private readonly AgentPhaseSmoother _smoother = new();
    private HookServer? _server;
    private ITimer? _timer;
    private string _token = string.Empty;
    private int _requestSeq;

    public AgentProvider(
        Func<AgentsSettings> options,
        IHookTokenStore tokens,
        IEnumerable<IAgentAdapter> adapters,
        ShimConfig shimConfig,
        TimeProvider time,
        ILogger<AgentProvider> logger,
        ITerminalLocator? terminals = null)
    {
        _terminals = terminals;
        _options = options;
        _tokens = tokens;
        _adapters = adapters.ToDictionary(a => a.Vendor);
        _shimConfig = shimConfig;
        _time = time;
        _logger = logger;
        _broker = new RequestBroker(time);
    }

    public ActivityKind Kind => ActivityKind.AgentSession;

    public IObservable<ActivityEvent> Events => _events;

    public bool IsAvailable => true;

    /// <summary>How the hook server is doing (all agents share it).</summary>
    public HookServerStatus Status { get; private set; } = HookServerStatus.Off;

    /// <summary><see cref="Status"/> changed. Can come from any thread.</summary>
    public event EventHandler? StatusChanged;

    public IReadOnlyCollection<IAgentAdapter> Adapters => _adapters.Values;

    /// <summary>A session's activity id: <c>agent:{vendor}:{sessionId}</c>.</summary>
    public static string ActivityIdFor(AgentVendor vendor, string sessionId) => $"{ActivityIdPrefix}{AgentNames.Slug(vendor)}:{sessionId}";

    /// <summary>The port the hook server is on, or 0.</summary>
    public int Port => _server?.Port ?? 0;

    /// <summary>
    /// We got a hook from an agent and understood it, so its connection works. Can come from any thread.
    /// </summary>
    public event Action<AgentVendor>? HookReceived;

    /// <summary>
    /// Our own connection test made it through the hook shim. Hands over its body, and can come from any thread.
    /// </summary>
    public event Action<string>? PingReceived;

    public async Task StartAsync(CancellationToken ct)
    {
        var options = _options();
        lock (_gate)
        {
            _timer ??= _time.CreateTimer(_ => OnTimer(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _roster = AgentRosterState.Empty;
            _rosterAt = DateTimeOffset.MinValue;
            _rosterDue = null;
        }

        _events.OnNext(new ActivityStarted(RosterActivity(AgentRosterState.Empty, _time.GetUtcNow())));

        if (_adapters.Keys.Any(v => options.For(v) is { Enabled: true, Connected: true }))
        {
            await ListenAsync(ct).ConfigureAwait(false);
        }
        else
        {
            SetStatus(_adapters.Keys.Any(v => options.For(v).Enabled) ? HookServerStatus.NotConnected : HookServerStatus.Off);
        }
    }

    public async Task StopAsync(CancellationToken ct)
    {
        await _serverGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            DeletePortFile(); // do this first: from here on the shim returns right away instead of waiting on a closed port
            await StopServerAsync().ConfigureAwait(false);
            SetStatus(HookServerStatus.Off);
        }
        finally
        {
            _serverGate.Release();
        }

        List<string> ids;
        lock (_gate)
        {
            ids = [.. _sessions.Values.Where(e => e.Visible).Select(e => ActivityIdFor(e.Vendor, e.Raw.Id)), AgentRosterState.ActivityId];
            foreach (var id in _sessions.Keys)
            {
                _broker.ReleaseSession(id);
            }

            _sessions.Clear();
            _rosterDue = null;
            _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        foreach (var id in ids)
        {
            _events.OnNext(new ActivityEnded(id));
        }
    }

    public Task ExecuteAsync(ActivityCommand command, CancellationToken ct)
    {
        switch (command)
        {
            case PermissionChoice d:
                _broker.Resolve(d.RequestId, d.Choice switch
                {
                    AgentChoice.Allow => UserDecision.Allow,
                    AgentChoice.AllowForSession => UserDecision.AllowForSession,
                    AgentChoice.Deny => UserDecision.Deny,
                    _ => UserDecision.Terminal,
                });
                break;
            case AnswerQuestion a:
                _broker.Resolve(a.RequestId, a.Answers.Count > 0 ? UserDecision.Answer(a.Answers) : UserDecision.Terminal);
                break;
            case StopAgent s:
                Stop(s.Vendor, s.SessionId, s.AgentId);
                break;
            case DismissSession d:
                Dismiss(d.Vendor, d.SessionId);
                break;
            case OpenTerminal o:
                ShowTerminal(o.Vendor, o.SessionId);
                break;
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Makes sure the hook server is listening and the shim knows which port. We use the saved port, and if another app
    /// has it we grab a free one. Nobody notices, because no agent's config has the port in it.
    /// </summary>
    /// <returns>The port we're on, or 0 if we couldn't open one.</returns>
    public async Task<int> ListenAsync(CancellationToken ct = default)
    {
        await _serverGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Status != HookServerStatus.Listening || _server is null)
            {
                await StopServerAsync().ConfigureAwait(false);
                if (!TryListen(_options().Port) && !TryListen(0))
                {
                    SetStatus(HookServerStatus.PortBusy);
                    return 0;
                }
            }

            _shimConfig.Write(Port);
            SetStatus(HookServerStatus.Listening);
            return Port;
        }
        finally
        {
            _serverGate.Release();
        }
    }

    /// <summary>No agents connected any more, so stop listening and delete the shim's port file.</summary>
    public async Task StopListeningAsync(CancellationToken ct = default)
    {
        await _serverGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            DeletePortFile();
            await StopServerAsync().ConfigureAwait(false);
            SetStatus(HookServerStatus.NotConnected);
        }
        finally
        {
            _serverGate.Release();
        }
    }

    /// <summary>Ends one agent's sessions and hands its waiting requests back to the terminal (Disconnect).</summary>
    public void EndSessions(AgentVendor vendor)
    {
        lock (_gate)
        {
            foreach (var key in _sessions.Values.Where(e => e.Vendor == vendor).Select(e => e.Key).ToList())
            {
                End(key);
            }

            var now = _time.GetUtcNow();
            PublishRoster(now);
            Reschedule(now);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopServerAsync().ConfigureAwait(false);
        _timer?.Dispose();
        _serverGate.Dispose();
    }

    /// <summary>
    /// Feeds in one hook body as if it came over HTTP (for the Debug menu's fake session). Gives back the reply.
    /// </summary>
    public Task<string?> ReplayAsync(string eventName, string body, AgentVendor vendor = AgentVendor.Claude, CancellationToken ct = default) =>
        HandleAsync(new HookRequest(eventName, body, vendor), ct);

    /// <summary>
    /// Handles one hook call. Gives back the reply JSON, or null for an empty 200. Internal so tests can get at it.
    /// </summary>
    internal async Task<string?> HandleAsync(HookRequest request, CancellationToken ct)
    {
        if (request.EventName == HookEvents.NotchPing)
        {
            PingReceived?.Invoke(request.Body);
            return null;
        }

        var options = _options();
        if (!_adapters.TryGetValue(request.Vendor, out var adapter) || !options.For(request.Vendor).Enabled
            || adapter.Parse(request.EventName, request.Body) is not { } e)
        {
            return null;
        }

        LogHook(_logger, adapter.DisplayName, e.Name, e.SessionId);
        HookReceived?.Invoke(request.Vendor);
        var key = Key(request.Vendor, e.SessionId);
        string? immediate = null;
        AgentRequest? hold = null;
        var window = FindTerminal(key, e.Name, request.Pid); // before the lock, and while the shim is still running
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            _sessions.TryGetValue(key, out var entry);
            if (entry is null && HookEvents.IsAfterTool(e.Name) && _ended.TryGetValue(key, out var endedAt) && now - endedAt < LateEvents)
            {
                return null; // sent before the session ended but showed up after, so don't bring it back
            }

            var reduced = SessionTracker.Reduce(entry?.Raw, e, now);
            if (reduced is null)
            {
                End(key);
                foreach (var old in _ended.Where(x => now - x.Value >= LateEvents).Select(x => x.Key).ToList())
                {
                    _ended.Remove(old);
                }

                _ended[key] = now;
                PublishRoster(now);
                Reschedule(now);
                return null;
            }

            entry ??= _sessions[key] = new Entry(key, request.Vendor, adapter, reduced);
            entry.Raw = reduced;
            entry.Terminal = window ?? entry.Terminal;
            if (e.Name != HookEvents.Notification && !HookEvents.IsAfterTool(e.Name))
            {
                entry.Dismissed = false;
            }

            if (e.Name is HookEvents.Stop or HookEvents.StopFailure or HookEvents.Interrupt && e.AgentId is null)
            {
                entry.StopRequested = false; // the turn ended by itself, and a stop shouldn't carry over to the next prompt
            }

            immediate = StopReply(entry, e);
            if (immediate is null)
            {
                hold = Holdable(e, adapter, options);
                if (hold is not null)
                {
                    entry.Held.Add(hold);
                }
            }

            Publish(entry, now);
        }

        if (immediate is not null || hold is null)
        {
            return immediate;
        }

        try
        {
            return hold switch
            {
                PermissionAsk p => await _broker.HoldPermissionAsync(key, p, HookWaits.Permission, adapter, ct).ConfigureAwait(false),
                QuestionAsk q => await _broker.HoldQuestionAsync(key, q, e.ToolInput!, HookWaits.Question, adapter, ct).ConfigureAwait(false),
                _ => null,
            };
        }
        finally
        {
            lock (_gate)
            {
                if (_sessions.TryGetValue(key, out var entry))
                {
                    entry.Held.Remove(hold);
                    Publish(entry, _time.GetUtcNow());
                }
            }
        }
    }

    // ---- Requests ----

    /// <summary>The user asked for a stop, so answer this hook with it if the hook can carry one.</summary>
    private static string? StopReply(Entry entry, HookEvent e)
    {
        if (e.AgentId is { Length: > 0 } agent && entry.StoppedSubagents.Contains(agent))
        {
            if (e.Name == HookEvents.SubagentStop)
            {
                entry.StoppedSubagents.Remove(agent);
                return null;
            }

            return entry.Adapter.StopSubagent(e.Name);
        }

        if (entry.StopRequested && e.AgentId is null && entry.Adapter.StopSession(e.Name) is { } reply)
        {
            entry.StopRequested = false;
            entry.Raw = entry.Raw with
            {
                StopRequested = false,
                Main = entry.Raw.Main with { Step = new AgentStep(AgentPhase.Idle, "Stopped", entry.Raw.UpdatedAt) },
            };
            return reply;
        }

        return null;
    }

    private AgentRequest? Holdable(HookEvent e, IAgentAdapter adapter, AgentsSettings options)
    {
        if (e.Name == HookEvents.PermissionRequest && adapter.CanHoldPermissions && options.ApproveFromNotch
            && e.ToolName is { } tool && tool != "AskUserQuestion")
        {
            var (summary, detail) = ToolClassifier.Permission(tool, e.ToolInput);
            var cwd = _sessions.TryGetValue(Key(e.Vendor, e.SessionId), out var s) ? s.Raw.Cwd : e.Cwd;
            return new PermissionAsk(
                NextRequestId(),
                tool,
                summary,
                detail,
                new EquatableList<RiskSpan>(RiskClassifier.Find(tool, detail, cwd)),
                adapter.CanAllowForSession && ToolClassifier.ReadOnlyTools.Contains(tool));
        }

        if (e.Name == HookEvents.PreToolUse && adapter.CanHoldQuestions && options.AnswerFromNotch && e.ToolName == "AskUserQuestion"
            && e.ToolInput is { } input && QuestionsFrom(input) is { Count: > 0 } questions)
        {
            return new QuestionAsk(NextRequestId(), questions);
        }

        return null;
    }

    internal static EquatableList<AgentQuestion>? QuestionsFrom(JsonObject input)
    {
        if (input["questions"] is not JsonArray array)
        {
            return null;
        }

        var list = new List<AgentQuestion>();
        foreach (var q in array.OfType<JsonObject>())
        {
            var text = HookEventParser.Str(q, "question");
            if (string.IsNullOrWhiteSpace(text))
            {
                return null; // no key means we can't answer it, so let the terminal ask
            }

            var options = (q["options"] as JsonArray)?.OfType<JsonObject>()
                .Select(o => new AgentOption(HookEventParser.Str(o, "label") ?? string.Empty, HookEventParser.Str(o, "description") ?? string.Empty))
                .Where(o => o.Label.Length > 0)
                .ToList() ?? [];
            var multi = q["multiSelect"] is JsonValue v && v.TryGetValue<bool>(out var m) && m;
            list.Add(new AgentQuestion(text, HookEventParser.Str(q, "header") ?? string.Empty, new EquatableList<AgentOption>(options), multi));
        }

        return list.Count > 0 ? new EquatableList<AgentQuestion>(list) : null;
    }

    private string NextRequestId() => "req-" + Interlocked.Increment(ref _requestSeq).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string Key(AgentVendor vendor, string sessionId) => AgentNames.Slug(vendor) + ":" + sessionId;

    private void Stop(AgentVendor vendor, string sessionId, string? agentId)
    {
        var key = Key(vendor, sessionId);
        lock (_gate)
        {
            if (!_sessions.TryGetValue(key, out var entry) || (agentId is not null && !entry.Adapter.CanStopSubagents))
            {
                return;
            }

            if (agentId is not null)
            {
                entry.StoppedSubagents.Add(agentId);
            }
            else
            {
                entry.StopRequested = true;
                entry.Raw = entry.Raw with { StopRequested = true };
            }

            Publish(entry, _time.GetUtcNow());
        }

        if (agentId is null)
        {
            _broker.ReleaseSession(key, UserDecision.Stop); // a card that's waiting can carry the stop right away
        }

        LogStop(_logger, key, agentId is not null);
    }

    private void Dismiss(AgentVendor vendor, string sessionId)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(Key(vendor, sessionId), out var entry) && entry.Held.Count == 0)
            {
                entry.Dismissed = true;
                Publish(entry, _time.GetUtcNow());
            }
        }
    }

    /// <summary>
    /// The window a session's terminal is in. We look it up on the first event, and again when the session is resumed
    /// (it might be somewhere else now). Null = didn't look this time, 0 = looked and found nothing.
    /// </summary>
    private nint? FindTerminal(string key, string eventName, int? pid)
    {
        if (_terminals is null || pid is not { } id)
        {
            return null;
        }

        lock (_gate)
        {
            if (_sessions.TryGetValue(key, out var entry) && entry.Terminal is not null && eventName != HookEvents.SessionStart)
            {
                return null;
            }
        }

        return _terminals.FindWindow(id);
    }

    private void ShowTerminal(AgentVendor vendor, string sessionId)
    {
        AgentSession session;
        nint window;
        lock (_gate)
        {
            if (_terminals is null || !_sessions.TryGetValue(Key(vendor, sessionId), out var entry))
            {
                return;
            }

            (session, window) = (entry.Raw, entry.Terminal ?? 0);
        }

        _terminals.Show(window, session.Title, session.Label, session.Cwd);
    }

    // ---- Publishing ----

    /// <summary>
    /// Smooths the steps, decides what's visible and sends Started/Updated/Ended. The caller holds the lock.
    /// </summary>
    private void Publish(Entry entry, DateTimeOffset now)
    {
        var raw = entry.Raw with { Pending = entry.Held.FirstOrDefault() };
        var key = entry.Key + "/";
        var recheck = (TimeSpan?)null;

        var main = _smoother.Smooth(key + AgentNode.MainId, raw.Main.Step, now);
        recheck = Min(recheck, main.RecheckIn);
        var subagents = new List<AgentNode>(raw.Subagents.Count);
        foreach (var node in raw.Subagents)
        {
            var smoothed = _smoother.Smooth(key + node.Id, node.Step, now);
            recheck = Min(recheck, smoothed.RecheckIn);
            subagents.Add(node with { Step = smoothed.Shown });
        }

        var shown = raw with { Main = raw.Main with { Step = main.Shown }, Subagents = new EquatableList<AgentNode>(subagents) };
        var phase = shown.Phase;

        // It's done: stay up long enough to be seen, then leave the notch until something else happens.
        var finished = phase is AgentPhase.Done or AgentPhase.Failed or AgentPhase.Waiting;
        if (finished && entry.LastPhase != phase)
        {
            entry.HideAt = now + phase switch
            {
                AgentPhase.Failed => FailedLinger,
                AgentPhase.Waiting => WaitingLinger,
                _ => DoneLinger,
            };
        }
        else if (!finished)
        {
            entry.HideAt = null;
        }

        entry.Shown = shown;
        entry.IsQuiet = entry.Held.Count == 0 && phase.IsBusy() && now - raw.UpdatedAt >= StaleAfter;
        var visible = !entry.Dismissed && !entry.IsQuiet && (raw.Pending is not null || phase.NeedsYou() || phase.IsBusy() || (finished && entry.HideAt > now));
        var id = ActivityIdFor(entry.Vendor, raw.Id);
        var state = new AgentSessionState(shown);
        var activity = new Activity(id, ActivityKind.AgentSession, state, IsUrgent: raw.Pending is not null || phase.NeedsYou(), now);
        entry.LastPhase = phase;
        entry.NextDue = Min2(recheck is { } r ? now + r : null, entry.HideAt is { } h && h > now ? h : null);

        // List goes first. When a card gets answered the notch switches to the list, and it can't still be showing the
        // request.
        PublishRoster(now);
        if (visible)
        {
            _events.OnNext(entry.Visible ? new ActivityUpdated(activity) : new ActivityStarted(activity));
            entry.Visible = true;
        }
        else if (entry.Visible)
        {
            entry.Visible = false;
            _events.OnNext(new ActivityEnded(id));
        }

        Reschedule(now);
    }

    /// <summary>
    /// Sends out the manager's list, either now or as soon as we're allowed if one went out less than
    /// <see cref="RosterInterval"/> ago. The caller holds the lock and calls <see cref="Reschedule"/> after.
    /// </summary>
    private void PublishRoster(DateTimeOffset now)
    {
        // A card showing up or getting answered can't wait, because the notch opens or folds back on it.
        var waiting = _sessions.Values.Where(e => !e.Dismissed && e.Held.Count > 0).Select(e => e.Held[0].Id);
        var cardsChanged = !waiting.ToHashSet(StringComparer.Ordinal).SetEquals(_roster.Items.Select(i => i.Session.Pending?.Id).OfType<string>());
        if (!cardsChanged && _rosterAt != DateTimeOffset.MinValue && now < _rosterAt + RosterInterval)
        {
            _rosterDue = _rosterAt + RosterInterval;
            return;
        }

        _rosterDue = null;
        var roster = AgentRosterState.From(_sessions.Values
            .Where(e => !e.Dismissed && e.Shown is not null)
            .Select(e => new AgentRosterItem(e.Shown!, e.Adapter.CanStopSubagents, _terminals is not null, e.IsQuiet)));
        if (roster == _roster)
        {
            return;
        }

        _roster = roster;
        _rosterAt = now;
        _events.OnNext(new ActivityUpdated(RosterActivity(roster, now)));
    }

    private static Activity RosterActivity(AgentRosterState roster, DateTimeOffset now) =>
        new(AgentRosterState.ActivityId, ActivityKind.AgentRoster, roster, IsUrgent: false, now);

    private void End(string key)
    {
        if (_sessions.Remove(key, out var entry) && entry.Visible)
        {
            _events.OnNext(new ActivityEnded(ActivityIdFor(entry.Vendor, entry.Raw.Id)));
        }

        _smoother.ForgetPrefix(key + "/");
        _broker.ReleaseSession(key);
    }

    private void OnTimer()
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            foreach (var entry in _sessions.Values.ToList())
            {
                if (entry.Held.Count == 0 && now - entry.Raw.UpdatedAt >= ForgetAfter)
                {
                    End(entry.Key); // the agent left without a SessionEnd (someone closed the terminal)
                    PublishRoster(now);
                }
                else if ((entry.NextDue is { } due && due <= now) || (!entry.IsQuiet && entry.Raw.UpdatedAt + StaleAfter <= now))
                {
                    Publish(entry, now);
                }
            }

            if (_rosterDue <= now)
            {
                PublishRoster(now);
            }

            Reschedule(now);
        }
    }

    /// <summary>Sets our one timer for the next thing that's due. The caller holds the lock.</summary>
    private void Reschedule(DateTimeOffset now)
    {
        var next = _rosterDue;
        foreach (var entry in _sessions.Values)
        {
            next = Min2(next, entry.NextDue);
            var stale = entry.Raw.UpdatedAt + StaleAfter;
            next = Min2(next, stale > now ? stale : null);
            next = Min2(next, entry.Held.Count == 0 ? entry.Raw.UpdatedAt + ForgetAfter : null);
        }

        var delay = next is { } at ? (at > now ? at - now : TimeSpan.Zero) : Timeout.InfiniteTimeSpan;
        _timer?.Change(delay, Timeout.InfiniteTimeSpan);
    }

    private static TimeSpan? Min(TimeSpan? a, TimeSpan? b) => a is null ? b : b is null ? a : (a < b ? a : b);

    private static DateTimeOffset? Min2(DateTimeOffset? a, DateTimeOffset? b) => a is null ? b : b is null ? a : (a < b ? a : b);

    // ---- Server ----

    /// <summary>Listens on <paramref name="port"/> (0 = whatever's free). False if it's taken.</summary>
    private bool TryListen(int port)
    {
        try
        {
            _token = _tokens.GetOrCreate();
            var server = new HookServer(() => _token, HandleAsync);
            server.Start(port);
            _server = server;
            LogListening(_logger, server.Port);
            return true;
        }
        catch (SocketException ex)
        {
            LogPortBusy(_logger, port, ex.SocketErrorCode.ToString());
            return false;
        }
    }

    private void DeletePortFile()
    {
        try
        {
            _shimConfig.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogPortFile(_logger, ex); // the process id in there still tells the shim that Notch is gone
        }
    }

    private async Task StopServerAsync()
    {
        var server = _server;
        _server = null;
        if (server is not null)
        {
            await server.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void SetStatus(HookServerStatus status)
    {
        if (Status == status)
        {
            return;
        }

        Status = status;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed class Entry(string key, AgentVendor vendor, IAgentAdapter adapter, AgentSession raw)
    {
        public string Key { get; } = key;

        public AgentVendor Vendor { get; } = vendor;

        public IAgentAdapter Adapter { get; } = adapter;

        public AgentSession Raw { get; set; } = raw;

        public List<AgentRequest> Held { get; } = [];

        public HashSet<string> StoppedSubagents { get; } = new(StringComparer.Ordinal);

        public bool StopRequested { get; set; }

        public bool Visible { get; set; }

        /// <summary>What we last sent out: <see cref="Raw"/> with smoothed steps and the pending request.</summary>
        public AgentSession? Shown { get; set; }

        public bool IsQuiet { get; set; }

        /// <summary>The terminal's window. 0 = looked and found nothing, null = haven't looked yet.</summary>
        public nint? Terminal { get; set; }

        public bool Dismissed { get; set; }

        public AgentPhase? LastPhase { get; set; }

        public DateTimeOffset? HideAt { get; set; }

        public DateTimeOffset? NextDue { get; set; }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Agent} hook {Event} (session {SessionId})")]
    private static partial void LogHook(ILogger logger, string agent, string @event, string sessionId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Agents: listening for hooks on port {Port}")]
    private static partial void LogListening(ILogger logger, int port);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Agents: port {Port} is not available ({Error})")]
    private static partial void LogPortBusy(ILogger logger, int port, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Agents: the hook shim's port file could not be deleted")]
    private static partial void LogPortFile(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Agents: stop requested for session {Session} (subagent: {Subagent})")]
    private static partial void LogStop(ILogger logger, string session, bool subagent);
}
