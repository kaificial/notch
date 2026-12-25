using Notch.Core.Activities;
using Notch.Core.Agents;
using Microsoft.Extensions.Logging;

namespace Notch.Core.Manager;

/// <summary>
/// The one place that decides what the pill shows. It takes provider events, what the user does and what's going on
/// around us, and turns them into <see cref="NotchSnapshot"/>s.
/// </summary>
/// <remarks>
/// Thread-safe. Every input takes one lock, changes the state, runs <c>Advance</c> (expire deadlines, run the state
/// machine, schedule the next wake-up) and queues a snapshot. Snapshots go out after the lock is released, one at a
/// time and in order, so an observer can call back into the manager. All the timing comes from the
/// <see cref="TimeProvider"/> we're given, with one timer set for the earliest deadline.
/// </remarks>
public sealed partial class ActivityManager : IActivityManager, INotchIntents, IDisposable
{
    // Priority ranks (1 = highest). 0 means "can't be Primary/Secondary".
    private const int RankUrgent = 1;
    private const int RankBusyAgent = 2;
    private const int RankIdle = 3;

    private readonly Lock _gate = new();
    private readonly TimeProvider _time;
    private readonly NotchTimings _timings;
    private readonly ILogger _logger;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Queue<Delivery> _outbox = new();
    private readonly ITimer _wake;
    private readonly IDisposable _eventSubscription;

    private Subscription[] _subscribers = [];
    private NotchSnapshot _current = NotchSnapshot.Hidden;
    private NotchState _state = NotchState.Hidden;
    private long _sequence;
    private bool _draining;
    private bool _disposed;

    // What's come in so far.
    private bool _hovering;
    private bool _fullscreen;
    private bool _alwaysShow;   // an empty notch rests (with the mascot) and doesn't hide
    private DateTimeOffset? _hideUntil;

    // Deadlines. Null means "not waiting on this".
    private DateTimeOffset? _leaveDeadline;
    private DateTimeOffset? _idleDeadline;
    private DateTimeOffset? _suppressedPeekUntil;
    private DateTimeOffset? _pinUntil;

    // When something else gets to pick the primary.
    private string? _pinId;     // set by scrolling, runs out after NotchTimings.ManualPin
    private string? _freezeId;  // The primary while Expanded, so things don't change right under the user

