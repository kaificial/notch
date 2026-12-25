using System.Text.Json;
using System.Text.Json.Nodes;
using Notch.Agents.Hooks;
using Notch.Agents.Install;
using Microsoft.Extensions.Time.Testing;

namespace Notch.Agents.Tests;

public sealed class ClaudeHookInstallerTests : IDisposable
{
    private const string Shim = @"C:\Users\Zoë\Notch\notch-hook.exe";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "notch-hooks-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));

    public ClaudeHookInstallerTests() => Directory.CreateDirectory(_dir);

    private string SettingsPath => Path.Combine(_dir, "settings.json");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private ClaudeHookInstaller Installer(string shim = Shim) => new(_dir, shim, _time);

    private JsonObject Read() => (JsonObject)JsonNode.Parse(File.ReadAllText(SettingsPath), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!;

    private void WriteFixture() => File.WriteAllText(SettingsPath, Fixture.Text("settings_existing.json"));

    [Fact]
    public void Install_adds_every_event_and_keeps_the_users_hooks_and_keys()
    {
        WriteFixture();

        Installer().Install().Should().Be(HookInstallResult.Installed);

        var settings = Read();
        settings["model"]!.GetValue<string>().Should().Be("opus");
        settings["statusLine"]!["command"]!.GetValue<string>().Should().Contain("my-status.sh");
        settings["permissions"]!["allow"]![0]!.GetValue<string>().Should().Be("Bash(npm run lint)");

        var hooks = (JsonObject)settings["hooks"]!;
        foreach (var name in HookEvents.All)
        {
            hooks[name].Should().NotBeNull(name);
        }

        var pre = hooks["PreToolUse"]!.AsArray();
        pre.Should().HaveCount(2);
        pre[0]!["hooks"]![0]!["command"]!.GetValue<string>().Should().Be("~/.claude/guard.sh", "the user's own hook stays first and untouched");
        var ours = pre[1]!["hooks"]![0]!;
        ours["type"]!.GetValue<string>().Should().Be("command");
        ours["command"]!.GetValue<string>().Should().Be(Shim);
        ours["args"]!.AsArray().Select(a => a!.GetValue<string>()).Should().Equal("claude", "PreToolUse");
        ours["timeout"]!.GetValue<int>().Should().BeGreaterThan((int)HookWaits.Question.TotalSeconds);
        pre[1]!["matcher"]!.GetValue<string>().Should().Be("*");

        hooks["PermissionRequest"]![0]!["hooks"]![0]!["timeout"]!.GetValue<int>()
            .Should().BeGreaterThan((int)HookWaits.Permission.TotalSeconds);
        hooks["Stop"]!.AsArray().Should().HaveCount(2);
    }

    [Fact]
    public void Install_backs_the_file_up_first()
    {
        WriteFixture();
        var original = File.ReadAllText(SettingsPath);

        Installer().Install();

        var backup = Directory.GetFiles(_dir, "settings.json.notch-backup-*").Should().ContainSingle().Subject;
        File.ReadAllText(backup).Should().Be(original);
    }

    [Fact]
    public void Install_is_idempotent_and_a_moved_shim_replaces_the_old_hooks()
    {
        WriteFixture();
        Installer(@"C:\old\notch-hook.exe").Install();
        var installer = Installer();

        installer.IsInstalled().Should().BeFalse();
        installer.Install().Should().Be(HookInstallResult.Installed);
        installer.Install().Should().Be(HookInstallResult.AlreadyInstalled);

        var pre = Read()["hooks"]!["PreToolUse"]!.AsArray();
        pre.Should().HaveCount(2);
        pre[1]!["hooks"]![0]!["command"]!.GetValue<string>().Should().Be(Shim);
        installer.IsInstalled().Should().BeTrue();
    }

    [Fact]
    public void Only_the_after_tool_hooks_run_in_the_background()
    {
        Installer().Install();

        Read()["hooks"]!.AsObject().Where(e => e.Value![0]!["hooks"]![0]!["async"] is not null).Select(e => e.Key)
            .Should().Equal("PostToolUse", "PostToolUseFailure"); // the others can carry an answer or a stop, or have to arrive in order
    }

    [Fact]
    public void Hooks_from_before_background_calls_are_updated()
    {
        Installer().Install();
        var settings = Read();
        settings["hooks"]!["PostToolUse"]![0]!["hooks"]![0]!.AsObject().Remove("async");
        File.WriteAllText(SettingsPath, settings.ToJsonString());

        Installer().IsInstalled().Should().BeFalse();
        Installer().Install();
        Installer().IsInstalled().Should().BeTrue();
    }

    [Fact]
    public void The_users_own_text_keeps_its_characters()
    {
        File.WriteAllText(SettingsPath, """{ "statusLine": { "command": "echo 'é' <in && true" } }""");

        Installer().Install();

        File.ReadAllText(SettingsPath).Should().Contain("echo 'é' <in && true");
    }

    [Theory]
    [InlineData("{ \"disableAllHooks\": true }", true)]
    [InlineData("{ \"disableAllHooks\": false }", false)]
    [InlineData("{}", false)]
    public void Hooks_turned_off_by_the_user_are_noticed(string json, bool off)
    {
        File.WriteAllText(SettingsPath, json);

        Installer().AreHooksDisabled().Should().Be(off);
    }

    [Theory]
    [InlineData("notch-hook.exe", "codex")]
    [InlineData("guard.exe", "claude")]
    public void Another_program_or_agent_is_not_ours(string program, string vendor)
    {
        File.WriteAllText(SettingsPath, $$"""{ "hooks": { "Stop": [ { "hooks": [ { "type": "command", "command": "C:/x/{{program}}", "args": ["{{vendor}}", "Stop"] } ] } ] } }""");

        Installer().HasAnyOfOurs().Should().BeFalse();
    }

    [Fact]
    public void Uninstall_removes_only_notch_hooks()
    {
        WriteFixture();
        var installer = Installer();
        installer.Install();

        installer.Uninstall().Should().Be(HookInstallResult.Removed);

        var settings = Read();
        var hooks = (JsonObject)settings["hooks"]!;
        hooks.Select(kv => kv.Key).Should().BeEquivalentTo(["PreToolUse", "Stop"]);
        hooks["PreToolUse"]!.AsArray().Should().ContainSingle();
        hooks["Stop"]![0]!["hooks"]![0]!["command"]!.GetValue<string>().Should().Be("notify-send done");
        settings["statusLine"]!["command"]!.GetValue<string>().Should().Contain("my-status.sh");
        installer.HasAnyOfOurs().Should().BeFalse();
        installer.Uninstall().Should().Be(HookInstallResult.NotInstalled);
    }

    [Fact]
    public void Uninstall_keeps_a_users_hook_that_shares_a_group_with_ours()
    {
        var settings = new JsonObject
        {
            ["hooks"] = new JsonObject
            {
                ["Stop"] = new JsonArray(new JsonObject
                {
                    ["hooks"] = new JsonArray(
                        new JsonObject { ["type"] = "command", ["command"] = "C:/x/notch-hook.exe", ["args"] = new JsonArray("claude", "Stop") },
                        new JsonObject { ["type"] = "command", ["command"] = "mine" }),
                }),
            },
        };
        File.WriteAllText(SettingsPath, settings.ToJsonString());

        Installer().Uninstall();

        var list = Read()["hooks"]!["Stop"]![0]!["hooks"]!.AsArray();
        list.Should().ContainSingle().Which!["command"]!.GetValue<string>().Should().Be("mine");
    }

    [Fact]
    public void Uninstall_of_a_file_with_only_our_hooks_drops_the_hooks_key()
    {
        Installer().Install();

        Installer().Uninstall();

        Read().ContainsKey("hooks").Should().BeFalse();
    }

    [Fact]
    public void Preview_is_the_exact_json_that_is_added()
    {
        Installer().Install();

        JsonNode.DeepEquals(JsonNode.Parse(Installer().Preview()), Read()).Should().BeTrue();
    }
}
