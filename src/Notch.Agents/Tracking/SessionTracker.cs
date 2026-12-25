using Notch.Core.Agents;
using Notch.Core.Collections;
using Notch.Agents.Hooks;

namespace Notch.Agents.Tracking;

/// <summary>
/// The session state machine, as a pure reducer: (session, hook event, now) → session, or null once the session is
/// over. The provider sets pending requests, not this, because they last exactly as long as a held HTTP request.
/// </summary>
public static class SessionTracker
{
    public static AgentSession? Reduce(AgentSession? session, HookEvent e, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Name == HookEvents.SessionEnd)
        {
            return null;
        }

        // Usually this is SessionStart, but Notch might have started halfway through a session.
        var joined = session is null;
        session ??= Start(e, now);
        session = session with
        {
            UpdatedAt = now,
            Title = e.SessionTitle ?? session.Title,
            Cwd = session.Cwd.Length == 0 && e.Cwd.Length > 0 ? e.Cwd : session.Cwd,
            Label = session.Label.Length == 0 ? LabelFor(e.Cwd, e.Vendor) : session.Label,
        };

        // Things that happen inside a subagent move that subagent, not the main agent.
        if (e.AgentId is { Length: > 0 } agentId && e.Name is not (HookEvents.SubagentStart or HookEvents.SubagentStop))
        {
            return ReduceSubagent(session, agentId, e, now);
        }