    public ActivityManager(IObservable<ActivityEvent> events, TimeProvider time, NotchTimings timings, ILogger<ActivityManager>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(timings);

        _time = time;
        _timings = timings;
        _logger = (ILogger?)logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        _wake = time.CreateTimer(_ => OnWake(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        Snapshots = new SnapshotObservable(this);
        _eventSubscription = events.Subscribe(new EventObserver(this));
    }

    public IObservable<NotchSnapshot> Snapshots { get; }

    /// <summary>The latest snapshot.</summary>
    public NotchSnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    // ---- Intents ----

    public void Hover() => Run(_ =>
    {
        _hovering = true;
        switch (_state)
        {
            case NotchState.Peek:
                _leaveDeadline = null;
                break;
            case NotchState.Expanded:
                _idleDeadline = null; // the pointer is over it, so it's not idle
                break;
        }
    });

    public void HoverEnd() => Run(now =>
    {
        _hovering = false;
        switch (_state)
        {
            case NotchState.Peek:
                _leaveDeadline = now + _timings.PeekLeaveDelay;
                break;
            case NotchState.Expanded:
                ResetIdle(now);
                break;
        }
    });

    public void Click() => Run(now =>
    {
        if (IsSuppressed(now))
        {
            return;
        }

        switch (_state)
        {
            case NotchState.Compact:
            case NotchState.Peek:
                ExpandToTarget(now);
                break;
            case NotchState.Resting when ExpandTarget() is not null:
                ExpandToTarget(now);
                break;
            case NotchState.Expanded:
                ResetIdle(now);
                break;
        }
    });

    /// <summary>Expands onto <see cref="ExpandTarget"/>, or the primary if there isn't one.</summary>
    private void ExpandToTarget(DateTimeOffset now)
    {
        var target = ExpandTarget();
        EnterState(NotchState.Expanded, now);
        _freezeId = target ?? _freezeId;
    }

    /// <summary>
    /// A permission or question card that's waiting goes first, then the agent manager (which tells you if there are no
    /// sessions).
    /// </summary>
    private string? ExpandTarget()
    {
        if (Rank().Find(e => HasCard(e.Activity)) is { } card)
        {
            return card.Activity.Id;
        }

        return _entries.ContainsKey(AgentRosterState.ActivityId) ? AgentRosterState.ActivityId : null;
    }

    private static bool HasCard(Activity activity) => activity.State is IAgentState { Session.Pending: not null };

    public void Hotkey() => Run(now =>
    {
        if (IsSuppressed(now))
        {
            return;
        }

        switch (_state)
        {
            case NotchState.Compact:
            case NotchState.Peek:
                ExpandToTarget(now);
                break;
            case NotchState.Resting or NotchState.Hidden when ExpandTarget() is not null:
                ExpandToTarget(now); // nothing on the pill, but you can still open the agent manager
                break;
            case NotchState.Expanded:
                EnterState(NotchState.Compact, now);
                break;
        }
    });

    public void Open(string activityId) => Run(now =>
    {
        ArgumentNullException.ThrowIfNull(activityId);
        if (IsSuppressed(now) || !_entries.ContainsKey(activityId))
        {
            return;
        }

        if (_state == NotchState.Expanded && _freezeId == activityId)
        {
            EnterState(NotchState.Compact, now); // the same hotkey again closes it
            return;
        }

        EnterState(NotchState.Expanded, now);
        _freezeId = activityId; // shows even if it isn't in the running for the pill (a transient activity at rank 0)
    });

    public void Pin(string activityId) => Run(now =>
    {
        if (_entries.ContainsKey(activityId))
        {
            Pin(activityId, now);
        }
    });

    private void Pin(string activityId, DateTimeOffset now)
    {
        _pinId = activityId;
        _pinUntil = now + _timings.ManualPin;
    }

    public void Interacted() => Run(now =>
    {
        if (_state == NotchState.Expanded)
        {
            ResetIdle(now);
        }
    });

    public void Escape() => Run(now => CollapseIfExpanded(now));

    public void OutsideClick() => Run(now => CollapseIfExpanded(now));

    public bool Swipe(int direction)
    {
        var moved = false;
        Run(now =>
        {
            if (direction != 0 && !IsSuppressed(now) && _state is NotchState.Compact or NotchState.Peek)
            {
                moved = CyclePrimary(Math.Sign(direction), now, wrap: false);
            }
        });
        return moved;
    }

    public void Scroll(int direction) => Run(now =>
    {
        if (direction == 0 || IsSuppressed(now))
        {
            return;
        }

        switch (_state)
        {
            case NotchState.Expanded:
                ResetIdle(now); // scrolling inside Expanded scrolls the content, it doesn't cycle
                break;
            case NotchState.Compact:
            case NotchState.Peek:
                CyclePrimary(Math.Sign(direction), now, wrap: true);
                break;
        }
    });

    public void FullscreenChanged(bool isFullscreen) => Run(_ => _fullscreen = isFullscreen);

    public void UserHideUntil(DateTimeOffset? until) => Run(now => _hideUntil = until is { } u && u > now ? u : null);

    public void SetAlwaysShow(bool enabled) => Run(_ => _alwaysShow = enabled);

    public void Dispose()
    {
        Subscription[] subscribers;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            subscribers = _subscribers;
            _subscribers = [];
        }

        _eventSubscription.Dispose();
        _wake.Dispose();
        foreach (var s in subscribers)
        {
            if (!s.Disposed)
            {
                s.Observer.OnCompleted();
            }
        }
    }

    // ---- Plumbing ----

    /// <summary>
    /// Takes the lock, applies one input, works everything out again, then sends any queued snapshots.
    /// </summary>
    private void Run(Action<DateTimeOffset> mutate)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            var now = _time.GetUtcNow();
            mutate(now);
            Advance(now);
        }

