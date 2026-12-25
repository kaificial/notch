using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Notch.Core.Providers;
using Notch.Media;

namespace Notch.App.ViewModels;

/// <summary>
/// The media controls on the notch. Reads <see cref="MediaProvider"/> directly, because the controls are on screen no
/// matter which activity is showing.
/// </summary>
public sealed partial class MediaViewModel : ObservableObject
{
    private readonly MediaProvider _provider;
    private readonly IActivityCommands _commands;

    public MediaViewModel(MediaProvider provider, IActivityCommands commands, DispatcherQueue dispatcher)
    {
        _provider = provider;
        _commands = commands;
        provider.StateChanged += (_, _) => dispatcher.TryEnqueue(Refresh);
        Refresh();
    }

    /// <summary>Some app has something to play or resume, so show the controls.</summary>
    [ObservableProperty]
    public partial bool IsOn { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PlayPauseCommand))]
    public partial bool CanPlayPause { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial bool CanNext { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviousCommand))]
    public partial bool CanPrevious { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleMuteCommand))]
    public partial bool CanMute { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayPauseName), nameof(PlayPauseGlyph))]
    public partial bool IsPlaying { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MuteName), nameof(MuteGlyph))]
    public partial bool IsMuted { get; private set; }

    /// <summary>"Title · Artist", or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayPauseName))]
    public partial string Track { get; private set; } = string.Empty;

    /// <summary>The tooltip and Narrator name. The track goes in here, since the bar has no room for it.</summary>
    public string PlayPauseName => (IsPlaying ? "Pause" : "Play") + (Track.Length > 0 ? ": " + Track : string.Empty);

    public string PlayPauseGlyph => IsPlaying ? "\uE769" : "\uE768";

    public string MuteName => IsMuted ? "Unmute sound" : "Mute sound";

    public string MuteGlyph => IsMuted ? "\uE74F" : "\uE767";

    [RelayCommand(CanExecute = nameof(CanPlayPause))]
    private Task PlayPauseAsync() => Send(MediaAction.PlayPause);

    [RelayCommand(CanExecute = nameof(CanNext))]
    private Task NextAsync() => Send(MediaAction.Next);

    [RelayCommand(CanExecute = nameof(CanPrevious))]
    private Task PreviousAsync() => Send(MediaAction.Previous);

    [RelayCommand(CanExecute = nameof(CanMute))]
    private Task ToggleMuteAsync() => Send(MediaAction.ToggleMute);

    private Task Send(MediaAction action) => _commands.ExecuteAsync(MediaProvider.ActivityId, new MediaCommand(action));

    private void Refresh()
    {
        if (_provider.Current is { } s)
        {
            Track = string.Join(" · ", new[] { s.Title, s.Artist }.Where(t => t.Length > 0));
            IsPlaying = s.IsPlaying;
            IsMuted = s.IsMuted == true;
            CanPlayPause = s.CanPlayPause;
            CanNext = s.CanNext;
            CanPrevious = s.CanPrevious;
            CanMute = s.IsMuted is not null;
        }

        IsOn = _provider.Current is not null; // do this last, because showing the controls measures them
    }
}
