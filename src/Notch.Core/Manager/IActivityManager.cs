namespace Notch.Core.Manager;

/// <summary>The one place that decides what the pill shows.</summary>
public interface IActivityManager
{
    /// <summary>The stream of snapshots. If you subscribe, you get the current one right away.</summary>
    IObservable<NotchSnapshot> Snapshots { get; }
}