        Drain();
    }

    private void OnWake() => Run(_ => { });

    private void OnProviderEvent(ActivityEvent evt) => Run(now => Apply(evt, now));

    private void CollapseIfExpanded(DateTimeOffset now)
    {
        if (_state == NotchState.Expanded)
        {
            EnterState(NotchState.Compact, now);
        }
    }

    /// <summary>Where a notch goes when it has nothing to show: resting with the mascot, or away.</summary>
    private NotchState EmptyState => _alwaysShow ? NotchState.Resting : NotchState.Hidden;

    private bool IsSuppressed(DateTimeOffset now) => _fullscreen || (_hideUntil is { } h && now < h);

    private void ResetIdle(DateTimeOffset now) => _idleDeadline = _hovering ? null : now + _timings.ExpandedIdle;

    // ---- Provider events ----

    private void Apply(ActivityEvent evt, DateTimeOffset now)
    {
        switch (evt)
        {
            case ActivityStarted s:
                Upsert(s.Activity, now);
                break;
            case ActivityUpdated u:
                Upsert(u.Activity, now);
                break;
            case ActivityEnded e:
                _entries.Remove(e.ActivityId);
                break;
        }
    }

    private void Upsert(Activity activity, DateTimeOffset now)
    {
        var existed = _entries.TryGetValue(activity.Id, out var entry);
        var wasUrgent = existed && entry!.Activity.IsUrgent;
        if (entry is null)
        {
            entry = new Entry(activity, ++_sequence);
            _entries[activity.Id] = entry;
        }
        else
        {
            entry.Activity = activity;
        }

        if (activity.IsUrgent && !wasUrgent)
        {
            _pinId = null;
            if (activity.Kind == ActivityKind.AgentSession && IsSuppressed(now))
            {
                _suppressedPeekUntil = now + _timings.SuppressedUrgentPeek;
            }
        }
    }

    // ---- Selection ----

    private static int RankOf(Entry e)
    {
        var activity = e.Activity;
        if (activity.IsUrgent)
        {
            return RankUrgent;
        }

        return activity.Kind switch
        {
            ActivityKind.AgentSession => activity.State is IAgentState { Session: var session } && session.Phase.IsBusy() ? RankBusyAgent : RankIdle,
            ActivityKind.AgentRoster => 0, // the agent manager, only when you open it
            ActivityKind.Media => 0, // always on the notch as the media controls
            _ => RankIdle,
        };
    }

    /// <summary>What could be Primary/Secondary, best first.</summary>
    private List<Entry> Rank()
    {
        var ranked = new List<(Entry Entry, int Rank)>(_entries.Count);
        foreach (var e in _entries.Values)
        {
            var rank = RankOf(e);
            if (rank != 0)
            {
                ranked.Add((e, rank));
            }
        }

        ranked.Sort(static (a, b) =>
        {
            if (a.Rank != b.Rank)
            {
                return a.Rank.CompareTo(b.Rank);
            }

            // Urgent: newest first. Everything else: in the order it arrived, so progress updates don't shuffle things
            // around.
            return a.Rank == RankUrgent
                ? CompareDescending(a.Entry, b.Entry)
                : a.Entry.Sequence.CompareTo(b.Entry.Sequence);
        });

        return [.. ranked.Select(r => r.Entry)];

        static int CompareDescending(Entry a, Entry b)
        {
            var byTime = b.Activity.UpdatedAt.CompareTo(a.Activity.UpdatedAt);
            return byTime != 0 ? byTime : b.Sequence.CompareTo(a.Sequence);
        }
    }

    /// <summary>
    /// While an agent is waiting on a permission or an answer and its card is open, it owns the notch. It never
    /// collapses for being idle while the user is reading or deciding.
    /// </summary>
    private bool RequestCardOpen() =>
        _state == NotchState.Expanded
        && _freezeId is not null
        && _entries.TryGetValue(_freezeId, out var open)
        && HasCard(open.Activity);

    /// <summary>
    /// Expanded only shows a session for its card. Without one (answered, or there never was one) the agent list takes
    /// over.
    /// </summary>
    private void ShowListWithoutCard(List<Entry> ranked)
    {
        if (_state == NotchState.Expanded
            && ChoosePrimary(ranked)?.Activity is { Kind: ActivityKind.AgentSession } shown && !HasCard(shown)
            && _entries.TryGetValue(AgentRosterState.ActivityId, out var list) && list.Activity.State is AgentRosterState { Items.Count: > 0 })
        {
            _freezeId = AgentRosterState.ActivityId;
        }
    }

    private Entry? ChoosePrimary(List<Entry> ranked)
    {
        if (_freezeId is not null && _entries.TryGetValue(_freezeId, out var frozen))
        {
            return frozen;
        }

        if (_pinId is not null)
        {
            var pinned = ranked.Find(e => e.Activity.Id == _pinId);
            if (pinned is not null)
            {
                return pinned;
            }
        }

        return ranked.Count > 0 ? ranked[0] : null;
    }

    /// <summary>Pins the next/previous candidate as Primary. False if nothing changed.</summary>
    private bool CyclePrimary(int step, DateTimeOffset now, bool wrap)
    {
        var ranked = Rank();
        var primary = ChoosePrimary(ranked);
        var index = primary is null ? -1 : ranked.IndexOf(primary);
        if (ranked.Count < 2 || index < 0)
        {
            return false;
        }

        var target = index + step;
        if (!wrap && (target < 0 || target >= ranked.Count))
        {
            return false; // the swipe hit the end, so the view rubber-bands
        }

        var next = ranked[(target + ranked.Count) % ranked.Count];
        Pin(next.Activity.Id, now);
        return true;
    }

    private NotchSnapshot BuildSnapshot(List<Entry> ranked)
    {
        if (_state == NotchState.Hidden)
        {
            return NotchSnapshot.Hidden;
        }

        if (_state == NotchState.Resting)
        {
            return NotchSnapshot.Resting;
        }

        var primary = ChoosePrimary(ranked);
        var secondary = ranked.Find(e => e != primary);
        var others = ranked.Where(e => e != primary && e != secondary).Select(e => e.Activity).ToArray();
        return new NotchSnapshot(_state, primary?.Activity, secondary?.Activity, others);
    }

    // ---- State machine ----

    /// <summary>
    /// Expires deadlines, runs the state machine, schedules the next wake-up, and queues a snapshot if something
    /// changed.
    /// </summary>
    private void Advance(DateTimeOffset now)
    {
        if (_hideUntil is { } hide && now >= hide)
        {
            _hideUntil = null;
        }

        var ranked = Rank();
        if (_pinId is not null && (_pinUntil is not { } pinEnd || now >= pinEnd || !_entries.ContainsKey(_pinId)))
        {
            _pinId = null;
            _pinUntil = null;
        }

        ShowListWithoutCard(ranked);
        var openedActivity = _state == NotchState.Expanded && _freezeId is not null && _entries.ContainsKey(_freezeId);
        var hasVisible = ranked.Count > 0 || openedActivity;
        if (IsSuppressed(now))
        {
            var urgentPeek = hasVisible && _suppressedPeekUntil is { } until && now < until;
            if (urgentPeek && _state != NotchState.Peek)
            {
                EnterState(NotchState.Peek, now);
            }
            else if (!urgentPeek && _state != NotchState.Hidden)
            {
                EnterState(NotchState.Hidden, now);
            }
        }
        else if (!hasVisible)
        {
            if (_state != EmptyState)
            {
                EnterState(EmptyState, now);
            }
        }
        else
        {
            if (_state is NotchState.Hidden or NotchState.Resting)
            {
                EnterState(NotchState.Compact, now);
            }

            switch (_state)
            {
                case NotchState.Peek when !_hovering && !(_leaveDeadline is { } leave && now < leave):
                    EnterState(NotchState.Compact, now);
                    break;

                case NotchState.Expanded when _idleDeadline is { } idle && now >= idle && !RequestCardOpen():
                    EnterState(NotchState.Compact, now);
                    if (ranked.Count == 0)
                    {
                        EnterState(EmptyState, now); // it was only up because you opened a transient activity
                    }

                    break;
            }
        }

        ScheduleWake(now);

        var snapshot = BuildSnapshot(ranked);
        if (!SameSnapshot(_current, snapshot))
        {
            _current = snapshot;
            _outbox.Enqueue(new Delivery(snapshot, _subscribers));
        }
    }

    private void EnterState(NotchState next, DateTimeOffset now)
    {
        _state = next;
        _leaveDeadline = null;
        _idleDeadline = null;
        _freezeId = null;

        switch (next)
        {
            case NotchState.Hidden:
                _hovering = false; // no window means no pointer events, so don't hang on to an old "over it"
                break;

            case NotchState.Expanded:
                _freezeId = ChoosePrimary(Rank())?.Activity.Id;
                ResetIdle(now);
                break;
        }
    }

    private void ScheduleWake(DateTimeOffset now)
    {
        DateTimeOffset? next = null;

        void Consider(DateTimeOffset? at)
        {
            if (at is { } t && t > now && (next is null || t < next))
            {
                next = t;
            }
        }

        Consider(_hideUntil);
        Consider(_suppressedPeekUntil);
        Consider(_leaveDeadline);
        Consider(_idleDeadline);
        Consider(_pinUntil);

        // Timers won't take due times past ~49 days, and "hide" from the tray means hide until MaxValue. Waking once a
        // day just reschedules, so we cap far-off deadlines and skip the special case.
        var due = next is { } at ? at - now : Timeout.InfiniteTimeSpan;
        if (due > MaxWakeDelay)
        {
            due = MaxWakeDelay;
        }

        _wake.Change(due, Timeout.InfiniteTimeSpan);
    }

    private static readonly TimeSpan MaxWakeDelay = TimeSpan.FromDays(1);

    private static bool SameSnapshot(NotchSnapshot a, NotchSnapshot b) =>
        a.State == b.State
        && Equals(a.Primary, b.Primary)
        && Equals(a.Secondary, b.Secondary)
        && a.Others.SequenceEqual(b.Others);

    // ---- Delivery ----

    /// <summary>Sends out queued snapshots outside the lock, one thread at a time, in order.</summary>
    private void Drain()
    {
        lock (_gate)
        {
            if (_draining)
            {
                return; // another thread is already on it and will pick up what we queued
            }

            _draining = true;
        }

        while (true)
        {
            Delivery delivery;
            lock (_gate)
            {
                if (!_outbox.TryDequeue(out delivery))
                {
                    _draining = false;
                    return;
                }
            }

            foreach (var target in delivery.Targets)
            {
                if (target.Disposed)
                {
                    continue;
                }

                try
                {
                    target.Observer.OnNext(delivery.Snapshot);
                }
                catch (Exception ex)
                {
                    LogObserverFailed(_logger, ex);
                }
            }
        }
    }

    private Subscription Subscribe(IObserver<NotchSnapshot> observer)
    {
        var subscription = new Subscription(this, observer);
        lock (_gate)
        {
            if (!_disposed)
            {
                _subscribers = [.. _subscribers, subscription];
                _outbox.Enqueue(new Delivery(_current, [subscription]));
            }
        }

        Drain();
        return subscription;
    }

    private void Unsubscribe(Subscription subscription)
    {
        lock (_gate)
        {
            _subscribers = [.. _subscribers.Where(s => !ReferenceEquals(s, subscription))];
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "A snapshot observer threw; ignoring it")]
    private static partial void LogObserverFailed(ILogger logger, Exception ex);

    // ---- Nested types ----

    private sealed class Entry(Activity activity, long sequence)
    {
        public Activity Activity { get; set; } = activity;

        /// <summary>The order it arrived in. Breaks ties within a rank.</summary>
        public long Sequence { get; } = sequence;
    }

    private readonly record struct Delivery(NotchSnapshot Snapshot, Subscription[] Targets);

    private sealed class Subscription(ActivityManager owner, IObserver<NotchSnapshot> observer) : IDisposable
    {
        public IObserver<NotchSnapshot> Observer { get; } = observer;

        public volatile bool Disposed;

        public void Dispose()
        {
            Disposed = true;
            owner.Unsubscribe(this);
        }
    }

    private sealed class SnapshotObservable(ActivityManager owner) : IObservable<NotchSnapshot>
    {
        public IDisposable Subscribe(IObserver<NotchSnapshot> observer)
        {
            ArgumentNullException.ThrowIfNull(observer);
            return owner.Subscribe(observer);
        }
    }

    private sealed class EventObserver(ActivityManager owner) : IObserver<ActivityEvent>
    {
        public void OnNext(ActivityEvent value) => owner.OnProviderEvent(value);

        public void OnError(Exception error)
        {
            // Provider failures are the supervisor's job. If the merged stream faults, that's a bug somewhere else.
            LogObserverFailed(owner._logger, error);
        }

        public void OnCompleted()
        {
        }
    }
}
