using CommunityToolkit.Mvvm.ComponentModel;
using Notch.App.Hosting;
using Notch.Core.Agents;
using Notch.Core.Manager;
using Notch.Core.Reactive;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;

namespace Notch.App.ViewModels;

/// <summary>
/// The bridge between <see cref="IActivityManager"/>, which doesn't care about threads, and the UI, which does.
/// Snapshots come in on any thread, but <see cref="Snapshot"/> only changes on the UI thread. If a bunch arrive at
/// once, the UI just gets the latest. User input goes the other way, through the intent methods.
/// </summary>
public sealed partial class NotchViewModel : ObservableObject, IDisposable
{
    private readonly INotchIntents _intents;
    private readonly DispatcherQueue _dispatcher;
    private readonly ILogger _logger;
    private readonly AppWindows _windows;
    private readonly IDisposable _subscription;
    private NotchSnapshot _pending = NotchSnapshot.Hidden;
    private int _flushQueued;

    [ObservableProperty]
    public partial NotchSnapshot Snapshot { get; private set; } = NotchSnapshot.Hidden;

    /// <summary>
    /// What the mascot is up to, going by the current snapshot (set just before <see cref="Snapshot"/>).
    /// </summary>
    public Notch.Core.Mascot.MascotMood MascotMood { get; private set; }

    /// <summary>Whose character gets the mascot's slot: Claude (the mascot), or the Codex / Grok logo.</summary>
    public Notch.Core.Agents.AgentVendor MascotVendor { get; private set; }

    public NotchViewModel(IActivityManager manager, INotchIntents intents, AgentSessionViewModel claudeCode, AgentManagerViewModel agents, AppWindows windows, DispatcherQueue dispatcher, ILogger<NotchViewModel> logger)
    {
        _intents = intents;
        _windows = windows;
        ClaudeCode = claudeCode;
        Agents = agents;
        _logger = logger;
        _dispatcher = dispatcher;
        _subscription = manager.Snapshots.Subscribe(new DelegateObserver<NotchSnapshot>(OnSnapshot));
    }

    /// <summary>State for the agent views, kept up to date whenever an agent session is primary.</summary>
    public AgentSessionViewModel ClaudeCode { get; }

    /// <summary>The agent manager, kept up to date while it's showing.</summary>
    public AgentManagerViewModel Agents { get; }

    public void Hover() => _intents.Hover();

    public bool Swipe(int direction)
    {
        var moved = _intents.Swipe(direction);
        LogSwipe(_logger, direction, moved);
        return moved;
    }

    public void HoverEnd() => _intents.HoverEnd();

    public void Click() => _intents.Click();

    public void Hotkey() => _intents.Hotkey();

    /// <summary>Esc: from a session's detail back to the list, otherwise close.</summary>
    public void Escape()
    {
        if (Snapshot is not { State: NotchState.Expanded, Primary.State: AgentRosterState } || !Agents.Back())
        {
            _intents.Escape();
        }
    }

    public void OutsideClick() => _intents.OutsideClick();

    public void Scroll(int direction) => _intents.Scroll(direction);

    public void FullscreenChanged(bool isFullscreen) => _intents.FullscreenChanged(isFullscreen);

    /// <summary>Opens the agent list (the toolbar's Agents segment).</summary>
    public void OpenAgents() => _intents.Open(AgentRosterState.ActivityId);

    /// <summary>"Keep Claude on the notch": an empty notch rests small and doesn't hide.</summary>
    public void SetAlwaysShow(bool enabled) => _intents.SetAlwaysShow(enabled);

    /// <summary>The gear in Expanded: collapse the pill and open the settings window.</summary>
    public void OpenSettings()
    {
        _intents.Escape();
        _windows.OpenSettings();
    }

    public void Dispose() => _subscription.Dispose();

    private void OnSnapshot(NotchSnapshot snapshot)
    {
        Volatile.Write(ref _pending, snapshot);
        if (Interlocked.Exchange(ref _flushQueued, 1) == 0 && !_dispatcher.TryEnqueue(Flush))
        {
            Interlocked.Exchange(ref _flushQueued, 0); // dispatcher is shutting down
        }
    }

    private void Flush()
    {
        Interlocked.Exchange(ref _flushQueued, 0);
        var snapshot = Volatile.Read(ref _pending);

        // Update the activity view models first, so the views are up to date when the window measures again and morphs.
        ClaudeCode.Update(snapshot.Primary, snapshot.State);
        if (!ReferenceEquals(Volatile.Read(ref _pending), snapshot))
        {
            return; // that opened or folded the notch, so skip straight to it (its flush is queued) and this one never flashes up
        }

        Agents.Update(snapshot.Primary);
        MascotMood = Notch.Core.Mascot.MascotMoodRules.For(snapshot);
        MascotVendor = Notch.Core.Mascot.MascotMoodRules.VendorFor(snapshot);
        Snapshot = snapshot;
        LogSnapshot(_logger, snapshot.State, snapshot.Primary?.Id, snapshot.Secondary?.Id, snapshot.Others.Count);
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Snapshot: {State} primary={Primary} secondary={Secondary} others={Others}")]
    private static partial void LogSnapshot(ILogger logger, NotchState state, string? primary, string? secondary, int others);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Swipe {Direction}: moved={Moved}")]
    private static partial void LogSwipe(ILogger logger, int direction, bool moved);
}
