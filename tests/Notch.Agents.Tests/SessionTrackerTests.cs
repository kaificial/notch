using System.Text.Json.Nodes;
using Notch.Core.Agents;
using Notch.Agents.Hooks;
using Notch.Agents.Tracking;

namespace Notch.Agents.Tests;

public sealed class SessionTrackerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static HookEvent E(string name, string? tool = null, string? agent = null, string? input = null) => new(
        name,
        "s1",
        @"C:\src\lintel",
        AgentId: agent,
        AgentType: agent is null ? null : "Explore",
        ToolName: tool,
        ToolInput: input is null ? null : (JsonObject)JsonNode.Parse(input)!);

    private static AgentSession Run(params HookEvent[] events)
    {
        AgentSession? s = null;
        var t = T0;
        foreach (var e in events)
        {
            s = SessionTracker.Reduce(s, e, t);
            t += TimeSpan.FromSeconds(1);
        }

        return s!;
    }

    [Fact]
    public void A_session_starts_on_its_first_event_and_is_labelled_by_folder()
    {
        var s = Run(E(HookEvents.UserPromptSubmit));

        s.Id.Should().Be("s1");
        s.Label.Should().Be("lintel");
        s.Phase.Should().Be(AgentPhase.Thinking);
    }

    [Fact]
    public void Tools_set_the_step_and_finishing_one_goes_back_to_thinking()
    {
        var running = Run(E(HookEvents.UserPromptSubmit), E(HookEvents.PreToolUse, "Bash", input: "{\"command\":\"dotnet test\"}"));
        running.Main.Step.Text.Should().Be("Running dotnet test");

        var after = SessionTracker.Reduce(running, E(HookEvents.PostToolUse, "Bash"), T0.AddMinutes(1))!;
        after.Phase.Should().Be(AgentPhase.Thinking);
    }

    [Fact]
    public void The_last_eight_steps_are_kept_with_who_took_them()
    {
        var events = new List<HookEvent> { E(HookEvents.SubagentStart, agent: "a1") };
        for (var i = 1; i <= 9; i++)
        {
            events.Add(E(HookEvents.PreToolUse, "Read", input: $"{{\"file_path\":\"f{i}.cs\"}}"));
        }

        events.Add(E(HookEvents.PreToolUse, "Edit", agent: "a1", input: "{\"file_path\":\"b.cs\"}"));
        var s = Run([.. events]);

        s.Recent.Should().HaveCount(AgentSession.RecentLimit);
        s.Recent[0].Step.Text.Should().Be("Reading f3.cs");
        s.Recent[^1].Should().Match<AgentPastStep>(p => p.Subagent == "Explore" && p.Step.Text == "Editing b.cs");
    }

    [Fact]
    public void The_main_agents_last_message_is_kept() =>
        Run(E(HookEvents.UserPromptSubmit), new HookEvent(HookEvents.Stop, "s1", "", LastAssistantMessage: "All done."))
            .Main.LastMessage.Should().Be("All done.");

    [Fact]
    public void An_internal_helper_that_was_never_seen_starting_is_not_a_subagent() =>
        Run(E(HookEvents.UserPromptSubmit), E(HookEvents.SubagentStop, agent: "internal")).Subagents.Should().BeEmpty();

    private static HookEvent Tool(string name, string id, string tool = "Bash", string? agent = null) => E(name, tool, agent) with { ToolUseId = id };

    [Fact]
    public void A_late_after_tool_event_does_not_hide_the_next_tool()
    {
        var s = Run(
            E(HookEvents.UserPromptSubmit),
            Tool(HookEvents.PreToolUse, "t1", "Read"),
            Tool(HookEvents.PreToolUse, "t2"),
            Tool(HookEvents.PostToolUse, "t1", "Read"));

        s.Phase.Should().Be(AgentPhase.Running);
        SessionTracker.Reduce(s, Tool(HookEvents.PostToolUse, "t2"), T0.AddMinutes(1))!.Phase.Should().Be(AgentPhase.Thinking);
    }

    [Theory]
    [InlineData(HookEvents.Stop, AgentPhase.Done)]
    [InlineData(HookEvents.StopFailure, AgentPhase.Failed)]
    [InlineData(HookEvents.PreCompact, AgentPhase.Compacting)]
    public void A_late_after_tool_event_does_not_undo_what_came_next(string next, AgentPhase phase) =>
        Run(E(HookEvents.UserPromptSubmit), Tool(HookEvents.PreToolUse, "t1"), E(next), Tool(HookEvents.PostToolUse, "t1"))
            .Phase.Should().Be(phase);

    [Fact]
    public void A_permission_answered_in_the_terminal_clears_when_its_tool_finishes() =>
        Run(
            E(HookEvents.UserPromptSubmit),
            Tool(HookEvents.PreToolUse, "t1"),
            new HookEvent(HookEvents.Notification, "s1", "", NotificationType: "permission_prompt"),
            Tool(HookEvents.PostToolUse, "t1")).Phase.Should().Be(AgentPhase.Thinking);

    [Fact]
    public void Joining_in_the_middle_of_a_tool_shows_the_session_working() =>
        Run(Tool(HookEvents.PostToolUse, "t1")).Phase.Should().Be(AgentPhase.Thinking);

    [Fact]
    public void A_late_after_tool_event_does_not_restart_a_finished_subagent()
    {
        var s = Run(
            E(HookEvents.SubagentStart, agent: "a1"),
            Tool(HookEvents.PreToolUse, "t1", "Read", "a1"),
            E(HookEvents.SubagentStop, agent: "a1"),
            Tool(HookEvents.PostToolUse, "t1", "Read", "a1"),
            Tool(HookEvents.PostToolUse, "t9", "Read", "never-seen"));

        s.Subagents.Should().ContainSingle().Which.IsRunning.Should().BeFalse();
    }

    [Fact]
    public void Subagent_events_move_the_subagent_and_the_main_agent_shows_delegating()
    {
        var s = Run(
            E(HookEvents.UserPromptSubmit),
            E(HookEvents.PreToolUse, "Agent", input: "{\"subagent_type\":\"Explore\"}"),
            E(HookEvents.SubagentStart, agent: "a1"),
            E(HookEvents.PreToolUse, "Read", agent: "a1", input: "{\"file_path\":\"x/App.cs\"}"));

        s.Main.Phase.Should().Be(AgentPhase.Delegating);
        s.Subagents.Should().ContainSingle(a => a.Id == "a1" && a.Type == "Explore" && a.Step.Text == "Reading App.cs");
        s.RunningSubagents.Should().Be(1);
    }

    [Fact]
    public void Interleaved_subagents_are_tracked_separately()
    {
        var s = Run(
            E(HookEvents.SubagentStart, agent: "a1"),
            E(HookEvents.SubagentStart, agent: "a2"),
            E(HookEvents.PreToolUse, "Grep", agent: "a2", input: "{\"pattern\":\"x\"}"),
            E(HookEvents.PreToolUse, "Edit", agent: "a1", input: "{\"file_path\":\"b.cs\"}"),
            new HookEvent(HookEvents.SubagentStop, "s1", "", AgentId: "a2", AgentType: "Explore", LastAssistantMessage: "found it"));

        s.Subagents.Single(a => a.Id == "a1").Phase.Should().Be(AgentPhase.Editing);
        var a2 = s.Subagents.Single(a => a.Id == "a2");
        a2.IsRunning.Should().BeFalse();
        a2.LastMessage.Should().Be("found it");
        s.RunningSubagents.Should().Be(1);
        s.Main.Step.Text.Should().Be("Delegating", "one helper is still running");
    }

    [Fact]
    public void Tasks_count_progress()
    {
        var s = Run(
            new HookEvent(HookEvents.TaskCreated, "s1", "", TaskId: "1", TaskSubject: "Parse"),
            new HookEvent(HookEvents.TaskCreated, "s1", "", TaskId: "2", TaskSubject: "Test"),
            new HookEvent(HookEvents.TaskCompleted, "s1", "", TaskId: "1"));

        s.Tasks.Should().HaveCount(2);
        s.TasksDone.Should().Be(1);
        s.Tasks[0].Subject.Should().Be("Parse");
    }

    [Fact]
    public void Stop_is_done_and_stop_failure_names_the_error()
    {
        Run(E(HookEvents.UserPromptSubmit), E(HookEvents.Stop)).Phase.Should().Be(AgentPhase.Done);

        var failed = Run(E(HookEvents.UserPromptSubmit), new HookEvent(HookEvents.StopFailure, "s1", "", Error: "rate_limit"));
        failed.Phase.Should().Be(AgentPhase.Failed);
        failed.Error.Should().Be("Rate limited");
    }

    [Fact]
    public void Notifications_flag_attention_and_idle()
    {
        Run(E(HookEvents.UserPromptSubmit), new HookEvent(HookEvents.Notification, "s1", "", NotificationType: "permission_prompt"))
            .Phase.Should().Be(AgentPhase.NeedsPermission);
        Run(E(HookEvents.Stop), new HookEvent(HookEvents.Notification, "s1", "", NotificationType: "idle_prompt"))
            .Phase.Should().Be(AgentPhase.Waiting);
    }

    [Fact]
    public void A_new_turn_clears_finished_helpers_and_completed_tasks()
    {
        var s = Run(
            E(HookEvents.SubagentStart, agent: "a1"),
            new HookEvent(HookEvents.SubagentStop, "s1", "", AgentId: "a1"),
            new HookEvent(HookEvents.TaskCreated, "s1", "", TaskId: "1", TaskSubject: "x"),
            new HookEvent(HookEvents.TaskCompleted, "s1", "", TaskId: "1"),
            E(HookEvents.Stop),
            E(HookEvents.UserPromptSubmit));

        s.Subagents.Should().BeEmpty();
        s.Tasks.Should().BeEmpty();
        s.TurnStartedAt.Should().Be(T0.AddSeconds(5));
    }

    [Fact]
    public void Compacting_shows_while_it_runs()
    {
        Run(new HookEvent(HookEvents.PreCompact, "s1", "", Trigger: "auto")).Phase.Should().Be(AgentPhase.Compacting);
        Run(new HookEvent(HookEvents.PreCompact, "s1", "", Trigger: "auto"), new HookEvent(HookEvents.PostCompact, "s1", "", Trigger: "auto"))
            .Phase.Should().Be(AgentPhase.Thinking);
    }

    [Fact]
    public void Session_end_removes_it() =>
        SessionTracker.Reduce(Run(E(HookEvents.Stop)), E(HookEvents.SessionEnd), T0).Should().BeNull();

    [Theory]
    [InlineData(@"C:\src\lintel\", "lintel")]
    [InlineData("/home/me/app", "app")]
    [InlineData(@"C:\", "Claude Code")]
    [InlineData("", "Claude Code")]
    public void Labels(string cwd, string label) => SessionTracker.LabelFor(cwd).Should().Be(label);
}
