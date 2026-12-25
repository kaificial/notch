using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Notch.Agents;
using Notch.Agents.Adapters;
using Notch.App.Interop;
using Notch.Core.Activities;
using Notch.Core.Agents;
using Notch.Core.Manager;
using Notch.Core.Mascot;
using Notch.Core.Providers;

namespace Notch.App.ViewModels;

/// <summary>One session in the manager's list. We update it in place, so keyboard focus stays on its row.</summary>
public sealed partial class AgentRowViewModel(AgentManagerViewModel owner, AgentVendor vendor, string sessionId) : ObservableObject
{
    public AgentManagerViewModel Owner { get; } = owner;

    public AgentVendor Vendor { get; } = vendor;

    public string SessionId { get; } = sessionId;

    public bool IsClaude => Vendor == AgentVendor.Claude;

    internal AgentRosterItem? Item { get; private set; }

    [ObservableProperty]
    public partial string Label { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string StepText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial AgentPhase Phase { get; private set; }

    [ObservableProperty]
    public partial MascotMood Mood { get; private set; }

    [ObservableProperty]
    public partial bool NeedsYou { get; private set; }

    [ObservableProperty]
    public partial bool IsFailed { get; private set; }

    /// <summary>"2 agents · 3/7", or empty.</summary>
    [ObservableProperty]
    public partial string DetailText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Elapsed { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string AutomationText { get; private set; } = string.Empty;

    internal void Update(AgentRosterItem item, DateTimeOffset now)
    {
        Item = item;
        var s = item.Session;
        Label = s.Title is { Length: > 0 } title ? $"{s.Label} · {title}" : s.Label;
        StepText = AgentText.Step(item);
        Phase = AgentText.Phase(item);
        Mood = MascotMoodRules.ForAgent(Phase) ?? MascotMood.Idle;
        NeedsYou = s.Phase.NeedsYou();
        IsFailed = s.Phase == AgentPhase.Failed;
        DetailText = AgentText.Detail(s);
        Tick(now);
    }

    internal void Tick(DateTimeOffset now)
    {
        Elapsed = AgentText.Elapsed(Item!.Session, now);
        AutomationText = string.Join(", ", new[] { AgentNames.For(Vendor), Label, StepText, DetailText, Elapsed }.Where(t => t.Length > 0));
    }
}

/// <summary>The main agent or one subagent in a session's tree.</summary>
public sealed partial class AgentNodeViewModel(AgentManagerViewModel owner, string id) : ObservableObject
{
    public AgentManagerViewModel Owner { get; } = owner;

    public string Id { get; } = id;

    public bool IsSubagent => Id != AgentNode.MainId;

    internal AgentNode? Node { get; private set; }

    [ObservableProperty]
    public partial string Name { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string StepText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial AgentPhase Phase { get; private set; }

    [ObservableProperty]
    public partial AgentVendor Vendor { get; private set; }

    [ObservableProperty]
    public partial string Elapsed { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string LastMessage { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool CanStop { get; private set; }

    public string StopAutomationName => $"Stop subagent {Name}";

    partial void OnNameChanged(string value) => OnPropertyChanged(nameof(StopAutomationName));

    internal void Update(AgentNode node, AgentRosterItem item, DateTimeOffset now)
    {
        Node = node;
        Name = node.Type ?? AgentNames.For(item.Session.Vendor);
        StepText = IsSubagent ? node.Step.Text : AgentText.Step(item);
        Vendor = item.Session.Vendor;
        Phase = IsSubagent ? node.Phase : AgentText.Phase(item);
        LastMessage = node.LastMessage?.Trim() ?? string.Empty;
        CanStop = IsSubagent && node.IsRunning && item.CanStopSubagents;
        Tick(item, now);
    }

    internal void Tick(AgentRosterItem item, DateTimeOffset now) => Elapsed = IsSubagent
        ? AgentText.Duration((Node!.EndedAt ?? now) - Node.StartedAt)
        : AgentText.Elapsed(item.Session, now);
}

/// <summary>One past step: when, who, what.</summary>
public sealed record AgentPastStepRow(string Time, string Who, string Text);

public sealed record AgentTaskRow(string Subject, bool Done)
{
    public string Mark => Done ? "✓" : "·";

    public string AutomationText => Done ? $"{Subject}, done" : $"{Subject}, not done";
}

/// <summary>One agent's connection, for when there are no sessions.</summary>
public sealed record AgentConnectionRow(string Name, string Status);

/// <summary>
/// The agent manager: every session, plus the detail of one of them. It gets fed by the <see cref="AgentRosterState"/>
/// activity while that's what the notch shows. There's just one, UI thread only.
/// </summary>
public sealed partial class AgentManagerViewModel : ObservableObject
{
    private readonly IActivityCommands _commands;
    private readonly INotchIntents _intents;
    private readonly AgentConnector _connector;
    private readonly DispatcherQueue _dispatcher;
    private readonly TimeProvider _time;
    private readonly DispatcherQueueTimer _clock;
    private bool _shown;
    private (AgentVendor Vendor, string Id)? _selected;

    public AgentManagerViewModel(IActivityCommands commands, INotchIntents intents, AgentConnector connector, DispatcherQueue dispatcher, TimeProvider time)
    {
        _commands = commands;
        _intents = intents;
        _connector = connector;
        _dispatcher = dispatcher;
        _time = time;
        _clock = dispatcher.CreateTimer();
        _clock.IsRepeating = false;
        _clock.Tick += (_, _) => Tick();
        _connector.Changed += (_, _) => _dispatcher.TryEnqueue(RefreshConnections);
        RefreshConnections();
    }

    /// <summary>The content's size may have changed.</summary>
    public event EventHandler? LayoutChanged;

    /// <summary>We swapped in the list or the detail, so the view can move keyboard focus.</summary>
    public event EventHandler? PageChanged;

    // ---- List ----

    public ObservableCollection<AgentRowViewModel> Rows { get; } = [];

    [ObservableProperty]
    public partial bool IsEmpty { get; private set; } = true;

    [ObservableProperty]
    public partial string Summary { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial IReadOnlyList<AgentConnectionRow> Connections { get; private set; } = [];

    [ObservableProperty]
    public partial bool HasOffer { get; private set; }

    [ObservableProperty]
    public partial string OfferText { get; private set; } = string.Empty;

    // ---- Detail ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowList))]
    public partial bool ShowDetail { get; private set; }

    public bool ShowList => !ShowDetail;

    [ObservableProperty]
    public partial AgentRowViewModel? Selected { get; private set; }

    public ObservableCollection<AgentNodeViewModel> Nodes { get; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<AgentPastStepRow> Steps { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<AgentTaskRow> Tasks { get; private set; } = [];

    [ObservableProperty]
    public partial bool HasSteps { get; private set; }

    [ObservableProperty]
    public partial bool HasTasks { get; private set; }

    [ObservableProperty]
    public partial string TasksLabel { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool CanStop { get; private set; }

    [ObservableProperty]
    public partial string StopLabel { get; private set; } = StopText;

    [ObservableProperty]
    public partial bool CanOpenTerminal { get; private set; }

    [ObservableProperty]
    public partial bool CanCopy { get; private set; }

    [ObservableProperty]
    public partial string CopyLabel { get; private set; } = CopyText;

    [ObservableProperty]
    public partial bool CanDismiss { get; private set; }

    private const string StopText = "Stop at next step";
    private const string StopConfirmText = "Stop it?";
    private const string StoppingText = "Stopping…";
    private const string CopyText = "Copy last message";

    /// <summary>A new roster from the snapshot (only while the manager is showing).</summary>
    public void Update(Activity? activity)
    {
        if (activity?.State is not AgentRosterState roster)
        {
            return;
        }

        var now = _time.GetUtcNow();
        Sync(Rows, roster.Items, (r, i) => r.Vendor == i.Session.Vendor && r.SessionId == i.Session.Id,
            i => new AgentRowViewModel(this, i.Session.Vendor, i.Session.Id), (r, i) => r.Update(i, now));
        IsEmpty = Rows.Count == 0;
        var needs = Rows.Count(r => r.NeedsYou);
        Summary = (Rows.Count == 1 ? "1 session" : $"{Rows.Count} sessions") + (needs == 0 ? string.Empty : needs == 1 ? " · 1 needs you" : $" · {needs} need you");

        if (_selected is { } key)
        {
            var row = Rows.FirstOrDefault(r => (r.Vendor, r.SessionId) == key);
            if (row is null)
            {
                ShowRows(); // it ended, or someone dismissed it
            }
            else
            {
                ShowSession(row, now);
            }
        }

        Schedule();
    }

    /// <summary>
    /// Whether the view is on screen. Elapsed times only tick while it is, and it always opens on the list.
    /// </summary>
    public void SetShown(bool shown)
    {
        if (_shown == shown)
        {
            return;
        }

        _shown = shown;
        if (shown)
        {
            Tick();
        }
        else
        {
            _clock.Stop();
            _selected = null;
            Selected = null;
            ShowDetail = false;
            ResetLabels();
        }
    }

    /// <summary>Someone's using the keyboard in the manager, so it's not idle.</summary>
    public void Interacted() => _intents.Interacted();

    /// <summary>You picked a row: open its card if one is waiting, otherwise its detail.</summary>
    [RelayCommand]
    private void Open(AgentRowViewModel row)
    {
        _intents.Interacted();
        if (row.Item!.Session.Pending is not null)
        {
            _intents.Open(AgentProvider.ActivityIdFor(row.Vendor, row.SessionId));
            return;
        }

        _selected = (row.Vendor, row.SessionId);
        ResetLabels();
        ShowSession(row, _time.GetUtcNow());
        ShowDetail = true;
        PageChanged?.Invoke(this, EventArgs.Empty);
        LayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void GoBack() => Back();

    /// <summary>From the detail back to the list. False if we're already on the list.</summary>
    public bool Back()
    {
        if (_selected is null)
        {
            return false;
        }

        _intents.Interacted();
        ShowRows();
        return true;
    }

    private void ShowRows()
    {
        _selected = null;
        Selected = null;
        ShowDetail = false;
        PageChanged?.Invoke(this, EventArgs.Empty);
        LayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- Actions ----

    /// <summary>First click asks, second click stops.</summary>
    [RelayCommand]
    private Task StopAsync()
    {
        if (Selected is not { } row || StopLabel == StoppingText)
        {
            return Task.CompletedTask;
        }

        if (StopLabel != StopConfirmText)
        {
            StopLabel = StopConfirmText;
            return Task.CompletedTask;
        }

        return Send(new StopAgent(row.Vendor, row.SessionId));
    }

    [RelayCommand]
    private Task StopSubagentAsync(AgentNodeViewModel node) =>
        Selected is { } row ? Send(new StopAgent(row.Vendor, row.SessionId, node.Id)) : Task.CompletedTask;

    [RelayCommand]
    private Task OpenTerminalAsync() => Selected is { } row ? Send(new OpenTerminal(row.Vendor, row.SessionId)) : Task.CompletedTask;

    [RelayCommand]
    private Task DismissAsync() => Selected is { } row ? Send(new DismissSession(row.Vendor, row.SessionId)) : Task.CompletedTask;

    [RelayCommand]
    private void CopyLast()
    {
        if (Selected?.Item?.Session.Main.LastMessage is { Length: > 0 } message)
        {
            CopyLabel = ClipboardText.Set(message) ? "Copied" : "Couldn't copy";
            _intents.Interacted();
        }
    }

    [RelayCommand]
    private Task ConnectOfferAsync()
    {
        var vendors = _connector.Offers.Select(o => o.Vendor).ToList();
        _intents.Interacted();
        return Task.Run(() => _connector.ConnectAsync(vendors));
    }

    [RelayCommand]
    private void DismissOffer()
    {
        foreach (var offer in _connector.Offers)
        {
            _connector.DismissOffer(offer.Vendor);
        }
    }

    /// <summary>
    /// Goes through the roster's id, because the session itself might not be an activity any more (finished, off the
    /// pill).
    /// </summary>
    private async Task Send(ActivityCommand command)
    {
        _intents.Interacted();
        await _commands.ExecuteAsync(AgentRosterState.ActivityId, command);
    }

    // ---- Refresh ----

    private void ShowSession(AgentRowViewModel row, DateTimeOffset now)
    {
        Selected = row;
        var item = row.Item!;
        var s = item.Session;
        Sync(Nodes, [s.Main, .. s.Subagents], (n, a) => n.Id == a.Id, a => new AgentNodeViewModel(this, a.Id), (n, a) => n.Update(a, item, now));

        AgentPastStepRow[] steps = [.. s.Recent.Reverse().Select(p => new AgentPastStepRow(
            p.Step.At.ToLocalTime().ToString("T", CultureInfo.CurrentCulture), p.Subagent ?? string.Empty, p.Step.Text))];
        if (!Steps.SequenceEqual(steps))
        {
            Steps = steps;
        }

        AgentTaskRow[] tasks = [.. s.Tasks.Select(t => new AgentTaskRow(t.Subject, t.Done))];
        if (!Tasks.SequenceEqual(tasks))
        {
            Tasks = tasks;
        }

        HasSteps = steps.Length > 0;
        HasTasks = tasks.Length > 0;
        TasksLabel = string.Create(CultureInfo.InvariantCulture, $"TASKS {s.TasksDone}/{s.Tasks.Count}");

        CanStop = !item.IsQuiet && (s.Phase.IsBusy() || s.Phase.NeedsYou());
        StopLabel = s.StopRequested ? StoppingText : CanStop && StopLabel == StopConfirmText ? StopConfirmText : StopText;
        CanOpenTerminal = item.CanOpenTerminal;
        CanCopy = s.Main.LastMessage is { Length: > 0 };
        CanDismiss = !CanStop;
    }

    private void ResetLabels()
    {
        StopLabel = StopText;
        CopyLabel = CopyText;
    }

    private void RefreshConnections()
    {
        Connections = [.. _connector.All.Where(c => c.State != AgentConnectionState.Off)
            .Select(c => new AgentConnectionRow(AgentNames.For(c.Vendor), AgentCardViewModel.Describe(c, AgentNames.For(c.Vendor))))];
        var offers = _connector.Offers.Select(o => AgentNames.For(o.Vendor)).ToList();
        HasOffer = offers.Count > 0;
        OfferText = string.Join(" and ", offers) + " found";
        LayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Tick()
    {
        var now = _time.GetUtcNow();
        foreach (var row in Rows)
        {
            row.Tick(now);
        }

        if (Selected?.Item is { } item)
        {
            foreach (var node in Nodes)
            {
                node.Tick(item, now);
            }
        }

        Schedule();
    }

    /// <summary>
    /// One shot, and only while we're visible and something is running: every second for the first minute, then every
    /// minute.
    /// </summary>
    private void Schedule()
    {
        _clock.Stop();
        var now = _time.GetUtcNow();
        var running = Rows.Where(r => r.Item!.Session.Phase.IsBusy()).SelectMany(r =>
            r.Item!.Session.Subagents.Where(a => a.IsRunning).Select(a => now - a.StartedAt).Prepend(now - r.Item.Session.TurnStartedAt)).ToList();
        if (_shown && running.Count > 0)
        {
            _clock.Interval = running.Min(t => t < TimeSpan.FromMinutes(1) ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(61 - t.Seconds));
            _clock.Start();
        }
    }

    /// <summary>
    /// Makes <paramref name="target"/> match <paramref name="source"/>, keeping and moving the view models we already
    /// have.
    /// </summary>
    private static void Sync<TVm, T>(ObservableCollection<TVm> target, IReadOnlyList<T> source, Func<TVm, T, bool> same, Func<T, TVm> create, Action<TVm, T> update)
    {
        for (var i = 0; i < source.Count; i++)
        {
            var at = i;
            while (at < target.Count && !same(target[at], source[i]))
            {
                at++;
            }

            var isNew = at == target.Count;
            var vm = isNew ? create(source[i]) : target[at];
            update(vm, source[i]);
            if (isNew)
            {
                target.Insert(i, vm);
            }
            else if (at != i)
            {
                target.Move(at, i);
            }
        }

        while (target.Count > source.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
    }
}

/// <summary>Plain words for a session, shared by the pill and the manager.</summary>
internal static class AgentText
{
    public static string Step(AgentSession s) => s.Pending switch
    {
PermissionAsk p => Ask(p),
        QuestionAsk => "Has a question",
        _ => s.Phase == AgentPhase.Done ? $"Done · {Duration(s.UpdatedAt - s.TurnStartedAt)}"
            : s.Phase == AgentPhase.Failed ? s.Error ?? "Stopped with an error"
            : s.StopRequested ? "Stopping…"
            : s.Main.Step.Text,
    };

    /// <summary>"Wants to run git push", "Wants to edit App.xaml.cs": the request in one line.</summary>
    private static string Ask(PermissionAsk p)
    {
        var what = p.Summary switch
        {
            "wants to run" or "wants to open" or "wants to search the web for" => p.Detail.Trim().Split('\n')[0].Trim(),
            "wants to edit" or "wants to write" or "wants to read" when !p.Detail.Contains('\n') => Path.GetFileName(p.Detail),
            _ => string.Empty,
        };
        return $"W{p.Summary.AsSpan(1)} {what}".TrimEnd();
    }

    public static string Step(AgentRosterItem item) => item.IsQuiet ? "No news for 30 min. Its terminal may be closed." : Step(item.Session);

    /// <summary>The phase to draw. A session that's stopping or gone quiet shouldn't look busy.</summary>
    public static AgentPhase Phase(AgentRosterItem item) =>
        item.IsQuiet || (item.Session.StopRequested && item.Session.Phase.IsBusy()) ? AgentPhase.Waiting : item.Session.Phase;

    public static string Detail(AgentSession s)
    {
        var parts = new List<string>();
        if (s.RunningSubagents > 0)
        {
            parts.Add(s.RunningSubagents == 1 ? "1 agent" : $"{s.RunningSubagents} agents");
        }

        if (s.Tasks.Count > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{s.TasksDone}/{s.Tasks.Count}"));
        }

        return string.Join(" · ", parts);
    }

    /// <summary>
    /// How long this turn has been running, or how long since anything happened if nothing is running.
    /// </summary>
    public static string Elapsed(AgentSession s, DateTimeOffset now) =>
        s.Phase.IsBusy() || s.Phase.NeedsYou() ? Duration(now - s.TurnStartedAt) : $"{Duration(now - s.UpdatedAt)} ago";

    public static string Duration(TimeSpan span) => span.TotalHours >= 1
        ? string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalHours} h {span.Minutes} min")
        : span.TotalMinutes >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalMinutes} min")
            : string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, (int)span.TotalSeconds)} s");
}
