#if DEBUG
using Notch.Core.Manager;
using Notch.Core.Providers;
using Microsoft.Extensions.Logging;

namespace Notch.App.Debug;

/// <summary>
/// A debug-only hotkey menu (Ctrl+Alt+Shift + key) for fake agent sessions, requests and environment signals, so you
/// can poke at priority, split and the state machine by hand. The window registers the hotkeys and passes WM_HOTKEY to
/// <see cref="Invoke"/>. The list goes in the log at startup, and again on Ctrl+Alt+Shift+M.
/// </summary>
internal sealed partial class FakeActivityMenu
{
    public const int FirstHotkeyId = 0x4600;
    private static readonly TimeSpan HideLength = TimeSpan.FromMinutes(1);

    private readonly INotchIntents _intents;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Notch.Agents.AgentProvider? _claudeCode;
    private readonly ViewModels.AgentSessionViewModel _claudeCodeView;
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _dispatcher;
    private CancellationTokenSource? _run;
    private bool _fullscreen;
    private bool _crowd;
    private bool _hidden;

    public FakeActivityMenu(IEnumerable<IActivityProvider> providers, INotchIntents intents, TimeProvider time, ViewModels.AgentSessionViewModel claudeCodeView, Microsoft.UI.Dispatching.DispatcherQueue dispatcher, ILogger<FakeActivityMenu> logger)
    {
        _claudeCodeView = claudeCodeView;
        _dispatcher = dispatcher;
        _intents = intents;
        _time = time;
        _logger = logger;

        _claudeCode = providers.OfType<Notch.Agents.AgentProvider>().FirstOrDefault();

        Items =
        [
            new('F', "Pretend a fullscreen app is on/off", ToggleFullscreen),
            new('H', "Hide for 1 minute on/off", ToggleHide),
            new('C', "Claude Code: play a ~26 s fake session (every agent state, mood and glyph; answers its own cards; again = stop)", () => TogglePlay(FakeClaudeCodeSession.Script, [FakeClaudeCodeSession.Script[^1]])),
            new('A', "Claude Code: fake permission request (risky git push; answer on the notch)", () => FakeClaudeCodeHold(FakeClaudeCodeSession.Permission)),
            new('Q', "Claude Code: fake AskUserQuestion (2 questions; answer on the notch)", () => FakeClaudeCodeHold(FakeClaudeCodeSession.Question)),
            new('M', "Log this menu", LogMenu),
            new('S', "Agents: four fake sessions across Claude Code, Codex and Grok (again = end them)", ToggleCrowd),
            new('D', "Characters: Claude, Codex, then Grok, one at a time through every mood and glyph, ~80 s (again = stop)",
                () => TogglePlay(FakeClaudeCodeSession.Showcase, FakeClaudeCodeSession.ShowcaseEnd, vendor => _intents.Pin(Notch.Agents.AgentProvider.ActivityIdFor(vendor, FakeClaudeCodeSession.ShowcaseSession(vendor))))),
        ];
    }

    public IReadOnlyList<FakeMenuItem> Items { get; }

    /// <summary>Runs the menu item for a WM_HOTKEY id. False if the id isn't ours.</summary>
    public bool Invoke(int hotkeyId)
    {
        var index = hotkeyId - FirstHotkeyId;
        if (index < 0 || index >= Items.Count)
        {
            return false;
        }

        Items[index].Run();
        return true;
    }

