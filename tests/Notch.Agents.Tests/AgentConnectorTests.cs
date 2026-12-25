using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Notch.Agents.Adapters;
using Notch.Agents.Hooks;
using Notch.Agents.Install;
using Notch.Core.Activities;
using Notch.Core.Agents;
using Notch.Core.Settings;

namespace Notch.Agents.Tests;

/// <summary>
/// Connecting, fixing and reporting on the agents' connections, with real config files in a temp folder.
/// </summary>
public sealed class AgentConnectorTests : IAsyncLifetime
{
    private const string Shim = @"C:\Notch\notch-hook.exe";
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero));
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "notch-connect-" + Guid.NewGuid().ToString("N"));
    private readonly IHookTokenStore _tokens = Substitute.For<IHookTokenStore>();
    private readonly IAgentPrograms _programs = Substitute.For<IAgentPrograms>();
    private readonly IHookHelper _helper = Substitute.For<IHookHelper>();
    private SettingsService _settings = null!;
    private AgentProvider _provider = null!;
    private AgentConnector _connector = null!;

    private string ClaudeConfig => Path.Combine(_dir, ".claude", "settings.json");

    private string CodexConfig => Path.Combine(_dir, ".codex", "hooks.json");

    private string PortFile => Path.Combine(_dir, "notch", "hook.json");

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _tokens.GetOrCreate().Returns("token");
        _settings = await SettingsService.LoadAsync(Substitute.For<ISettingsStorage>(), _time, NullLogger.Instance);
        _provider = new AgentProvider(
            () => _settings.Current.Agents,
            _tokens,
            [
                new ClaudeAdapter(new ClaudeHookInstaller(Path.Combine(_dir, ".claude"), Shim, _time)),
                new CodexAdapter(new CodexHookInstaller(Path.Combine(_dir, ".codex"), Shim, _time)),
                new GrokAdapter(new GrokHookInstaller(Path.Combine(_dir, ".grok"), Shim, _time)),
            ],
            new ShimConfig(PortFile),
            _time,
            NullLogger<AgentProvider>.Instance);
        _helper.Exists.Returns(true);
        _helper.RunAsync(default!, default!, default!, default).ReturnsForAnyArgs(async c =>
        {
            await _provider.HandleAsync(new HookRequest(c.ArgAt<string>(1), c.ArgAt<string>(2)), CancellationToken.None);
            return 0;
        });
        _connector = new AgentConnector(_provider, _tokens, _settings, _helper, _programs, _time, NullLogger<AgentConnector>.Instance, _dir);
        await _provider.StartAsync(CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        await _connector.DisposeAsync();
        await _provider.DisposeAsync();
        await _settings.DisposeAsync();
        Directory.Delete(_dir, recursive: true);
    }

    private void Installed(params string[] agents)
    {
        foreach (var agent in agents)
        {
            Directory.CreateDirectory(Path.Combine(_dir, "." + agent));
        }
    }

    private void Connected(AgentVendor vendor, bool confirmed = false) =>
        _settings.Update(s => s with { Agents = s.Agents.With(vendor, new AgentVendorSettings(Connected: true, Confirmed: confirmed)) });

    private AgentConnectionState State(AgentVendor vendor) => _connector.Get(vendor).State;

    private Task<string?> Hook(AgentVendor vendor, string name, string session = "s") =>
        _provider.HandleAsync(new HookRequest(name, $"{{\"session_id\":\"{session}\",\"cwd\":\"C:\\\\a\",\"hook_event_name\":\"{name}\"}}", vendor), CancellationToken.None);

    [Fact]
    public async Task Installed_agents_are_found_by_config_folder_or_program()
    {
        Installed("claude");
        _programs.IsInstalled(AgentVendor.Codex).Returns(true);

        await _connector.StartAsync();

        _connector.All.Select(c => c.State).Should().Equal(AgentConnectionState.Ready, AgentConnectionState.Ready, AgentConnectionState.NotInstalled);
        File.Exists(ClaudeConfig).Should().BeFalse("nothing is edited before the user clicks Connect");
        _provider.Status.Should().Be(HookServerStatus.NotConnected);
    }

    [Fact]
    public async Task Connect_all_connects_only_what_is_installed_and_tests_the_shim()
    {
        Installed("claude", "codex");

        await _connector.ConnectAllAsync();

        State(AgentVendor.Claude).Should().Be(AgentConnectionState.Waiting);
        _connector.Get(AgentVendor.Codex).Should().Match<AgentConnection>(c => c.State == AgentConnectionState.NeedsTrust && c.TrustCommand == "/hooks");
        State(AgentVendor.Grok).Should().Be(AgentConnectionState.NotInstalled);
        Directory.Exists(Path.Combine(_dir, ".grok")).Should().BeFalse();
        File.ReadAllText(PortFile).Should().Contain($"{_provider.Port}");
        _settings.Current.Agents.Port.Should().Be(_provider.Port);
        _tokens.Received().PublishToEnvironment("token");
        await _helper.Received(1).RunAsync("claude", HookEvents.NotchPing, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task One_agent_failing_does_not_stop_the_others()
    {
        Installed("claude", "codex");
        await File.WriteAllTextAsync(ClaudeConfig, "{ not json");

        await _connector.ConnectAllAsync();

        _connector.Get(AgentVendor.Claude).Should().Match<AgentConnection>(c => c.State == AgentConnectionState.Attention && !c.IsConnected && c.Problem!.Contains("isn't valid JSON"));
        (await File.ReadAllTextAsync(ClaudeConfig)).Should().Be("{ not json", "a file Notch can't read is left alone");
        State(AgentVendor.Codex).Should().Be(AgentConnectionState.NeedsTrust);
    }

    [Fact]
    public async Task An_agent_that_is_turned_off_is_left_out_of_connect_all()
    {
        Installed("claude", "codex");
        _settings.Update(s => s with { Agents = s.Agents with { Codex = new(Enabled: false) } });

        await _connector.ConnectAllAsync();

        File.Exists(CodexConfig).Should().BeFalse();
        State(AgentVendor.Codex).Should().Be(AgentConnectionState.Off);
    }

    [Fact]
    public async Task The_first_real_event_proves_the_connection_and_is_remembered()
    {
        Installed("codex");
        await _connector.ConnectAllAsync();

        await Hook(AgentVendor.Codex, "UserPromptSubmit");

        _connector.Get(AgentVendor.Codex).Should().Match<AgentConnection>(c => c.State == AgentConnectionState.Working && c.LastActivity == _time.GetUtcNow());
        _settings.Current.Agents.Codex.Confirmed.Should().BeTrue();
    }

    [Fact]
    public async Task Notchs_own_test_is_not_proof_that_an_agent_works()
    {
        Installed("claude");

        await _connector.ConnectAllAsync();

        _settings.Current.Agents.Claude.Confirmed.Should().BeFalse();
    }

    [Fact]
    public async Task Outdated_hooks_are_repaired_at_launch()
    {
        Installed("claude");
        await File.WriteAllTextAsync(ClaudeConfig, """
            { "model": "opus", "hooks": { "Stop": [ { "hooks": [
              { "type": "command", "command": "C:/old/notch-hook.exe", "args": ["claude", "Stop"] }, { "type": "command", "command": "mine" } ] } ] } }
            """);
        Connected(AgentVendor.Claude, confirmed: true);

        await _connector.StartAsync();

        var text = await File.ReadAllTextAsync(ClaudeConfig);
        text.Should().NotContain("C:/old/").And.Contain("notch-hook.exe").And.Contain("mine").And.Contain("opus");
        Directory.GetFiles(Path.GetDirectoryName(ClaudeConfig)!, "*.notch-backup-*").Should().ContainSingle();
        State(AgentVendor.Claude).Should().Be(AgentConnectionState.Waiting, "new hooks have to prove themselves");
    }

    [Fact]
    public async Task Current_hooks_are_left_alone_at_launch()
    {
        Installed("claude");
        await _connector.ConnectAllAsync();
        await Hook(AgentVendor.Claude, "UserPromptSubmit");
        var written = File.GetLastWriteTimeUtc(ClaudeConfig);

        await _connector.StartAsync();

        File.GetLastWriteTimeUtc(ClaudeConfig).Should().Be(written);
        State(AgentVendor.Claude).Should().Be(AgentConnectionState.Working);
    }

    [Fact]
    public async Task Hooks_the_user_deleted_are_not_put_back()
    {
        Installed("claude");
        await File.WriteAllTextAsync(ClaudeConfig, "{ \"model\": \"opus\" }");
        Connected(AgentVendor.Claude, confirmed: true);

        await _connector.StartAsync();

        (await File.ReadAllTextAsync(ClaudeConfig)).Should().Be("{ \"model\": \"opus\" }");
        State(AgentVendor.Claude).Should().Be(AgentConnectionState.Ready);
    }

    [Fact]
    public async Task Hooks_turned_off_in_the_config_need_attention()
    {
        Installed("claude");
        await File.WriteAllTextAsync(ClaudeConfig, "{ \"disableAllHooks\": true }");

        await _connector.ConnectAllAsync();

        _connector.Get(AgentVendor.Claude).Problem.Should().Contain("disableAllHooks");
    }

    public enum Broken
    {
        Missing,
        CannotStart,
        CannotReachNotch,
    }

    private void Break(Broken how)
    {
        _helper.Exists.Returns(how != Broken.Missing);
        _helper.RunAsync(default!, default!, default!, default).ReturnsForAnyArgs(how == Broken.CannotStart ? unchecked((int)0x80008096) : 0);
    }

    [Theory]
    [InlineData(Broken.Missing, "is missing")]
    [InlineData(Broken.CannotStart, "can't start (error 0x80008096)")]
    [InlineData(Broken.CannotReachNotch, "couldn't reach Notch")]
    public async Task No_config_is_touched_when_the_helper_does_not_work(Broken how, string problem)
    {
        Installed("claude");
        Break(how);

        await _connector.ConnectAllAsync();

        File.Exists(ClaudeConfig).Should().BeFalse();
        _connector.Get(AgentVendor.Claude).Should().Match<AgentConnection>(c => c.State == AgentConnectionState.Attention && !c.IsConnected && c.Problem!.Contains(problem));
        _provider.Status.Should().Be(HookServerStatus.NotConnected);
        File.Exists(PortFile).Should().BeFalse();
    }

    [Fact]
    public async Task Outdated_hooks_are_left_alone_when_the_helper_does_not_work()
    {
        Installed("claude");
        const string Old = """{ "hooks": { "Stop": [ { "hooks": [ { "type": "command", "command": "C:/old/notch-hook.exe", "args": ["claude", "Stop"] } ] } ] } }""";
        await File.WriteAllTextAsync(ClaudeConfig, Old);
        Connected(AgentVendor.Claude, confirmed: true);
        Break(Broken.CannotStart);

        await _connector.StartAsync();

        (await File.ReadAllTextAsync(ClaudeConfig)).Should().Be(Old);
        State(AgentVendor.Claude).Should().Be(AgentConnectionState.Attention);
    }

    [Fact]
    public async Task A_real_event_clears_a_failed_test()
    {
        Installed("claude");
        await _connector.ConnectAllAsync();
        Break(Broken.CannotReachNotch);
        await _connector.StartAsync();
        State(AgentVendor.Claude).Should().Be(AgentConnectionState.Attention);

        await Hook(AgentVendor.Claude, "UserPromptSubmit");

        State(AgentVendor.Claude).Should().Be(AgentConnectionState.Working);
    }

    [Fact]
    public async Task Quitting_removes_the_port_file_so_hooks_return_at_once()
    {
        Installed("claude");
        await _connector.ConnectAllAsync();
        File.ReadAllText(PortFile).Should().Contain($"\"pid\": {Environment.ProcessId}");

        await _provider.StopAsync(CancellationToken.None);

        File.Exists(PortFile).Should().BeFalse();
    }

    [Fact]
    public async Task Connecting_another_agent_keeps_running_sessions()
    {
        Installed("claude");
        await _connector.ConnectAllAsync();
        var ended = new List<string>();
        using var watch = _provider.Events.Subscribe(new Core.Reactive.DelegateObserver<ActivityEvent>(e =>
        {
            if (e is ActivityEnded end)
            {
                ended.Add(end.ActivityId);
            }
        }));
        await Hook(AgentVendor.Claude, "UserPromptSubmit");
        Installed("codex");

        await _connector.ConnectAsync([AgentVendor.Codex]);

        ended.Should().BeEmpty();
    }

    [Fact]
    public async Task Disconnect_ends_only_that_agents_sessions_and_keeps_listening_for_the_rest()
    {
        Installed("claude", "codex");
        await _connector.ConnectAllAsync();
        var ended = new List<string>();
        using var watch = _provider.Events.Subscribe(new Core.Reactive.DelegateObserver<ActivityEvent>(e =>
        {
            if (e is ActivityEnded end)
            {
                ended.Add(end.ActivityId);
            }
        }));
        await Hook(AgentVendor.Claude, "UserPromptSubmit", "c");
        await Hook(AgentVendor.Codex, "UserPromptSubmit", "x");

        await _connector.DisconnectAsync(AgentVendor.Codex);

        ended.Should().Equal("agent:codex:x");
        File.Exists(CodexConfig).Should().BeFalse("it held only Notch's hooks");
        State(AgentVendor.Codex).Should().Be(AgentConnectionState.Ready);
        _provider.Status.Should().Be(HookServerStatus.Listening);
        _tokens.DidNotReceive().RemoveFromEnvironment();
    }

    [Fact]
    public async Task Disconnecting_the_last_agent_cleans_up()
    {
        Installed("codex");
        await _connector.ConnectAllAsync();

        await _connector.DisconnectAsync(AgentVendor.Codex);

        File.Exists(PortFile).Should().BeFalse();
        _provider.Status.Should().Be(HookServerStatus.NotConnected);
        _tokens.Received().RemoveFromEnvironment();
    }

    [Fact]
    public async Task An_agent_installed_later_is_offered_until_turned_down()
    {
        Installed("claude");
        await _connector.StartAsync();
        _connector.Offers.Should().BeEmpty("nothing is connected yet: the first run covers it");
        await _connector.ConnectAllAsync();
        var noticed = new TaskCompletionSource();
        _connector.Changed += (_, _) =>
        {
            if (_connector.Offers.Count > 0)
            {
                noticed.TrySetResult();
            }
        };

        Installed("codex"); // the folder watcher sees it
        await noticed.Task.WaitAsync(TimeSpan.FromSeconds(10));

        _connector.Offers.Should().ContainSingle().Which.Vendor.Should().Be(AgentVendor.Codex);
        _connector.DismissOffer(AgentVendor.Codex);
        _connector.Offers.Should().BeEmpty();
        State(AgentVendor.Codex).Should().Be(AgentConnectionState.Ready, "it can still be connected in Settings");
    }
}
