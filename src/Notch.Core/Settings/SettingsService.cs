using System.Text.Json;
using System.Text.Json.Nodes;
using Notch.Core.Reactive;
using Microsoft.Extensions.Logging;

namespace Notch.Core.Settings;

/// <summary>A settings change: the value before and after one <see cref="SettingsService.Update"/>.</summary>
public sealed record SettingsChange(NotchSettings Old, NotchSettings New);

/// <summary>
/// Looks after the current <see cref="NotchSettings"/>. It loads settings.json once, hands out the current value,
/// announces changes, and writes them back after things go quiet, so dragging a slider or flipping a bunch of toggles
/// is only one write. Thread-safe. <see cref="Changes"/> observers run on whatever thread called <see cref="Update"/>.
/// </summary>
public sealed partial class SettingsService : IAsyncDisposable
{
    /// <summary>How long things have to be quiet before we write to disk.</summary>
    public static readonly TimeSpan WriteDelay = TimeSpan.FromMilliseconds(500);

    private readonly Lock _gate = new();
    private readonly ISettingsStorage _storage;
    private readonly ILogger _logger;
    private readonly ITimer _writeTimer;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly EventSubject<SettingsChange> _changes = new();
    private NotchSettings _current;
    private bool _dirty;

    private SettingsService(ISettingsStorage storage, TimeProvider time, ILogger logger, NotchSettings initial, bool readOnly)
    {
        _storage = storage;
        _logger = logger;
        _current = initial;
        IsReadOnly = readOnly;
        _writeTimer = time.CreateTimer(_ => _ = WriteIfDirtyAsync(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public NotchSettings Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <summary>
    /// True if a newer Notch wrote the file. Changes still work for this session, but we don't save them, so we never
    /// lose the newer version's keys.
    /// </summary>
    public bool IsReadOnly { get; }

    /// <summary>Something actually changed in an update.</summary>
    public IObservable<SettingsChange> Changes => _changes;

    /// <summary>
    /// Reads and validates settings. A missing or broken file never throws, you just get the defaults.
    /// </summary>
    public static async Task<SettingsService> LoadAsync(ISettingsStorage storage, TimeProvider time, ILogger logger, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);

        string? text;
        try
        {
            text = await storage.ReadAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogReadFailed(logger, ex);
            return new SettingsService(storage, time, logger, NotchSettings.Default, readOnly: false);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            LogDefaults(logger);
            return new SettingsService(storage, time, logger, NotchSettings.Default, readOnly: false);
        }

        JsonObject? root;
        try
        {
            root = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject;
        }
        catch (JsonException)
        {
            root = null;
        }

        if (root is null)
        {
            LogCorrupt(logger);
            try
            {
                await storage.QuarantineAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogReadFailed(logger, ex);
            }

            return new SettingsService(storage, time, logger, NotchSettings.Default, readOnly: false);
        }

        var version = SettingsSerializer.ReadVersion(root);
        var newer = version > SettingsSerializer.CurrentVersion;
        if (newer)
        {
            LogNewerVersion(logger, version, SettingsSerializer.CurrentVersion);
        }

        var settings = SettingsSerializer.Read(root);
        LogLoaded(logger, version);
        return new SettingsService(storage, time, logger, settings, readOnly: newer);
    }

    /// <summary>
    /// Applies <paramref name="change"/> to the current settings. If nothing changed, nothing happens (no event, no
    /// write).
    /// </summary>
    /// <returns>The settings after the update.</returns>
    public NotchSettings Update(Func<NotchSettings, NotchSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        SettingsChange? changed = null;
        lock (_gate)
        {
            var next = change(_current);
            if (!next.Equals(_current))
            {
                changed = new SettingsChange(_current, next);
                _current = next;
                _dirty = true;
                _writeTimer.Change(WriteDelay, Timeout.InfiniteTimeSpan); // start the quiet period over
            }
        }

        if (changed is not null)
        {
            _changes.OnNext(changed);
            return changed.New;
        }

        return Current;
    }

    /// <summary>Writes anything that's waiting right now (call it on shutdown).</summary>
    public Task FlushAsync()
    {
        _writeTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        return WriteIfDirtyAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await FlushAsync().ConfigureAwait(false);
        await _writeTimer.DisposeAsync().ConfigureAwait(false);
        _changes.OnCompleted();
        _writeLock.Dispose();
    }

    private async Task WriteIfDirtyAsync()
    {
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            NotchSettings snapshot;
            lock (_gate)
            {
                if (!_dirty)
                {
                    return;
                }

                _dirty = false;
                snapshot = _current;
            }

            if (IsReadOnly)
            {
                LogSkippedWrite(_logger);
                return;
            }

            try
            {
                await _storage.WriteAsync(SettingsSerializer.Write(snapshot), CancellationToken.None).ConfigureAwait(false);
                LogSaved(_logger);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Keep the change in memory and try again on the next update. Never crash over a settings write.
                lock (_gate)
                {
                    _dirty = true;
                }

                LogWriteFailed(_logger, ex);
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "No settings file; using defaults")]
    private static partial void LogDefaults(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Settings loaded (file version {Version})")]
    private static partial void LogLoaded(ILogger logger, int version);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Settings version {Version} is newer than {Supported}; reading known keys and not saving changes")]
    private static partial void LogNewerVersion(ILogger logger, int version, int supported);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Settings file is not valid JSON; kept as settings.json.bad and using defaults")]
    private static partial void LogCorrupt(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Settings file could not be read; using defaults")]
    private static partial void LogReadFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Settings saved")]
    private static partial void LogSaved(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Settings could not be saved; will retry on the next change")]
    private static partial void LogWriteFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Settings change not saved: the file belongs to a newer Notch")]
    private static partial void LogSkippedWrite(ILogger logger);
}
