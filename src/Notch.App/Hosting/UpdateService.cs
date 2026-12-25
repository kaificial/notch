using System.Globalization;
using System.Reflection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Notch.Core.Settings;
using Velopack;

namespace Notch.App.Hosting;

/// <summary>What the About page says about updates.</summary>
public enum UpdateStatus
{
    /// <summary>This build has no feed, so we don't check at all.</summary>
    Off,

    /// <summary>Running from a build folder and not a Velopack install, so there's nothing to update.</summary>
    NotInstalled,
    UpToDate,
    Checking,
    Downloading,

    /// <summary>An update is downloaded and goes in when Notch quits (or next time it starts).</summary>
    ReadyToRestart,
    Failed,
}

/// <summary>
/// Velopack updates. Shortly after launch, and then every six hours at most (<see cref="UpdateSchedule"/>), it asks the
/// feed for a newer release and downloads it in the background. It never restarts Notch. The update goes in when the
/// user quits (<see cref="ApplyOnExit"/>), or if that doesn't work out, Velopack does it on the next start. That way it
/// can never interrupt an agent's permission card. No feed (the default) means no network traffic at all. The feed
/// request is all we ever send, no telemetry.
/// </summary>
public sealed partial class UpdateService : BackgroundService
{
    /// <summary>
    /// The release feed (a folder of Velopack releases on a web server, or a GitHub Releases URL). Empty until we have
    /// one. A build can set it without touching code: <c>dotnet publish -p:NotchUpdateFeedUrl=https://…</c>.
    /// </summary>
    public const string DefaultFeedUrl = "";

    private static readonly string LastCheckFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Notch", "update-check.txt");

    private readonly ILogger<UpdateService> _logger;
    private readonly TimeProvider _time;
    private readonly UpdateManager? _manager;

    public UpdateService(ILogger<UpdateService> logger, TimeProvider time)
    {
        _logger = logger;
        _time = time;
        var feed = FeedUrl();
        if (UpdateSchedule.HasFeed(feed))
        {
            try
            {
                _manager = new UpdateManager(feed);
            }
#pragma warning disable CA1031 // A broken install or feed should never stop Notch from starting.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogFailed(_logger, ex);
            }
        }

        Version = _manager?.CurrentVersion?.ToString() ?? AssemblyVersion();
        Status = _manager switch
        {
            null => UpdateStatus.Off,
            { IsInstalled: false } => UpdateStatus.NotInstalled,
            { UpdatePendingRestart: not null } => UpdateStatus.ReadyToRestart,
            _ => UpdateStatus.UpToDate,
        };
    }

    /// <summary><see cref="Status"/> changed (on a background thread).</summary>
    public event EventHandler? StatusChanged;

    public UpdateStatus Status { get; private set; }

    /// <summary>The installed version ("1.4.0"), or the build's version if it isn't installed.</summary>
    public string Version { get; }

    /// <summary>
    /// Called as Notch quits. If an update is waiting, this starts Velopack's updater to put it in once we've exited,
    /// without restarting Notch. Never throws.
    /// </summary>
    public void ApplyOnExit()
    {
        try
        {
            if (_manager?.UpdatePendingRestart is { } pending)
            {
                var version = pending.Version?.ToString() ?? "?";
                LogApplying(_logger, version);
                _manager.WaitExitThenApplyUpdates(pending, silent: true, restart: false);
            }
        }
#pragma warning disable CA1031 // Quitting shouldn't fail because the updater wouldn't start. It tries again next time.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(_logger, ex);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_manager is not { IsInstalled: true } manager)
        {
            LogSkipped(_logger, Status);
            return;
        }

        var justStarted = true;
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = UpdateSchedule.DelayUntilNext(ReadLastCheck(), _time.GetUtcNow(), justStarted);
            justStarted = false;
            try
            {
                await Task.Delay(delay, _time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            await CheckOnceAsync(manager, stoppingToken);
        }
    }

    private async Task CheckOnceAsync(UpdateManager manager, CancellationToken token)
    {
        var wasReady = Status == UpdateStatus.ReadyToRestart;
        try
        {
            Set(UpdateStatus.Checking);
            var update = await manager.CheckForUpdatesAsync();
            WriteLastCheck(_time.GetUtcNow());
            if (update is null)
            {
                Set(wasReady ? UpdateStatus.ReadyToRestart : UpdateStatus.UpToDate);
                return;
            }

            var version = update.TargetFullRelease.Version?.ToString() ?? "?";
            LogDownloading(_logger, version);
            Set(UpdateStatus.Downloading);
            await manager.DownloadUpdatesAsync(update, null, token);
            LogReady(_logger, version);
            Set(UpdateStatus.ReadyToRestart);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Shutting down.
        }
#pragma warning disable CA1031 // Offline, feed down, disk full, whatever. Log it and try again at the next check.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(_logger, ex);
            Set(wasReady ? UpdateStatus.ReadyToRestart : UpdateStatus.Failed);
        }
    }

    private void Set(UpdateStatus status)
    {
        if (Status != status)
        {
            Status = status;
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// The feed: the build's <c>NotchUpdateFeedUrl</c> metadata if it's set, otherwise <see cref="DefaultFeedUrl"/>.
    /// </summary>
    private static string FeedUrl()
    {
        var fromBuild = typeof(UpdateService).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "NotchUpdateFeedUrl")?.Value;
        return string.IsNullOrWhiteSpace(fromBuild) ? DefaultFeedUrl : fromBuild.Trim();
    }

    private static string AssemblyVersion()
    {
        // "1.0.0+<commit sha>" comes from SourceLink, so show the version and a short commit.
        var info = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        var plus = info.IndexOf('+', StringComparison.Ordinal);
        var commit = plus >= 0 && info.Length > plus + 7 ? $" ({info.Substring(plus + 1, 7)})" : string.Empty;
        return (plus >= 0 ? info[..plus] : info) + commit;
    }

    private static DateTimeOffset? ReadLastCheck()
    {
        try
        {
            return File.Exists(LastCheckFile)
                && DateTimeOffset.TryParse(File.ReadAllText(LastCheckFile).Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
                ? at
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void WriteLastCheck(DateTimeOffset at)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LastCheckFile)!);
            File.WriteAllText(LastCheckFile, at.ToString("O", CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The next run checks a bit early, no harm done.
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Update checks off ({Status})")]
    private static partial void LogSkipped(ILogger logger, UpdateStatus status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Downloading update {Version}")]
    private static partial void LogDownloading(ILogger logger, string version);

    [LoggerMessage(Level = LogLevel.Information, Message = "Update {Version} downloaded; it applies when Notch quits")]
    private static partial void LogReady(ILogger logger, string version);

    [LoggerMessage(Level = LogLevel.Information, Message = "Applying update {Version} after exit (no restart)")]
    private static partial void LogApplying(ILogger logger, string version);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Update check failed")]
    private static partial void LogFailed(ILogger logger, Exception ex);
}
