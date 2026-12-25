using System.Text.Json.Nodes;
using Notch.Agents.Adapters;
using Notch.Agents.Hooks;
using Notch.Core.Agents;

namespace Notch.Agents.Requests;

/// <summary>What the user picked on a card.</summary>
public abstract record UserDecision
{
    public static UserDecision Allow { get; } = new AllowDecision(ForSession: false);

    public static UserDecision AllowForSession { get; } = new AllowDecision(ForSession: true);

    public static UserDecision Deny { get; } = new DenyDecision();

    /// <summary>Back to the terminal: reply empty and Claude Code shows its own prompt.</summary>
    public static UserDecision Terminal { get; } = new TerminalDecision();

    /// <summary>The user stopped the session, so reply <c>continue: false</c>.</summary>
    public static UserDecision Stop { get; } = new StopDecision();

    public static UserDecision Answer(IReadOnlyDictionary<string, string> answers) => new AnswerDecision(answers);
}

public sealed record StopDecision : UserDecision;

public sealed record AllowDecision(bool ForSession) : UserDecision;

public sealed record DenyDecision : UserDecision;

public sealed record TerminalDecision : UserDecision;

public sealed record AnswerDecision(IReadOnlyDictionary<string, string> Answers) : UserDecision;

/// <summary>
/// Holds on to a hook's HTTP response while its card is on the notch, then turns the user's choice into the reply. A
/// timeout, a cancelled request (Claude Code gave up, or the terminal answered first) and "Terminal" all reply empty.
/// <b>Nothing is ever allowed without a click.</b> Thread-safe.
/// </summary>
public sealed class RequestBroker(TimeProvider time)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Held> _held = new(StringComparer.Ordinal);

    /// <summary>How many requests we're holding right now.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _held.Count;
            }
        }
    }

    /// <summary>
    /// Holds a permission request until the user decides, <paramref name="wait"/> runs out or the hook gets cancelled.
    /// </summary>
    /// <returns>The reply body, or null for an empty 200.</returns>
    public async Task<string?> HoldPermissionAsync(string sessionId, PermissionAsk ask, TimeSpan wait, IHookReplies replies, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ask);
        ArgumentNullException.ThrowIfNull(replies);
        var decision = await HoldAsync(sessionId, ask.Id, wait, ct).ConfigureAwait(false);
        return decision switch
        {
            AllowDecision { ForSession: true } when ask.CanAllowForSession => replies.PermissionAllow(ask.ToolName),
            AllowDecision => replies.PermissionAllow(),
            DenyDecision => replies.PermissionDeny(),
            StopDecision => replies.StopSession(HookEvents.PermissionRequest) ?? replies.PermissionDeny(),
            _ => null,
        };
    }

    /// <summary>
    /// Holds an AskUserQuestion call until the user answers, <paramref name="wait"/> runs out or it gets cancelled.
    /// </summary>
    public async Task<string?> HoldQuestionAsync(string sessionId, QuestionAsk ask, JsonObject originalInput, TimeSpan wait, IHookReplies replies, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ask);
        ArgumentNullException.ThrowIfNull(originalInput);
        ArgumentNullException.ThrowIfNull(replies);
        var decision = await HoldAsync(sessionId, ask.Id, wait, ct).ConfigureAwait(false);
        return decision switch
        {
            AnswerDecision { Answers.Count: > 0 } answer => replies.QuestionAnswer(originalInput, answer.Answers),
            StopDecision => replies.StopSession(HookEvents.PreToolUse),
            _ => null,
        };
    }

    /// <summary>
    /// Passes on the user's choice. False if we're not holding that request any more (already answered, or timed out).
    /// </summary>
    public bool Resolve(string requestId, UserDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        Held? held;
        lock (_gate)
        {
            if (!_held.TryGetValue(requestId, out held))
            {
                return false;
            }
        }

        return held.Decision.TrySetResult(decision);
    }

    /// <summary>
    /// Answers every request we're holding for a session with <paramref name="decision"/> (by default, back to the
    /// terminal).
    /// </summary>
    public void ReleaseSession(string sessionId, UserDecision? decision = null)
    {
        List<Held> list;
        lock (_gate)
        {
            list = [.. _held.Values.Where(h => h.SessionId == sessionId)];
        }

        foreach (var held in list)
        {
            held.Decision.TrySetResult(decision ?? UserDecision.Terminal);
        }
    }

    private async Task<UserDecision> HoldAsync(string sessionId, string requestId, TimeSpan wait, CancellationToken ct)
    {
        var held = new Held(sessionId, new TaskCompletionSource<UserDecision>(TaskCreationOptions.RunContinuationsAsynchronously));
        lock (_gate)
        {
            _held[requestId] = held;
        }

        try
        {
            return await held.Decision.Task.WaitAsync(wait, time, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return UserDecision.Terminal; // never allow on timeout
        }
        catch (OperationCanceledException)
        {
            return UserDecision.Terminal;
        }
        finally
        {
            lock (_gate)
            {
                _held.Remove(requestId);
            }
        }
    }

    private sealed record Held(string SessionId, TaskCompletionSource<UserDecision> Decision);
}
