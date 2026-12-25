using Notch.Core.Activities;

namespace Notch.Media;

/// <summary>What the media controls on the notch show.</summary>
/// <param name="IsMuted">Is the PC muted? Null if there's no output device.</param>
public sealed record MediaState(
    string Title,
    string Artist,
    bool IsPlaying,
    bool CanPlayPause,
    bool CanNext,
    bool CanPrevious,
    bool? IsMuted) : ActivityState;

/// <summary>Someone pressed a media control.</summary>
public sealed record MediaCommand(MediaAction Action) : ActivityCommand;

public enum MediaAction
{
    PlayPause,
    Next,
    Previous,
    ToggleMute,
}