        return e.Name switch
        {
            HookEvents.UserPromptSubmit => NewTurn(session, now),
            HookEvents.PreToolUse when e.ToolName is { } tool => Remember(Main(session, ToolClassifier.Step(tool, e.ToolInput, now), e.ToolUseId), null),
            HookEvents.PostToolUse or HookEvents.PostToolUseFailure when joined || Ends(session.Main, e) => Main(session, Thinking(now)),
            HookEvents.Notification => Notify(session, e, now),
            HookEvents.SubagentStart when e.AgentId is { Length: > 0 } id => UpsertSubagent(session, id, e.AgentType, new AgentStep(AgentPhase.Thinking, "Starting", now), now),
            HookEvents.SubagentStop when e.AgentId is { Length: > 0 } id => FinishSubagent(session, id, e, now),
            HookEvents.TaskCreated when e.TaskId is { Length: > 0 } id => SetTask(session, id, e.TaskSubject, done: false),
            HookEvents.TaskCompleted when e.TaskId is { Length: > 0 } id => SetTask(session, id, e.TaskSubject, done: true),
            HookEvents.Stop => Finished(session, e, now),
            HookEvents.StopFailure => Main(session, new AgentStep(AgentPhase.Failed, ErrorText(e.Error), now)) with
            {
                Error = ErrorText(e.Error),
                StopRequested = false,
            },
            HookEvents.Interrupt => Main(session, new AgentStep(AgentPhase.Idle, "Interrupted", now)) with { StopRequested = false },
            HookEvents.PreCompact => Main(session, new AgentStep(AgentPhase.Compacting, "Compacting", now)),
            HookEvents.PostCompact => Main(session, e.Trigger == "manual" ? new AgentStep(AgentPhase.Idle, "Ready", now) : Thinking(now)),
            _ => session,
        };
    }

    /// <summary>The folder name from <paramref name="cwd"/>, or the agent's name if there isn't one.</summary>
    public static string LabelFor(string cwd, AgentVendor vendor = AgentVendor.Claude)
    {
        var trimmed = cwd.TrimEnd('/', '\\');
        var slash = trimmed.LastIndexOfAny(['/', '\\']);
        var name = slash >= 0 ? trimmed[(slash + 1)..] : trimmed;
        return name.Length > 0 && !name.EndsWith(':') ? name : Adapters.AgentNames.For(vendor);
    }

    /// <summary>What a StopFailure error means, in plain words.</summary>
    public static string ErrorText(string? error) => error switch
    {
        "rate_limit" => "Rate limited",
        "authentication_failed" or "oauth_org_not_allowed" => "Signed out",
        "account_on_hold" => "Account on hold",
        "billing_error" => "Billing problem",
        "invalid_request" => "Request rejected",
        "model_not_found" => "Model not found",
        "server_error" => "Claude is having trouble",
        "max_output_tokens" => "Reply too long",
        "cloud_credential_error" => "Cloud sign-in failed",
        _ => "Stopped with an error",
    };

    private static AgentSession Start(HookEvent e, DateTimeOffset now) => new(
        e.SessionId,
        LabelFor(e.Cwd, e.Vendor),
        e.Cwd,
        e.SessionTitle,
        new AgentNode(AgentNode.MainId, null, new AgentStep(AgentPhase.Idle, "Ready", now), now),
        new EquatableList<AgentNode>([]),
        new EquatableList<AgentTask>([]),
        Pending: null,
        Error: null,
        StartedAt: now,
        TurnStartedAt: now,
        UpdatedAt: now,
        Vendor: e.Vendor);

    private static AgentSession Finished(AgentSession s, HookEvent e, DateTimeOffset now)
    {
        s = Main(s, new AgentStep(AgentPhase.Done, "Done", now)) with { StopRequested = false };
        return s with { Main = s.Main with { LastMessage = e.LastAssistantMessage ?? s.Main.LastMessage } };
    }

    /// <summary>Adds the step the main agent (null) or a subagent just started to the session's history.</summary>
    private static AgentSession Remember(AgentSession s, AgentNode? subagent)
    {
        var step = new AgentPastStep(subagent?.Type, (subagent ?? s.Main).Step);
        return s with { Recent = new EquatableList<AgentPastStep>(s.Recent.Append(step).TakeLast(AgentSession.RecentLimit)) };
    }

    private static AgentStep Thinking(DateTimeOffset now) => new(AgentPhase.Thinking, "Thinking", now);

    private static AgentSession NewTurn(AgentSession s, DateTimeOffset now) => Main(s, Thinking(now)) with
    {
        TurnStartedAt = now,
        Error = null,
        StopRequested = false,
        Subagents = new EquatableList<AgentNode>(s.Subagents.Where(a => a.IsRunning)), // last turn's helpers are done, so out they go
        Tasks = s.Tasks.Count > 0 && s.Tasks.All(t => t.Done) ? new EquatableList<AgentTask>([]) : s.Tasks,
    };

    /// <summary>
    /// Moves the main agent to a step. <paramref name="toolUseId"/> is the tool call it's about, if there is one.
    /// </summary>
    private static AgentSession Main(AgentSession s, AgentStep step, string? toolUseId = null) =>
        s with { Main = s.Main with { Step = step, ToolUseId = toolUseId } };

    /// <summary>
    /// Does this after-tool event end the step <paramref name="node"/> is showing? It can turn up late
    /// (<see cref="HookEvents.IsAfterTool"/>), when the agent is already on its next tool or finished, and then it
    /// changes nothing. Agents that don't name their tool calls send these in order.
    /// </summary>
    private static bool Ends(AgentNode node, HookEvent e) => e.ToolUseId is null || e.ToolUseId == node.ToolUseId;

    private static AgentSession Notify(AgentSession s, HookEvent e, DateTimeOffset now) => e.NotificationType switch
    {
        // A held card already shows the request. These cover "approve from notch" being off, or Notch showing up late.
        "permission_prompt" when s.Pending is null => Main(s, new AgentStep(AgentPhase.NeedsPermission, "Waiting for permission", now), s.Main.ToolUseId),
        "agent_needs_input" or "elicitation_dialog" or "elicitation_url_dialog" when s.Pending is null =>
            Main(s, new AgentStep(AgentPhase.NeedsAnswer, "Has a question", now), s.Main.ToolUseId),
        "idle_prompt" when s.Main.Phase is not (AgentPhase.Failed or AgentPhase.NeedsPermission or AgentPhase.NeedsAnswer) =>
            Main(s, new AgentStep(AgentPhase.Waiting, "Waiting for you", now)),
        _ => s,
    };

    private static AgentSession ReduceSubagent(AgentSession s, string agentId, HookEvent e, DateTimeOffset now)
    {
        var node = s.Subagents.FirstOrDefault(a => a.Id == agentId);
        if (HookEvents.IsAfterTool(e.Name) && (node is null ? e.ToolUseId is not null : !node.IsRunning || !Ends(node, e)))
        {
            return s;
        }

        var step = e.Name switch
        {
            HookEvents.PreToolUse when e.ToolName is { } tool => ToolClassifier.Step(tool, e.ToolInput, now),
            HookEvents.PostToolUse or HookEvents.PostToolUseFailure => Thinking(now),
            HookEvents.Notification when e.NotificationType == "permission_prompt" => new AgentStep(AgentPhase.NeedsPermission, "Waiting for permission", now),
            _ => null,
        };

        if (e.Name is HookEvents.TaskCreated or HookEvents.TaskCompleted && e.TaskId is { Length: > 0 } taskId)
        {
            s = SetTask(s, taskId, e.TaskSubject, e.Name == HookEvents.TaskCompleted);
        }

        var toolUseId = e.Name switch
        {
            HookEvents.PreToolUse => e.ToolUseId,
            HookEvents.Notification => node?.ToolUseId,
            _ => null,
        };
        if (step is null)
        {
            return s;
        }

        s = UpsertSubagent(s, agentId, e.AgentType, step, now, toolUseId);
        return e.Name == HookEvents.PreToolUse ? Remember(s, s.Subagents.First(a => a.Id == agentId)) : s;
    }

    private static AgentSession UpsertSubagent(AgentSession s, string id, string? type, AgentStep step, DateTimeOffset now, string? toolUseId = null)
    {
        var list = s.Subagents.ToList();
        var i = list.FindIndex(a => a.Id == id);
        if (i < 0)
        {
            list.Add(new AgentNode(id, type ?? "Agent", step, now, ToolUseId: toolUseId));
        }
        else
        {
            list[i] = list[i] with { Step = step, Type = list[i].Type ?? type, EndedAt = null, ToolUseId = toolUseId };
        }

        return Delegating(s with { Subagents = new EquatableList<AgentNode>(list) }, now);
    }

    private static AgentSession FinishSubagent(AgentSession s, string id, HookEvent e, DateTimeOffset now)
    {
        var list = s.Subagents.ToList();
        var i = list.FindIndex(a => a.Id == id);
        if (i < 0)
        {
            return s; // we never saw it start, so it's one of the agent's internal helpers (Claude Code sends these for its own)
        }

        var done = new AgentStep(AgentPhase.Done, "Done", now);
        list[i] = list[i] with { Step = done, EndedAt = now, ToolUseId = null, LastMessage = e.LastAssistantMessage ?? list[i].LastMessage };

        s = s with { Subagents = new EquatableList<AgentNode>(list) };
        if (s.Main.Phase != AgentPhase.Delegating)
        {
            return s;
        }

        // Keep "Delegating to N agents" honest. When the last helper finishes, it's back to the main agent thinking.
        return s.RunningSubagents > 0 ? Delegating(Main(s, Thinking(now)), now) : Main(s, Thinking(now));
    }

    /// <summary>
    /// While a helper runs and the main agent is just waiting on it, the main agent shows Delegating.
    /// </summary>
    private static AgentSession Delegating(AgentSession s, DateTimeOffset now) =>
        s.Main.Phase is AgentPhase.Thinking or AgentPhase.Idle or AgentPhase.Done or AgentPhase.Waiting && s.RunningSubagents > 0
            ? Main(s, new AgentStep(AgentPhase.Delegating, s.RunningSubagents == 1 ? "Delegating" : $"Delegating to {s.RunningSubagents} agents", now), s.Main.ToolUseId)
            : s;

    private static AgentSession SetTask(AgentSession s, string id, string? subject, bool done)
    {
        var list = s.Tasks.ToList();
        var i = list.FindIndex(t => t.Id == id);
        if (i < 0)
        {
            list.Add(new AgentTask(id, subject ?? "Task", done));
        }
        else
        {
            list[i] = list[i] with { Done = done, Subject = subject ?? list[i].Subject };
        }

        return s with { Tasks = new EquatableList<AgentTask>(list) };
    }
}
