using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Notch.Core.Activities;
using Notch.Core.Reactive;

namespace Notch.Media.Tests;

public sealed class MediaProviderTests : IAsyncLifetime
{
    private static readonly MediaInfo Song = new("Song", "Artist", IsPlaying: true, CanPlayPause: true, CanNext: true, CanPrevious: false);

    private readonly FakeSession _session = new() { Info = Song };
    private readonly FakeMute _mute = new();
    private readonly FakeTimeProvider _time = new();
    private readonly ConcurrentQueue<ActivityEvent> _events = new();
    private readonly MediaProvider _provider;

    public MediaProviderTests()
    {
        _provider = new MediaProvider(_session, _mute, _time, NullLogger<MediaProvider>.Instance);
        _provider.Events.Subscribe(new DelegateObserver<ActivityEvent>(_events.Enqueue));
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _provider.StopAsync(default);
        _provider.Dispose();
    }

    [Fact]
    public async Task Something_playing_shows_the_controls_with_what_the_app_allows()
    {
        await Start();

        _provider.Current.Should().Be(new MediaState("Song", "Artist", true, true, true, false, IsMuted: false));
        _events.Should().ContainSingle().Which.Should().BeOfType<ActivityStarted>()
            .Which.Activity.Should().Match<Activity>(a => a.Id == MediaProvider.ActivityId && a.Kind == ActivityKind.Media && !a.IsUrgent);
    }

    [Fact]
    public async Task Nothing_playing_shows_nothing()
    {
        _session.Info = null;
        await _provider.StartAsync(default);
        await Settle();

        _provider.Current.Should().BeNull();
        _events.Should().BeEmpty();
    }

    [Fact]
    public async Task A_change_that_changes_nothing_is_not_published()
    {
        await Start();

        _session.Raise();
        await Settle();

        _events.Should().ContainSingle();
    }

    [Fact]
    public async Task Pausing_keeps_the_controls()
    {
        await Start();

        _session.Info = Song with { IsPlaying = false };
        _session.Raise();

        await Until(() => _provider.Current is { IsPlaying: false });
        _events.Last().Should().BeOfType<ActivityUpdated>();
    }

    [Fact]
    public async Task A_gap_between_two_tracks_does_not_hide_the_controls()
    {
        await Start();

        _session.Info = null;
        _session.Raise();
        await Settle();
        _time.Advance(MediaProvider.EndDelay / 2);
        _session.Info = Song with { Title = "Next song" };
        _session.Raise();
        await Until(() => _provider.Current?.Title == "Next song");
        _time.Advance(MediaProvider.EndDelay);
        await Settle();

        _provider.Current.Should().NotBeNull();
        _events.OfType<ActivityEnded>().Should().BeEmpty();
    }

    [Fact]
    public async Task Closing_the_app_hides_the_controls_after_the_delay()
    {
        await Start();

        _session.Info = null;
        _session.Raise();
        await Settle();
        _provider.Current.Should().NotBeNull();

        _time.Advance(MediaProvider.EndDelay);

        await Until(() => _provider.Current is null);
        _events.Last().Should().Be(new ActivityEnded(MediaProvider.ActivityId));
    }

    [Fact]
    public async Task An_app_that_fails_to_answer_counts_as_nothing_playing_and_can_come_back()
    {
        _session.Error = new COMException("gone");
        await _provider.StartAsync(default);
        await Settle();
        _provider.Current.Should().BeNull();

        _session.Error = null;
        _session.Raise();

        await Until(() => _provider.Current is not null);
    }

    [Theory]
    [InlineData(MediaAction.PlayPause)]
    [InlineData(MediaAction.Next)]
    [InlineData(MediaAction.Previous)]
    public async Task Transport_buttons_go_to_the_session(MediaAction action)
    {
        await Start();

        await _provider.ExecuteAsync(new MediaCommand(action), default);

        _session.Sent.Should().Equal(action);
    }

    [Fact]
    public async Task Mute_toggles_and_follows_a_mute_from_elsewhere()
    {
        await Start();

        await _provider.ExecuteAsync(new MediaCommand(MediaAction.ToggleMute), default);
        await Until(() => _provider.Current is { IsMuted: true });
        await _provider.ExecuteAsync(new MediaCommand(MediaAction.ToggleMute), default);
        await Until(() => _provider.Current is { IsMuted: false });

        _mute.SetMuted(true); // the mute key on the keyboard
        await Until(() => _provider.Current is { IsMuted: true });
    }

    [Fact]
    public async Task Stopping_ends_the_activity_and_starting_again_brings_it_back()
    {
        await Start();

        await _provider.StopAsync(default);
        _provider.Current.Should().BeNull();
        _events.Last().Should().BeOfType<ActivityEnded>();
        _session.IsConnected.Should().BeFalse();

        await Start();
        _events.Last().Should().BeOfType<ActivityStarted>();
    }

    private async Task Start()
    {
        await _provider.StartAsync(default);
        await Until(() => _provider.Current is not null);
    }

    /// <summary>Waits until the loop has read the session after everything raised so far.</summary>
    private async Task Settle()
    {
        var reads = _session.Reads;
        await Until(() => _session.Reads > reads || _session.Raised <= _session.Reads);
        await Task.Delay(30);
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = Environment.TickCount64 + 5000;
        while (!condition())
        {
            Environment.TickCount64.Should().BeLessThan(deadline, "the provider should have caught up");
            await Task.Delay(5);
        }
    }

    private sealed class FakeSession : IMediaSession
    {
        private int _reads;

        public event EventHandler? Changed;

        public volatile MediaInfo? Info;

        public volatile Exception? Error;

        public List<MediaAction> Sent { get; } = [];

        public bool IsConnected { get; private set; }

        public int Reads => Volatile.Read(ref _reads);

        /// <summary>How many changes were raised, counting the read that every start asks for.</summary>
        public int Raised { get; private set; }

        public void Raise()
        {
            Raised++;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public Task ConnectAsync(CancellationToken ct)
        {
            IsConnected = true;
            Raised++;
            return Task.CompletedTask;
        }

        public void Disconnect() => IsConnected = false;

        public Task<MediaInfo?> ReadAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref _reads);
            return Error is { } error ? Task.FromException<MediaInfo?>(error) : Task.FromResult(Info);
        }

        public Task PlayPauseAsync() => Send(MediaAction.PlayPause);

        public Task NextAsync() => Send(MediaAction.Next);

        public Task PreviousAsync() => Send(MediaAction.Previous);

        private Task Send(MediaAction action)
        {
            Sent.Add(action);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeMute : ISystemMute
    {
        public event EventHandler? Changed;

        public bool? IsMuted { get; private set; } = false;

        public void SetMuted(bool muted)
        {
            IsMuted = muted;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Disconnect()
        {
        }
    }
}
