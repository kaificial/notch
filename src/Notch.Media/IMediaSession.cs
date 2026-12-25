namespace Notch.Media;

/// <summary>What the current app says about what it's playing.</summary>
public sealed record MediaInfo(string Title, string Artist, bool IsPlaying, bool CanPlayPause, bool CanNext, bool CanPrevious);

/// <summary>
/// The media session Windows calls current (the one the media keys on your keyboard control): Spotify, a browser tab, …
/// </summary>
public interface IMediaSession
{
    /// <summary>
    /// A different session is current now, or its track, playback or controls changed. Can come from any thread.
    /// </summary>
    event EventHandler? Changed;

    /// <summary>Connects to Windows. Call it again to reconnect.</summary>
    Task ConnectAsync(CancellationToken ct);

    void Disconnect();

    /// <summary>The current session, or null if no app has one or there's nothing loaded.</summary>
    Task<MediaInfo?> ReadAsync(CancellationToken ct);

    Task PlayPauseAsync();

    Task NextAsync();

    Task PreviousAsync();
}

/// <summary>Mute for the PC's default output device. It's the same switch as the mute key on your keyboard.</summary>
public interface ISystemMute
{
    /// <summary>Someone muted or unmuted, or the default device changed. Can come from any thread.</summary>
    event EventHandler? Changed;

    /// <summary>Null if there's no output device.</summary>
    bool? IsMuted { get; }

    void SetMuted(bool muted);

    void Disconnect();
}
