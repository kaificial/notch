using System.Text.Json.Nodes;
using Microsoft.Extensions.Time.Testing;
using Notch.Agents.Hooks;
using Notch.Agents.Install;

namespace Notch.Agents.Tests;

public sealed class CodexHookInstallerTests : IDisposable
{
    private const string Shim = @"C:\Program Files\Notch\notch-hook.exe";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "notch-codex-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero));

    public CodexHookInstallerTests() => Directory.CreateDirectory(_dir);

    private string HooksPath => Path.Combine(_dir, "hooks.json");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private CodexHookInstaller Installer(string shim = Shim) => new(_dir, shim, _time);

    private JsonObject Read() => (JsonObject)JsonNode.Parse(File.ReadAllText(HooksPath))!;

    private const string UserHooks = """
        {
          "description": "my hooks",
          "hooks": {
            "PreToolUse": [
              { "matcher": "Bash", "hooks": [ { "type": "command", "command": "python3 ~/.codex/hooks/policy.py" } ] }
            ]
          }
        }
        """;

    [Fact]
    public void Install_adds_a_shim_hook_per_event_and_keeps_the_users()
    {
        File.WriteAllText(HooksPath, UserHooks);

        Installer().Install().Should().Be(HookInstallResult.Installed);

        var root = Read();
        root["description"]!.GetValue<string>().Should().Be("my hooks");
        var pre = root["hooks"]!["PreToolUse"]!.AsArray();
        pre.Should().HaveCount(2);
        pre[0]!["hooks"]![0]!["command"]!.GetValue<string>().Should().Be("python3 ~/.codex/hooks/policy.py");
        pre[1]!["hooks"]![0]!["command"]!.GetValue<string>().Should().Be($"\"{Shim}\" codex PreToolUse");
        foreach (var name in CodexHookInstaller.Events)
        {
            root["hooks"]![name].Should().NotBeNull(name);
        }

        root["hooks"]!["PermissionRequest"]![0]!["hooks"]![0]!["timeout"]!.GetValue<int>()
            .Should().BeGreaterThan((int)HookWaits.Permission.TotalSeconds);
        root["hooks"]!["SessionEnd"]![0]!["hooks"]![0]!["timeout"]!.GetValue<int>().Should().BeInRange(1, 3);
    }

    [Fact]
    public void Install_backs_up_first_and_twice_is_a_no_op()
    {
        File.WriteAllText(HooksPath, UserHooks);
        var installer = Installer();
        installer.Install();
        var once = File.ReadAllText(HooksPath);

        installer.Install().Should().Be(HookInstallResult.AlreadyInstalled);

        File.ReadAllText(HooksPath).Should().Be(once);
        File.ReadAllText(Directory.GetFiles(_dir, "hooks.json.notch-backup-*").Should().ContainSingle().Subject).Should().Be(UserHooks);
    }

    [Fact]
    public void A_moved_shim_is_reinstalled_without_leaving_the_old_entries()
    {
        Installer(@"C:\old\notch-hook.exe").Install();
        var installer = Installer();

        installer.IsInstalled().Should().BeFalse();
        installer.Install();

        var text = File.ReadAllText(HooksPath);
        text.Should().NotContain(@"C:\\old");
        Read()["hooks"]!["Stop"]!.AsArray().Should().ContainSingle();
    }

    [Fact]
    public void Uninstall_keeps_the_users_hooks()
    {
        File.WriteAllText(HooksPath, UserHooks);
        Installer().Install();

        Installer().Uninstall().Should().Be(HookInstallResult.Removed);

        var root = Read();
        root["hooks"]!.AsObject().Select(kv => kv.Key).Should().Equal("PreToolUse");
        root["hooks"]!["PreToolUse"]!.AsArray().Should().ContainSingle();
    }

    [Fact]
    public void Uninstall_of_a_file_notch_created_deletes_it()
    {
        Installer().Install();

        Installer().Uninstall().Should().Be(HookInstallResult.Removed);

        File.Exists(HooksPath).Should().BeFalse();
        Installer().Uninstall().Should().Be(HookInstallResult.NotInstalled);
    }

    [Fact]
    public void Another_vendors_shim_entries_are_not_ours()
    {
        File.WriteAllText(HooksPath, $$"""{ "hooks": { "Stop": [ { "hooks": [ { "type": "command", "command": "\"{{Shim.Replace(@"\", @"\\", StringComparison.Ordinal)}}\" grok Stop" } ] } ] } }""");

        Installer().HasAnyOfOurs().Should().BeFalse();
    }

    [Fact]
    public void Preview_is_what_install_adds() =>
        JsonNode.Parse(Installer().Preview())!["hooks"]![HookEvents.PermissionRequest]![0]!["hooks"]![0]!["command"]!.GetValue<string>()
            .Should().Be($"\"{Shim}\" codex PermissionRequest");
}

public sealed class GrokHookInstallerTests : IDisposable
{
    private const string Shim = @"C:\Notch\notch-hook.exe";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "notch-grok-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private GrokHookInstaller Installer() => new(_dir, Shim, _time);

    [Fact]
    public void Install_writes_notchs_own_file_and_uninstall_deletes_it()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "hooks"));
        File.WriteAllText(Path.Combine(_dir, "hooks", "mine.json"), "{}");
        var installer = Installer();

        installer.Install().Should().Be(HookInstallResult.Installed);
        installer.IsInstalled().Should().BeTrue();
        var hooks = JsonNode.Parse(File.ReadAllText(installer.ConfigPath))!["hooks"]!;
        hooks["PreToolUse"]![0]!["hooks"]![0]!["command"]!.GetValue<string>().Should().Be($"\"{Shim}\" grok PreToolUse");
        hooks["PermissionRequest"].Should().BeNull("Grok has no permission event");

        installer.Uninstall().Should().Be(HookInstallResult.Removed);
        File.Exists(installer.ConfigPath).Should().BeFalse();
        File.Exists(Path.Combine(_dir, "hooks", "mine.json")).Should().BeTrue();
    }

    [Fact]
    public void Install_twice_is_a_no_op_and_a_changed_file_is_rewritten()
    {
        var installer = Installer();
        installer.Install();

        installer.Install().Should().Be(HookInstallResult.AlreadyInstalled);
        File.WriteAllText(installer.ConfigPath, "{}");
        installer.IsInstalled().Should().BeFalse();
        installer.Install().Should().Be(HookInstallResult.Installed);
    }

    [Fact]
    public void Backups_are_not_read_as_hook_files()
    {
        var installer = Installer();
        installer.Install();
        File.WriteAllText(installer.ConfigPath, "{}");
        installer.Install();

        Directory.GetFiles(Path.Combine(_dir, "hooks"), "*.json").Should().ContainSingle("Grok reads every *.json in the folder");
    }
}