    /// <summary>
    /// Plays a script through the real provider (no HTTP, no settings.json), pausing between hooks and waiting on held
    /// ones until they're answered on the notch. Pressing it again (or another script's key) stops the run and sends
    /// <paramref name="end"/>. <paramref name="played"/> runs after each hook, with its vendor.
    /// </summary>
    private void TogglePlay(IReadOnlyList<FakeHook> script, IReadOnlyList<FakeHook> end, Action<Notch.Core.Agents.AgentVendor>? played = null)
    {
        if (_claudeCode is null)
        {
            return;
        }

        if (_run is { } running)
        {
            _run = null;
            running.Cancel();
            return;
        }

        var cts = new CancellationTokenSource();
        _run = cts;
        var provider = _claudeCode;
        _ = Task.Run(async () =>
        {
            try
            {
                foreach (var hook in script)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    if (hook.Held)
                    {
                        // The card stays up while the demo answers it like a click would. If the answer never lands
                        // (say you closed the card), a safety timeout hands it back.
                        using var safety = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                        safety.CancelAfter(TimeSpan.FromSeconds(10));
                        var held = provider.ReplayAsync(hook.Name, hook.Body, ct: safety.Token);
                        await AnswerAsync(hook.Answer, cts.Token);
                        LogFakeReply(_logger, hook.Name, await held ?? "(empty: back to the terminal)");
                    }
                    else
                    {
                        await provider.ReplayAsync(hook.Name, hook.Body, hook.Vendor, cts.Token);
                    }

                    played?.Invoke(hook.Vendor);

                    if (hook.PauseMs > 0)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(hook.PauseMs), _time, cts.Token);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                foreach (var hook in end)
                {
                    await provider.ReplayAsync(hook.Name, hook.Body, hook.Vendor);
                }
            }
            finally
            {
                if (ReferenceEquals(_run, cts))
                {
                    _run = null;
                }

                cts.Dispose();
            }
        });
    }

    /// <summary>
    /// Fills the agent manager with <see cref="FakeClaudeCodeSession.Crowd"/>, or ends those sessions.
    /// </summary>
    private void ToggleCrowd()
    {
        if (_claudeCode is not { } provider)
        {
            return;
        }

        _crowd = !_crowd;
        var hooks = _crowd ? FakeClaudeCodeSession.Crowd : FakeClaudeCodeSession.CrowdEnd;
        _ = Task.Run(async () =>
        {
            foreach (var hook in hooks)
            {
                await provider.ReplayAsync(hook.Name, hook.Body, hook.Vendor);
            }
        });
    }

    /// <summary>
    /// Answers the demo's card through the real view model, on the UI thread, just like clicking would. For the risky
    /// permission that's Allow, then "Allow anyway". For the question it's an option on page 1, then two ticks and
    /// Submit on page 2.
    /// </summary>
    private async Task AnswerAsync(FakeAnswer answer, CancellationToken ct)
    {
        (int WaitMs, Action<ViewModels.AgentSessionViewModel> Click)[] clicks = answer switch
        {
            FakeAnswer.Permission => [(1800, v => v.AllowCommand.Execute(null)), (900, v => v.AllowCommand.Execute(null))],
            FakeAnswer.Question => [(2000, v => Choose(v, 0)), (1400, v => Choose(v, 0)), (400, v => Choose(v, 2)), (800, v => v.SubmitCommand.Execute(null))],
            _ => [],
        };
        foreach (var (wait, click) in clicks)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(wait), _time, ct);
            _dispatcher.TryEnqueue(() => click(_claudeCodeView));
        }

        static void Choose(ViewModels.AgentSessionViewModel v, int index)
        {
            if (index < v.Options.Count)
            {
                v.ChooseCommand.Execute(v.Options[index]);
            }
        }
    }

    /// <summary>A held request. We log the reply once the card is answered (or it times out to the terminal).</summary>
    private void FakeClaudeCodeHold(FakeHook hook)
    {
        if (_claudeCode is null)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            var reply = await _claudeCode.ReplayAsync(hook.Name, hook.Body);
            LogFakeReply(_logger, hook.Name, reply ?? "(empty: back to the terminal)");
        });
    }

    public void LogMenu()
    {
        foreach (var item in Items)
        {
            LogItem(_logger, item.Key, item.Label);
        }
    }

    private void ToggleFullscreen()
    {
        _fullscreen = !_fullscreen;
        _intents.FullscreenChanged(_fullscreen);
    }

    private void ToggleHide()
    {
        _hidden = !_hidden;
        _intents.UserHideUntil(_hidden ? _time.GetUtcNow() + HideLength : null);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Fake Claude Code {Event} replied: {Reply}")]
    private static partial void LogFakeReply(ILogger logger, string @event, string reply);

    [LoggerMessage(Level = LogLevel.Information, Message = "Fake activity menu: Ctrl+Alt+Shift+{Key} = {Label}")]
    private static partial void LogItem(ILogger logger, char key, string label);
}

internal sealed record FakeMenuItem(char Key, string Label, Action Run);
#endif
