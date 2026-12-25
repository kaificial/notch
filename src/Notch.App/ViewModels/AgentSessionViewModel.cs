using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Notch.Agents.Adapters;
using Notch.Core.Activities;
using Notch.Core.Agents;
using Notch.Core.Manager;
using Notch.Core.Providers;
using Notch.Agents;

namespace Notch.App.ViewModels;

/// <summary>One option button on a question card.</summary>
public sealed partial class AgentOptionViewModel(AgentOption option, AgentSessionViewModel owner) : ObservableObject
{
    public string Label { get; } = option.Label;

    public string Description { get; } = option.Description;

    public bool HasDescription => Description.Length > 0;

    public AgentSessionViewModel Owner { get; } = owner;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>
/// Everything the agent session views draw, taken from the primary activity's <see cref="AgentSessionState"/>. There's
/// one for the life of the app, UI thread only. When a new request comes in and the notch isn't open yet, it opens on
/// the card (without taking focus).
/// </summary>
public sealed partial class AgentSessionViewModel(IActivityCommands commands, INotchIntents intents) : ObservableObject
{
    private string? _activityId;
    private string? _requestId;
    private string? _openedFor;
    private bool _autoOpened;
    private QuestionAsk? _question;
    private int _page;
    private readonly Dictionary<string, string> _answers = new(StringComparer.Ordinal);

    /// <summary>The content's size may have changed (a card came or went).</summary>
    public event EventHandler? LayoutChanged;

    // ---- Session ----

