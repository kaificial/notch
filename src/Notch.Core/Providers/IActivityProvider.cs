using Notch.Core.Activities;

namespace Notch.Core.Providers;

/// <summary>Turns OS events into <see cref="ActivityEvent"/>s. Providers never touch UI.</summary>
public interface IActivityProvider
{
    ActivityKind Kind { get; }

    IObservable<ActivityEvent> Events { get; }

    /// <summary>False if the OS feature or permission this provider needs isn't there.</summary>
    bool IsAvailable { get; }

    Task StartAsync(CancellationToken ct);

    Task StopAsync(CancellationToken ct);

    Task ExecuteAsync(ActivityCommand command, CancellationToken ct);
}
