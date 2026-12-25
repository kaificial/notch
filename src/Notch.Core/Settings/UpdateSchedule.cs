namespace Notch.Core.Settings;

/// <summary>
/// When the App checks for updates: shortly after startup, then once every <see cref="Interval"/> at most. Checks from
/// earlier runs count too (we keep the last check time on disk), so restarting a lot doesn't hit the feed more.
/// </summary>
public static class UpdateSchedule
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    /// <summary>The first check waits this long after launch, so it doesn't get in the way of startup.</summary>
    public static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);

    /// <summary>How long to wait for the next check, given the last one (null: never checked).</summary>
    public static TimeSpan DelayUntilNext(DateTimeOffset? lastCheck, DateTimeOffset now, bool justStarted)
    {
        var floor = justStarted ? StartupDelay : TimeSpan.Zero;
        if (lastCheck is not { } last || last > now)
        {
            return floor; // never checked, or the clock went backwards, so check (after the startup delay)
        }

        var due = last + Interval - now;
        return due > floor ? due : floor;
    }

    /// <summary>Is there an update feed? That's a full http(s) URL or a local folder.</summary>
    public static bool HasFeed(string? url) =>
        !string.IsNullOrWhiteSpace(url)
        && (Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp || uri.IsFile));
}
