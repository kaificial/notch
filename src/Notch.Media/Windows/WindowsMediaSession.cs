using global::Windows.Media.Control;

namespace Notch.Media.Windows;

/// <summary>
/// <see cref="IMediaSession"/> on top of Windows' media transport controls. Never subscribes to the playback position.
/// </summary>
public sealed class WindowsMediaSession : IMediaSession
{
    private readonly Lock _gate = new();
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;

    public event EventHandler? Changed;

    public async Task ConnectAsync(CancellationToken ct)
    {
        Disconnect();
        var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(ct).ConfigureAwait(false);
        manager.CurrentSessionChanged += OnCurrentSessionChanged;
        _manager = manager;
        Follow(manager.GetCurrentSession());
    }

    public void Disconnect()
    {
        if (_manager is { } manager)
        {
            manager.CurrentSessionChanged -= OnCurrentSessionChanged;
            _manager = null;
        }

        Follow(null);
    }

    public async Task<MediaInfo?> ReadAsync(CancellationToken ct)
    {
        if (_session is not { } session || session.GetPlaybackInfo() is not { } playback
            || playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed)
        {
            return null;
        }

        var playing = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        var track = await session.TryGetMediaPropertiesAsync().AsTask(ct).ConfigureAwait(false);
        var title = track?.Title?.Trim() ?? string.Empty;
        if (title.Length == 0 && !playing)
        {
            return null; // browsers leave an empty session behind after a tab stops
        }

        var controls = playback.Controls;
        return new MediaInfo(
            title,
            track?.Artist?.Trim() ?? string.Empty,
            playing,
            controls is { } c && (c.IsPlayPauseToggleEnabled || (playing ? c.IsPauseEnabled : c.IsPlayEnabled)),
            controls?.IsNextEnabled ?? false,
            controls?.IsPreviousEnabled ?? false);
    }

    public async Task PlayPauseAsync()
    {
        if (_session is { } session)
        {
            await session.TryTogglePlayPauseAsync();
        }
    }

    public async Task NextAsync()
    {
        if (_session is { } session)
        {
            await session.TrySkipNextAsync();
        }
    }

    public async Task PreviousAsync()
    {
        if (_session is { } session)
        {
            await session.TrySkipPreviousAsync();
        }
    }

    private void Follow(GlobalSystemMediaTransportControlsSession? session)
    {
        lock (_gate)
        {
            if (_session is { } old)
            {
                old.MediaPropertiesChanged -= OnTrackChanged;
                old.PlaybackInfoChanged -= OnPlaybackChanged;
            }

            _session = session;
            if (session is not null)
            {
                session.MediaPropertiesChanged += OnTrackChanged;
                session.PlaybackInfoChanged += OnPlaybackChanged;
            }
        }
    }

    private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        Follow(sender.GetCurrentSession());
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnTrackChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) =>
        Changed?.Invoke(this, EventArgs.Empty);

    private void OnPlaybackChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) =>
        Changed?.Invoke(this, EventArgs.Empty);
}