    [ObservableProperty]
    public partial string Label { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string StepText { get; private set; } = string.Empty;

    /// <summary>"2 agents · 3/7" beside the step, or empty.</summary>
    [ObservableProperty]
    public partial string DetailText { get; private set; } = string.Empty;

    /// <summary>The session's phase, for the dither glyph beside the step text.</summary>
    [ObservableProperty]
    public partial AgentPhase Phase { get; private set; }

    [ObservableProperty]
    public partial bool NeedsYou { get; private set; }

    [ObservableProperty]
    public partial bool IsFailed { get; private set; }

    [ObservableProperty]
    public partial string AutomationText { get; private set; } = string.Empty;

    // ---- Cards ----

    [ObservableProperty]
    public partial bool HasPermission { get; private set; }

    [ObservableProperty]
    public partial bool HasQuestion { get; private set; }

    [ObservableProperty]
    public partial bool HasCard { get; private set; }

    [ObservableProperty]
    public partial string ToolName { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string PermissionSummary { get; private set; } = string.Empty;

    /// <summary>The full command / path. The view colours the <see cref="Risks"/> parts.</summary>
    [ObservableProperty]
    public partial string PermissionDetail { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial IReadOnlyList<RiskSpan> Risks { get; private set; } = [];

    [ObservableProperty]
    public partial bool IsRisky { get; private set; }

    /// <summary>On a risky request, the first Allow click arms it and the second ("Allow anyway") sends it.</summary>
    [ObservableProperty]
    public partial bool AllowArmed { get; private set; }

    [ObservableProperty]
    public partial string AllowLabel { get; private set; } = "Allow";

    [ObservableProperty]
    public partial bool CanAllowForSession { get; private set; }

    [ObservableProperty]
    public partial string QuestionHeader { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string QuestionText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsMultiSelect { get; private set; }

    [ObservableProperty]
    public partial string PageText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasPages { get; private set; }

    [ObservableProperty]
    public partial string SubmitLabel { get; private set; } = "Submit";

    [ObservableProperty]
    public partial bool ShowOther { get; set; }

    [ObservableProperty]
    public partial string OtherText { get; set; } = string.Empty;

    public ObservableCollection<AgentOptionViewModel> Options { get; } = [];

    /// <summary>Submit / Next shows up for multi-select questions, and once "Other…" is open.</summary>
    public bool ShowSubmit => IsMultiSelect || ShowOther;

    partial void OnIsMultiSelectChanged(bool value) => OnPropertyChanged(nameof(ShowSubmit));

    partial void OnShowOtherChanged(bool value) => OnPropertyChanged(nameof(ShowSubmit));

    /// <summary>
    /// Which agent the session runs in (the views pick the character and the dither colour from this).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AgentName))]
    public partial AgentVendor Vendor { get; set; }

    /// <summary>"Claude Code", "Codex" or "Grok".</summary>
    public string AgentName => AgentNames.For(Vendor);

    public void Update(Activity? activity, NotchState notchState)
    {
        if (activity?.State is not AgentSessionState state)
        {
            // The card got answered and the agent list took its place. If the notch opened itself for the card, fold
            // back.
            if (_autoOpened && activity?.State is AgentRosterState list && !list.Items.Any(i => i.Session.Pending?.Id == _requestId))
            {
                _autoOpened = false;
                ApplyRequest(null);
                if (notchState == NotchState.Expanded)
                {
                    intents.Escape();
                }
            }

            return;
        }

        var session = state.Session;
        var hadCard = HasCard;
        _activityId = activity.Id;
        Vendor = session.Vendor;

        Label = session.Label;
        StepText = AgentText.Step(session);
        DetailText = AgentText.Detail(session);
        Phase = session.StopRequested && session.Phase.IsBusy() ? AgentPhase.Waiting : session.Phase;
        NeedsYou = session.Phase.NeedsYou();
        IsFailed = session.Phase == AgentPhase.Failed;
        AutomationText = string.Join(", ", new[] { AgentName, Label, StepText, DetailText }.Where(s => s.Length > 0));

        ApplyRequest(session.Pending);
        if (hadCard != HasCard)
        {
            LayoutChanged?.Invoke(this, EventArgs.Empty);
        }

        // A new request opens the notch on its card (focus doesn't move, since the window is no-activate).
        if (session.Pending is { } pending && _openedFor != pending.Id && notchState != NotchState.Expanded)
        {
            _openedFor = pending.Id;
            _autoOpened = true;
            intents.Open(activity.Id);
        }

        // Answered. If the notch opened itself for the card, fold back to compact so the agent's mood shows again.
        else if (hadCard && !HasCard && _autoOpened)
        {
            _autoOpened = false;
            if (notchState == NotchState.Expanded)
            {
                intents.Escape();
            }
        }
    }

    private void ApplyRequest(AgentRequest? pending)
    {
        if (pending?.Id == _requestId)
        {
            return; // same card, so keep what the user picked
        }

        _requestId = pending?.Id;
        AllowArmed = false;
        HasPermission = pending is PermissionAsk;
        HasQuestion = pending is QuestionAsk;
        HasCard = pending is not null;
        HasPages = false; // ShowPage sets it again for a multi-page question. Otherwise an old "1 / 2" would sit on the tool chip

        if (pending is PermissionAsk p)
        {
            ToolName = p.ToolName.StartsWith("mcp__", StringComparison.Ordinal) ? "MCP" : p.ToolName;
            PermissionSummary = p.Summary;
            PermissionDetail = p.Detail;
            Risks = p.Risks;
            IsRisky = p.IsRisky;
            CanAllowForSession = p.CanAllowForSession;
            AllowLabel = "Allow";
        }

        _question = pending as QuestionAsk;
        _answers.Clear();
        _page = 0;
        if (_question is not null)
        {
            ShowPage();
        }
    }

    private void ShowPage()
    {
        var q = _question!.Questions[_page];
        QuestionHeader = q.Header;
        QuestionText = q.Question;
        IsMultiSelect = q.MultiSelect;
        HasPages = _question.Questions.Count > 1;
        PageText = string.Create(CultureInfo.InvariantCulture, $"{_page + 1} / {_question.Questions.Count}");
        SubmitLabel = _page < _question.Questions.Count - 1 ? "Next" : "Submit";
        ShowOther = false;
        OtherText = string.Empty;
        Options.Clear();
        foreach (var option in q.Options)
        {
            Options.Add(new AgentOptionViewModel(option, this));
        }

        LayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- Permission ----

    [RelayCommand]
    private Task AllowAsync()
    {
        if (IsRisky && !AllowArmed)
        {
            AllowArmed = true;
            AllowLabel = "Allow anyway";
            return Task.CompletedTask;
        }

        return Decide(AgentChoice.Allow);
    }

    [RelayCommand]
    private Task AllowForSessionAsync() => CanAllowForSession ? Decide(AgentChoice.AllowForSession) : Task.CompletedTask;

    [RelayCommand]
    private Task DenyAsync() => Decide(AgentChoice.Deny);

    /// <summary>Hands the card back to the terminal (permission or question).</summary>
    [RelayCommand]
    private Task TerminalAsync() => HasQuestion
        ? Send(new AnswerQuestion(_requestId!, new Dictionary<string, string>()))
        : Decide(AgentChoice.Terminal);

    private Task Decide(AgentChoice choice) => _requestId is null ? Task.CompletedTask : Send(new PermissionChoice(_requestId, choice));

    // ---- Question ----

    /// <summary>You clicked an option. Single-select answers right away (or moves on), multi-select toggles.</summary>
    [RelayCommand]
    private Task ChooseAsync(AgentOptionViewModel option)
    {
        if (IsMultiSelect)
        {
            option.IsSelected = !option.IsSelected;
            return Task.CompletedTask;
        }

        _answers[QuestionText] = option.Label;
        return NextOrSubmit();
    }

    [RelayCommand]
    private void ToggleOther() => ShowOther = !ShowOther;

    /// <summary>Submit / Next: takes the multi-select (and "Other…" text) answers for this page.</summary>
    [RelayCommand]
    private Task SubmitAsync()
    {
        var picked = Options.Where(o => o.IsSelected).Select(o => o.Label).ToList();
        if (ShowOther && !string.IsNullOrWhiteSpace(OtherText))
        {
            picked.Add(OtherText.Trim());
        }

        if (picked.Count == 0)
        {
            return Task.CompletedTask;
        }

        _answers[QuestionText] = string.Join(", ", picked);
        return NextOrSubmit();
    }

    private Task NextOrSubmit()
    {
        if (_question is null || _requestId is null)
        {
            return Task.CompletedTask;
        }

        if (_page < _question.Questions.Count - 1)
        {
            _page++;
            ShowPage();
            return Task.CompletedTask;
        }

        return Send(new AnswerQuestion(_requestId, new Dictionary<string, string>(_answers, StringComparer.Ordinal)));
    }

    private async Task Send(ActivityCommand command)
    {
        if (_activityId is not null)
        {
            await commands.ExecuteAsync(_activityId, command);
        }
    }
}
