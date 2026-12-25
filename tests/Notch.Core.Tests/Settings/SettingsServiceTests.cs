using System.Text.Json.Nodes;
using Notch.Core.Reactive;
using Notch.Core.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Notch.Core.Tests.Settings;

public sealed class SettingsServiceTests
{
    [Fact]
    public async Task No_file_means_defaults_and_no_write()
    {
        var storage = new MemoryStorage(null);
        await using var service = await Load(storage);

        service.Current.Should().Be(NotchSettings.Default);
        service.IsReadOnly.Should().BeFalse();
        await service.FlushAsync();
        storage.Writes.Should().BeEmpty("nothing changed, so nothing is saved");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Empty_file_means_defaults(string text)
    {
        await using var service = await Load(new MemoryStorage(text));

        service.Current.Should().Be(NotchSettings.Default);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[1, 2, 3]")]
    [InlineData("\"just a string\"")]
    public async Task Corrupt_file_is_quarantined_and_defaults_used(string text)
    {
        var storage = new MemoryStorage(text);
        await using var service = await Load(storage);

        service.Current.Should().Be(NotchSettings.Default);
        storage.Quarantined.Should().BeTrue();
    }

    [Fact]
    public async Task Defaults_are_as_documented()
    {
        var d = NotchSettings.Default;

        d.Placement.Mode.Should().Be(PlacementMode.Docked);
        d.Placement.Monitor.Should().Be(PlacementSettings.PrimaryMonitor);
        d.Placement.Floating.Should().BeEmpty();
        d.Theme.Should().Be(new ThemeSettings(PillStyle.Hardware, "#6E9BFF"));
        d.Hotkey.Should().Be("Win+Alt+N");
        d.HideHotkey.Should().Be("Win+Alt+H");
        d.HideInFullscreen.Should().BeTrue();
        d.ExcludedApps.Should().BeEmpty();
        d.Agents.Should().Be(new AgentsSettings(Port: 0, ApproveFromNotch: true, AnswerFromNotch: true));
        d.Agents.Claude.Should().Be(new AgentVendorSettings(Enabled: true, Connected: false));
        d.Agents.Codex.Should().Be(new AgentVendorSettings(Enabled: true, Connected: false));
        d.Agents.Grok.Should().Be(new AgentVendorSettings(Enabled: true, Connected: false));
        d.StartWithWindows.Should().BeTrue();
        d.FirstRunCompleted.Should().BeFalse();

        // The defaults come back the same after a write and a read.
        await using var service = await Load(new MemoryStorage(SettingsSerializer.Write(d)));
        service.Current.Should().Be(d);
    }

    [Fact]
    public async Task Update_raises_one_change_and_writes_once_after_the_quiet_period()
    {
        var storage = new MemoryStorage(null);
        var time = new FakeTimeProvider();
        await using var service = await Load(storage, time);
        var changes = new List<SettingsChange>();
        using var _ = service.Changes.Subscribe(new DelegateObserver<SettingsChange>(changes.Add));

        service.Update(s => s with { HideInFullscreen = false });

        changes.Should().ContainSingle().Which.Should().Be(new SettingsChange(NotchSettings.Default, service.Current));
        storage.Writes.Should().BeEmpty("the write waits for the quiet period");

        time.Advance(SettingsService.WriteDelay);
        storage.Writes.Should().ContainSingle();
        Parse(storage.Writes[0])["hideInFullscreen"]!.GetValue<bool>().Should().BeFalse();
    }

    [Fact]
    public async Task A_burst_of_updates_is_coalesced_into_one_write()
    {
        var storage = new MemoryStorage(null);
        var time = new FakeTimeProvider();
        await using var service = await Load(storage, time);

        for (var i = 1; i <= 10; i++)
        {
            var on = i % 2 == 0;
            service.Update(s => s with { Agents = s.Agents with { AnswerFromNotch = on } });
            time.Advance(TimeSpan.FromMilliseconds(100)); // flipping it quickly: each change starts the quiet period over
        }

        storage.Writes.Should().BeEmpty();
        time.Advance(SettingsService.WriteDelay);

        storage.Writes.Should().ContainSingle();
        Parse(storage.Writes[0])["agents"]!["answerFromNotch"]!.GetValue<bool>().Should().BeTrue("the last of the burst wins");
    }

    [Fact]
    public async Task An_update_that_changes_nothing_raises_nothing_and_writes_nothing()
    {
        var storage = new MemoryStorage(null);
        var time = new FakeTimeProvider();
        await using var service = await Load(storage, time);
        var changes = 0;
        using var _ = service.Changes.Subscribe(new DelegateObserver<SettingsChange>(_ => changes++));

        service.Update(s => s with { Hotkey = "Win+Alt+N" });
        service.Update(s => s with { ExcludedApps = new([]) }); // a new list, but an equal one

        changes.Should().Be(0);
        time.Advance(TimeSpan.FromSeconds(5));
        storage.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Flush_writes_pending_changes_immediately()
    {
        var storage = new MemoryStorage(null);
        await using var service = await Load(storage);
        service.Update(s => s with { FirstRunCompleted = true });

        await service.FlushAsync();

        storage.Writes.Should().ContainSingle();
        Parse(storage.Writes[0])["version"]!.GetValue<int>().Should().Be(SettingsSerializer.CurrentVersion);
    }

    [Fact]
    public async Task A_failed_write_is_retried_on_the_next_change()
    {
        var storage = new MemoryStorage(null) { FailWrites = 1 };
        var time = new FakeTimeProvider();
        await using var service = await Load(storage, time);

        service.Update(s => s with { StartWithWindows = false });
        time.Advance(SettingsService.WriteDelay);
        storage.Writes.Should().BeEmpty();

        service.Update(s => s with { HideInFullscreen = false });
        time.Advance(SettingsService.WriteDelay);

        storage.Writes.Should().ContainSingle();
        var json = Parse(storage.Writes[0]);
        json["startWithWindows"]!.GetValue<bool>().Should().BeFalse("the earlier change was kept and saved with the next one");
        json["hideInFullscreen"]!.GetValue<bool>().Should().BeFalse();
    }

    [Fact]
    public async Task A_file_from_a_newer_version_is_read_but_never_overwritten()
    {
        var storage = new MemoryStorage("""{ "version": 99, "hotkey": "Ctrl+Alt+K", "futureKey": { "x": 1 } }""");
        var time = new FakeTimeProvider();
        await using var service = await Load(storage, time);

        service.IsReadOnly.Should().BeTrue();
        service.Current.Hotkey.Should().Be("Ctrl+Alt+K", "known keys still apply");

        service.Update(s => s with { HideInFullscreen = false });
        time.Advance(SettingsService.WriteDelay);
        await service.FlushAsync();

        service.Current.HideInFullscreen.Should().BeFalse("the change applies for this session");
        storage.Writes.Should().BeEmpty("the newer build's keys must not be lost");
    }

    [Fact]
    public async Task Writes_go_through_the_file_atomically()
    {
        var dir = Directory.CreateTempSubdirectory("notch-settings-");
        try
        {
            var path = Path.Combine(dir.FullName, "sub", "settings.json");
            var storage = new FileSettingsStorage(path);
            await using (var service = await Load(storage))
            {
                service.Update(s => s with { Hotkey = "Ctrl+Shift+F12" });
            } // dispose saves what's left

            File.Exists(path).Should().BeTrue();
            File.Exists(path + ".tmp").Should().BeFalse();

            await using var reloaded = await Load(new FileSettingsStorage(path));
            reloaded.Current.Hotkey.Should().Be("Ctrl+Shift+F12");
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task A_corrupt_file_on_disk_is_kept_as_bad()
    {
        var dir = Directory.CreateTempSubdirectory("notch-settings-");
        try
        {
            var path = Path.Combine(dir.FullName, "settings.json");
            await File.WriteAllTextAsync(path, "{ broken");

            await using var service = await Load(new FileSettingsStorage(path));

            service.Current.Should().Be(NotchSettings.Default);
            File.Exists(path).Should().BeFalse();
            (await File.ReadAllTextAsync(path + ".bad")).Should().Be("{ broken");
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    private static Task<SettingsService> Load(ISettingsStorage storage, TimeProvider? time = null) =>
        SettingsService.LoadAsync(storage, time ?? new FakeTimeProvider(), NullLogger.Instance);

    private static JsonNode Parse(string json) => JsonNode.Parse(json)!;

    private sealed class MemoryStorage(string? text) : ISettingsStorage
    {
        public List<string> Writes { get; } = [];

        public bool Quarantined { get; private set; }

        public int FailWrites { get; set; }

        public Task<string?> ReadAsync(CancellationToken ct) => Task.FromResult(text);

        public Task WriteAsync(string value, CancellationToken ct)
        {
            if (FailWrites > 0)
            {
                FailWrites--;
                throw new IOException("disk full");
            }

            Writes.Add(value);
            text = value;
            return Task.CompletedTask;
        }

        public Task QuarantineAsync(CancellationToken ct)
        {
            Quarantined = true;
            text = null;
            return Task.CompletedTask;
        }
    }
}
