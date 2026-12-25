using System.Text.Json.Nodes;
using Notch.Core.Activities;
using Notch.Core.Agents;
using Notch.Core.Settings;
using Notch.Agents.Adapters;
using Notch.Agents.Hooks;
using Notch.Agents.Install;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Notch.Agents.Tests;

public sealed class AgentProviderTests : IAsyncDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
    private readonly List<ActivityEvent> _events = [];
    private readonly List<ActivityEvent> _rosters = [];
    private readonly ITerminalLocator _terminals = Substitute.For<ITerminalLocator>();
    private readonly AgentProvider _provider;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "notch-cc-" + Guid.NewGuid().ToString("N"));
    private AgentsSettings _options = AgentsSettings.Default with { Claude = new(Enabled: true, Connected: true) };

    public AgentProviderTests()
    {
        _provider = new AgentProvider(
            () => _options,
            Substitute.For<IHookTokenStore>(),
            [
                new ClaudeAdapter(new ClaudeHookInstaller(_dir, @"C:\Notch\notch-hook.exe", _time)),
                new CodexAdapter(new CodexHookInstaller(Path.Combine(_dir, "codex"), @"C:\Notch\notch-hook.exe", _time)),
                new GrokAdapter(new GrokHookInstaller(Path.Combine(_dir, "grok"), @"C:\Notch\notch-hook.exe", _time)),
            ],
            new ShimConfig(Path.Combine(_dir, "hook.json")),
            _time,
            NullLogger<AgentProvider>.Instance,
            _terminals);
        _provider.Events.Subscribe(new Observer(e =>
        {
            lock (_events)
            {
                if (e is ActivityStarted { Activity.Kind: ActivityKind.AgentRoster } or ActivityUpdated { Activity.Kind: ActivityKind.AgentRoster }
                    or ActivityEnded { ActivityId: AgentRosterState.ActivityId })
                {
                    _rosters.Add(e);
                }
                else
                {
                    _events.Add(e);
                }
            }
        }));
        _provider.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private Task<string?> Hook(string name, string json) => _provider.HandleAsync(new HookRequest(name, json), CancellationToken.None);

    private static string Body(string name, string extra = "") =>
        $"{{\"session_id\":\"s1\",\"cwd\":\"C:\\\\src\\\\lintel\",\"hook_event_name\":\"{name}\"{extra}}}";

    private Activity? Last()
    {
        lock (_events)
        {
            return _events.Select(e => e switch
            {
                ActivityStarted s => s.Activity,
                ActivityUpdated u => u.Activity,
                _ => null,
            }).LastOrDefault(a => a is not null);
        }
    }

    private AgentSession LastSession()
    {
        lock (_events)
        {
            var activity = _events.Select(e => e switch
            {
                ActivityStarted s => s.Activity,
                ActivityUpdated u => u.Activity,
                _ => null,
            }).Last(a => a is not null)!;
            return ((AgentSessionState)activity.State).Session;
        }
    }

    [Fact]
    public async Task A_prompt_shows_the_session_on_the_notch()
    {
        (await Hook("UserPromptSubmit", Body("UserPromptSubmit"))).Should().BeNull();

        _events.Should().ContainSingle(e => e is ActivityStarted).Which.ActivityId.Should().Be("agent:claude:s1");
        LastSession().Phase.Should().Be(AgentPhase.Thinking);
        ((IWorkState)Last()!.State).Work.Should().Be(WorkPhase.Working);
    }

    [Fact]
    public async Task A_permission_is_held_shown_as_urgent_and_answered_from_the_notch()
    {
        await Hook("UserPromptSubmit", Body("UserPromptSubmit"));
        var held = Hook("PermissionRequest", Fixture.Text("permission_request_push.json").Replace("abc123", "s1", StringComparison.Ordinal));

        held.IsCompleted.Should().BeFalse();
        var activity = Last()!;
        activity.IsUrgent.Should().BeTrue();
        var ask = LastSession().Pending.Should().BeOfType<PermissionAsk>().Subject;
        ask.Detail.Should().Be("git push --force origin main");
        ask.IsRisky.Should().BeTrue();
        LastSession().Phase.Should().Be(AgentPhase.NeedsPermission);

        await _provider.ExecuteAsync(new PermissionChoice(ask.Id, AgentChoice.Allow), CancellationToken.None);

        var reply = JsonNode.Parse((await held)!)!;
        reply["hookSpecificOutput"]!["decision"]!["behavior"]!.GetValue<string>().Should().Be("allow");
        LastSession().Pending.Should().BeNull();
    }

    [Fact]
    public async Task With_approve_from_notch_off_permissions_go_to_the_terminal()
    {
        _options = _options with { ApproveFromNotch = false };

        (await Hook("PermissionRequest", Fixture.Text("permission_request_push.json"))).Should().BeNull();
    }

    [Fact]
    public async Task A_question_is_answered_from_the_notch()
    {
        var held = Hook("PreToolUse", Fixture.Text("ask_user_question.json").Replace("abc123", "s1", StringComparison.Ordinal));
        var ask = LastSession().Pending.Should().BeOfType<QuestionAsk>().Subject;
        LastSession().Phase.Should().Be(AgentPhase.NeedsAnswer);

        await _provider.ExecuteAsync(new AnswerQuestion(ask.Id, new Dictionary<string, string> { ["Which framework?"] = "Vue" }), CancellationToken.None);

        JsonNode.Parse((await held)!)!["hookSpecificOutput"]!["updatedInput"]!["answers"]!["Which framework?"]!.GetValue<string>().Should().Be("Vue");
    }

    [Fact]
    public async Task Stop_at_next_step_replies_continue_false_once()
    {
        await Hook("UserPromptSubmit", Body("UserPromptSubmit"));
        await _provider.ExecuteAsync(new StopAgent(AgentVendor.Claude, "s1"), CancellationToken.None);
        LastSession().StopRequested.Should().BeTrue();

        var reply = await Hook("PreToolUse", Body("PreToolUse", ",\"tool_name\":\"Read\",\"tool_input\":{\"file_path\":\"a.cs\"}"));

        JsonNode.Parse(reply!)!["continue"]!.GetValue<bool>().Should().BeFalse();
        (await Hook("PreToolUse", Body("PreToolUse", ",\"tool_name\":\"Read\",\"tool_input\":{}"))).Should().BeNull("the stop is sent once");
    }

    [Fact]
    public async Task Stop_answers_a_waiting_permission_card_at_once()
    {
        var held = Hook("PermissionRequest", Fixture.Text("permission_request_push.json").Replace("abc123", "s1", StringComparison.Ordinal));

        await _provider.ExecuteAsync(new StopAgent(AgentVendor.Claude, "s1"), CancellationToken.None);

        JsonNode.Parse((await held)!)!["continue"]!.GetValue<bool>().Should().BeFalse();
    }

    [Fact]
    public async Task Stopping_a_subagent_denies_its_next_tool()
    {
        await Hook("SubagentStart", Body("SubagentStart", ",\"agent_id\":\"a1\",\"agent_type\":\"Explore\""));
        await _provider.ExecuteAsync(new StopAgent(AgentVendor.Claude, "s1", "a1"), CancellationToken.None);

        var reply = await Hook("PreToolUse", Body("PreToolUse", ",\"agent_id\":\"a1\",\"tool_name\":\"Read\",\"tool_input\":{}"));
        var main = await Hook("PreToolUse", Body("PreToolUse", ",\"tool_name\":\"Read\",\"tool_input\":{}"));

        JsonNode.Parse(reply!)!["hookSpecificOutput"]!["permissionDecision"]!.GetValue<string>().Should().Be("deny");
        main.Should().BeNull("only the subagent was stopped");
    }

    [Fact]
    public async Task Done_shows_then_leaves_the_notch()
    {
        await Hook("UserPromptSubmit", Body("UserPromptSubmit"));
        await Hook("Stop", Body("Stop"));

        LastSession().Phase.Should().Be(AgentPhase.Done);
        ((IWorkState)Last()!.State).Work.Should().Be(WorkPhase.Succeeded);

        _time.Advance(AgentProvider.DoneLinger + TimeSpan.FromMilliseconds(10));

        _events.Last().Should().BeOfType<ActivityEnded>();
    }

    [Fact]
    public async Task Waiting_for_you_nudges_briefly()
    {
        await Hook("UserPromptSubmit", Body("UserPromptSubmit"));
        await Hook("Stop", Body("Stop"));
        _time.Advance(AgentProvider.DoneLinger + TimeSpan.FromMilliseconds(10));

        await Hook("Notification", Body("Notification", ",\"notification_type\":\"idle_prompt\""));

        LastSession().Phase.Should().Be(AgentPhase.Waiting);
        _events.Last().Should().BeOfType<ActivityStarted>();

        _time.Advance(AgentProvider.WaitingLinger + TimeSpan.FromMilliseconds(10));

        _events.Last().Should().BeOfType<ActivityEnded>();
    }

    [Fact]
    public async Task A_burst_of_tools_is_smoothed()
    {
        await Hook("PreToolUse", Body("PreToolUse", ",\"tool_name\":\"Read\",\"tool_input\":{\"file_path\":\"a.cs\"}"));
        _time.Advance(TimeSpan.FromMilliseconds(100));
        await Hook("PreToolUse", Body("PreToolUse", ",\"tool_name\":\"Read\",\"tool_input\":{\"file_path\":\"b.cs\"}"));

        LastSession().Main.Step.Text.Should().Be("Reading a.cs");

        _time.Advance(TimeSpan.FromMilliseconds(600));

        LastSession().Main.Step.Text.Should().Be("Reading b.cs");
    }

    [Fact]
    public async Task Session_end_removes_the_activity()
    {
        await Hook("UserPromptSubmit", Body("UserPromptSubmit"));

        await Hook("SessionEnd", Body("SessionEnd", ",\"reason\":\"prompt_input_exit\""));

        _events.Last().Should().BeOfType<ActivityEnded>();
    }

    private IReadOnlyList<AgentRosterItem> Roster()
    {
        lock (_events)
        {
            return ((AgentRosterState)_rosters.Select(e => (e as ActivityUpdated)?.Activity ?? (e as ActivityStarted)?.Activity).Last(a => a is not null)!.State).Items;
        }
    }

    private void Settle() => _time.Advance(AgentProvider.RosterInterval);

    [Fact]
    public async Task The_list_is_there_from_the_start_and_keeps_a_finished_session()
    {
        _rosters.Should().ContainSingle().Which.Should().BeOfType<ActivityStarted>();
        await Hook("SessionStart", Body("SessionStart"));
        Settle();
        Roster().Should().ContainSingle().Which.Session.Phase.Should().Be(AgentPhase.Idle);
        _events.Should().BeEmpty("an open terminal with nothing running stays off the pill");

        await Hook("UserPromptSubmit", Body("UserPromptSubmit"));
        await Hook("Stop", Body("Stop"));
        _time.Advance(TimeSpan.FromHours(1));

        _events.Last().Should().BeOfType<ActivityEnded>();
        Roster().Should().ContainSingle().Which.Session.Phase.Should().Be(AgentPhase.Done);
    }

    [Fact]
    public async Task The_list_is_published_at_most_four_times_a_second()
    {
        Settle();
        var before = _rosters.Count;

        for (var i = 0; i < 40; i++)
        {
            await Hook("PreToolUse", Body("PreToolUse", $",\"tool_name\":\"Read\",\"tool_input\":{{\"file_path\":\"{i}.cs\"}}"));
            _time.Advance(TimeSpan.FromMilliseconds(25));
        }

        (_rosters.Count - before).Should().BeInRange(2, 5);
        Settle();
        Roster()[0].Session.Recent[^1].Step.Text.Should().Be("Reading 39.cs", "the last change is never lost");
    }

    [Fact]
    public async Task A_silent_working_session_says_so_and_is_forgotten_after_eight_hours()
    {
        await Hook("UserPromptSubmit", Body("UserPromptSubmit"));

        _time.Advance(AgentProvider.StaleAfter + TimeSpan.FromSeconds(1));
        Settle();
        Roster().Should().ContainSingle().Which.IsQuiet.Should().BeTrue();

        await Hook("UserPromptSubmit", Body("UserPromptSubmit"));
        Settle();
        Roster()[0].IsQuiet.Should().BeFalse();
        _events.Last().Should().NotBeOfType<ActivityEnded>("it is back on the pill");

        _time.Advance(AgentProvider.ForgetAfter + TimeSpan.FromSeconds(1));
        Settle();
        Roster().Should().BeEmpty();
    }

    [Fact]
    public async Task An_answered_card_leaves_the_list_before_the_session_says_so()
    {
        await Hook("UserPromptSubmit", Body("UserPromptSubmit"));
        var held = Hook("PermissionRequest", Body("PermissionRequest", ",\"tool_name\":\"Bash\",\"tool_input\":{\"command\":\"ls\"}"));
        var request = Roster()[0].Session.Pending!;
        AgentRequest? listed = request;
        using var watch = _provider.Events.Subscribe(new Observer(e =>
        {
            if (e is ActivityUpdated { Activity.State: AgentSessionState { Session.Pending: null } })
            {
                listed = Roster()[0].Session.Pending;
            }
        }));

        await _provider.ExecuteAsync(new PermissionChoice(request.Id, AgentChoice.Deny), CancellationToken.None);
        await held;

        listed.Should().BeNull("the notch switches from the card to the list, which must not still ask");
    }

    [Fact]
    public async Task A_card_reaches_the_list_at_once_and_leaves_it_at_once()
    {
        await Hook("UserPromptSubmit", Body("UserPromptSubmit"));
        var held = Hook("PermissionRequest", Body("PermissionRequest", ",\"tool_name\":\"Bash\",\"tool_input\":{\"command\":\"ls\"}"));
        var request = Roster().Should().ContainSingle().Which.Session.Pending!;

        await _provider.ExecuteAsync(new PermissionChoice(request.Id, AgentChoice.Deny), CancellationToken.None);
        await held;

        Roster()[0].Session.Pending.Should().BeNull("no time has passed, yet the answered card is gone");
    }

    [Fact]
    public async Task A_dismissed_session_leaves_the_list_until_it_does_something()
    {
        await Hook("UserPromptSubmit", Body("UserPromptSubmit"));
        await Hook("Stop", Body("Stop"));
        await _provider.ExecuteAsync(new DismissSession(AgentVendor.Claude, "s1"), CancellationToken.None);
        Settle();
        Roster().Should().BeEmpty();

        await Hook("UserPromptSubmit", Body("UserPromptSubmit"));
        Settle();
        Roster().Should().ContainSingle();
    }

    [Fact]
    public async Task Open_terminal_shows_the_window_found_while_the_hook_ran()
    {
        _terminals.FindWindow(77).Returns(1234);
        await _provider.HandleAsync(new HookRequest("UserPromptSubmit", Body("UserPromptSubmit"), Pid: 77), CancellationToken.None);
        await _provider.HandleAsync(new HookRequest("Stop", Body("Stop"), Pid: 78), CancellationToken.None);

        await _provider.ExecuteAsync(new OpenTerminal(AgentVendor.Claude, "s1"), CancellationToken.None);

        _terminals.Received(1).Show(1234, null, "lintel", @"C:\src\lintel");
        _terminals.DidNotReceive().FindWindow(78);
    }

    [Fact]
    public async Task A_late_after_tool_event_does_not_bring_back_a_closed_session()
    {
        const string Tool = ",\"tool_name\":\"Bash\",\"tool_use_id\":\"t1\",\"tool_input\":{\"command\":\"ls\"}";
        await Hook("PreToolUse", Body("PreToolUse", Tool));
        await Hook("SessionEnd", Body("SessionEnd"));

        await Hook("PostToolUse", Body("PostToolUse", Tool));
        _events[^1].Should().BeOfType<ActivityEnded>();

        await Hook("UserPromptSubmit", Body("UserPromptSubmit")); // resumed with the same id
        _events[^1].Should().BeOfType<ActivityStarted>();
    }

    [Fact]
    public async Task A_silent_session_is_dropped_after_30_minutes()
    {
        await Hook("UserPromptSubmit", Body("UserPromptSubmit"));

        _time.Advance(AgentProvider.StaleAfter + TimeSpan.FromSeconds(1));

        _events.Last().Should().BeOfType<ActivityEnded>();
    }

    private sealed class Observer(Action<ActivityEvent> onNext) : IObserver<ActivityEvent>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(ActivityEvent value) => onNext(value);
    }
}
