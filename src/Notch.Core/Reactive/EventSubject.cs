namespace Notch.Core.Reactive;

/// <summary>
/// A small thread-safe subject we wrote ourselves. Observers get called on the publisher's thread, outside any lock, so
/// they need to be thread-safe too. We use this and not System.Reactive so Core has no dependencies.
/// </summary>
public sealed class EventSubject<T> : IObservable<T>, IObserver<T>
{
    private readonly Lock _gate = new();
    private Subscription[] _subscribers = [];
    private bool _completed;
    private Exception? _error;

    public IDisposable Subscribe(IObserver<T> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        var subscription = new Subscription(this, observer);

        bool completed;
        Exception? error;
        lock (_gate)
        {
            completed = _completed;
            error = _error;
            if (!completed)
            {
                _subscribers = [.. _subscribers, subscription];
            }
        }

        if (completed)
        {
            if (error is null)
            {
                observer.OnCompleted();
            }
            else
            {
                observer.OnError(error);
            }
        }

        return subscription;
    }

    public void OnNext(T value)
    {
        foreach (var s in Volatile.Read(ref _subscribers))
        {
            if (!s.Disposed)
            {
                s.Observer.OnNext(value);
            }
        }
    }

    public void OnError(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var snapshot = Complete(error);
        foreach (var s in snapshot)
        {
            if (!s.Disposed)
            {
                s.Observer.OnError(error);
            }
        }
    }

    public void OnCompleted()
    {
        var snapshot = Complete(null);
        foreach (var s in snapshot)
        {
            if (!s.Disposed)
            {
                s.Observer.OnCompleted();
            }
        }
    }

    private Subscription[] Complete(Exception? error)
    {
        lock (_gate)
        {
            if (_completed)
            {
                return [];
            }

            _completed = true;
            _error = error;
            var snapshot = _subscribers;
            _subscribers = [];
            return snapshot;
        }
    }

    private void Remove(Subscription subscription)
    {
        lock (_gate)
        {
            _subscribers = [.. _subscribers.Where(s => !ReferenceEquals(s, subscription))];
        }
    }

    private sealed class Subscription(EventSubject<T> owner, IObserver<T> observer) : IDisposable
    {
        public IObserver<T> Observer { get; } = observer;

        public volatile bool Disposed;

        public void Dispose()
        {
            Disposed = true;
            owner.Remove(this);
        }
    }
}

/// <summary>Turns delegates into an <see cref="IObserver{T}"/>.</summary>
public sealed class DelegateObserver<T>(Action<T> onNext, Action<Exception>? onError = null, Action? onCompleted = null) : IObserver<T>
{
    public void OnNext(T value) => onNext(value);

    public void OnError(Exception error) => onError?.Invoke(error);

    public void OnCompleted() => onCompleted?.Invoke();
}
