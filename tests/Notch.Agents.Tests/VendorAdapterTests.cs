using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Notch.Agents.Adapters;
using Notch.Agents.Hooks;
using Notch.Agents.Install;
using Notch.Agents.Tracking;
using Notch.Core.Activities;
using Notch.Core.Agents;
using Notch.Core.Settings;

namespace Notch.Agents.Tests;

/// <summary>Codex and Grok through the shared provider, and how we deal with each vendor's quirks.</summary>
public sealed class VendorAdapterTests : IAsyncDisposable
{
    private const string Shim = @"C:\Notch\notch-hook.exe";
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero));
    private readonly List<ActivityEvent> _events = [];
    private readonly List<ActivityEvent> _rosters = [];
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "notch-vendors-" + Guid.NewGuid().ToString("N"));
    private readonly IHookTokenStore _tokens = Substitute.For<IHookTokenStore>();
    private readonly AgentProvider _provider;
    private AgentsSettings _options = AgentsSettings.Default with
    {
        Claude = new(Enabled: true, Connected: true),
        Codex = new(Enabled: true, Connected: true),
        Grok = new(Enabled: true, Connected: true),
    };

    public VendorAdapterTests()
    {
        _tokens.GetOrCreate().Returns("token");
        _provider = new AgentProvider(
            () => _options,
            _tokens,
            [
                new ClaudeAdapter(new ClaudeHookInstaller(Path.Combine(_dir, "claude"), Shim, _time)),
                new CodexAdapter(new CodexHookInstaller(Path.Combine(_dir, "codex"), Shim, _time)),
                new GrokAdapter(new GrokHookInstaller(Path.Combine(_dir, "grok"), Shim, _time)),
            ],
            new ShimConfig(Path.Combine(_dir, "notch", "hook.json")),
            _time,
            NullLogger<AgentProvider>.Instance);
        _provider.Events.Subscribe(new Observer(e =>
        {
            lock (_events)
            {
                if (e is ActivityStarted { Activity.Kind: ActivityKind.AgentRoster } or ActivityUpdated { Activity.Kind: ActivityKind.AgentRoster }
                    or ActivityEnded { ActivityId: AgentRosterState.ActivityId })
                {
                    _rosters.Add(e);
                }
                else
                {
                    _events.Add(e);
                }
            }
        }));
        _provider.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private Task<string?> Hook(AgentVendor vendor, string name, string json) =>
        _provider.HandleAsync(new HookRequest(name, json, vendor), CancellationToken.None);

    private static string Codex(string name, string extra = "") =>
        $"{{\"session_id\":\"thr_1\",\"cwd\":\"C:\\\\src\\\\api\",\"hook_event_name\":\"{name}\",\"model\":\"gpt-5.5-codex\",\"turn_id\":\"t1\"{extra}}}";

    private static string Grok(string name, string extra = "") =>
        $"{{\"sessionId\":\"g1\",\"cwd\":\"C:\\\\src\\\\web\",\"workspaceRoot\":\"C:\\\\src\\\\web\",\"hookEventName\":\"{name}\"{extra}}}";

    private Activity LastActivity()
    {
        lock (_events)
        {
            return _events.Select(e => e switch
            {
                ActivityStarted s => s.Activity,
                ActivityUpdated u => u.Activity,
                _ => null,
            }).Last(a => a is not null)!;
        }
    }

    private AgentSession LastSession() => ((AgentSessionState)LastActivity().State).Session;

    /// <summary>Lets the step smoother show a step it was holding back.</summary>
    private void Settle() => _time.Advance(TimeSpan.FromSeconds(5));

    [Fact]
    public async Task A_codex_session_shows_with_its_vendor_and_id()
    {
        await Hook(AgentVendor.Codex, "UserPromptSubmit", Codex("UserPromptSubmit", ",\"prompt\":\"fix it\""));
        await Hook(AgentVendor.Codex, "PreToolUse", Codex("PreToolUse", ",\"tool_name\":\"Bash\",\"tool_use_id\":\"c1\",\"tool_input\":{\"command\":\"dotnet test\"}"));
        Settle();

        LastActivity().Id.Should().Be("agent:codex:thr_1");
        LastSession().Vendor.Should().Be(AgentVendor.Codex);
        LastSession().Label.Should().Be("api");
        LastSession().Main.Step.Text.Should().Be("Running dotnet test");
    }

    [Fact]
    public async Task Codex_apply_patch_reads_as_editing_the_first_file()
    {
        const string Patch = "*** Begin Patch\\n*** Update File: src/App.cs\\n@@\\n-a\\n+b\\n*** End Patch";
        await Hook(AgentVendor.Codex, "PreToolUse", Codex("PreToolUse", $",\"tool_name\":\"apply_patch\",\"tool_input\":{{\"command\":\"{Patch}\"}}"));

        LastSession().Main.Step.Should().Match<AgentStep>(s => s.Phase == AgentPhase.Editing && s.Text == "Editing App.cs");
    }

    [Fact]
    public async Task A_codex_permission_is_held_and_allow_has_no_session_rule()
    {
        var held = Hook(AgentVendor.Codex, "PermissionRequest", Codex("PermissionRequest", ",\"tool_name\":\"Read\",\"tool_input\":{\"file_path\":\"C:\\\\src\\\\api\\\\a.cs\"}"));
        var ask = LastSession().Pending.Should().BeOfType<PermissionAsk>().Subject;
        ask.CanAllowForSession.Should().BeFalse("Codex fails closed on updatedPermissions");

        await _provider.ExecuteAsync(new PermissionChoice(ask.Id, AgentChoice.AllowForSession), CancellationToken.None);

        var decision = JsonNode.Parse((await held)!)!["hookSpecificOutput"]!;
        decision["hookEventName"]!.GetValue<string>().Should().Be("PermissionRequest");
        decision["decision"]!["behavior"]!.GetValue<string>().Should().Be("allow");
        decision["decision"]!["updatedPermissions"].Should().BeNull();
    }

    [Fact]
    public async Task Stopping_a_codex_session_denies_its_next_tool_with_a_reason()
    {
        await Hook(AgentVendor.Codex, "UserPromptSubmit", Codex("UserPromptSubmit"));
        await _provider.ExecuteAsync(new StopAgent(AgentVendor.Codex, "thr_1"), CancellationToken.None);

        var reply = JsonNode.Parse((await Hook(AgentVendor.Codex, "PreToolUse", Codex("PreToolUse", ",\"tool_name\":\"Bash\",\"tool_input\":{\"command\":\"ls\"}")))!)!;

        reply["continue"].Should().BeNull("Codex ignores continue:false on PreToolUse");
        reply["hookSpecificOutput"]!["permissionDecision"]!.GetValue<string>().Should().Be("deny");
        reply["hookSpecificOutput"]!["permissionDecisionReason"]!.GetValue<string>().Should().Be(CodexAdapter.StopMessage);
    }

    [Fact]
    public async Task A_grok_session_is_read_from_camel_case()
    {
        await Hook(AgentVendor.Grok, "UserPromptSubmit", Grok("UserPromptSubmit"));
        await Hook(AgentVendor.Grok, "PreToolUse", Grok("PreToolUse", ",\"toolName\":\"read_file\",\"toolInput\":{\"filePath\":\"C:\\\\src\\\\web\\\\index.ts\"}"));
        Settle();

        LastActivity().Id.Should().Be("agent:grok:g1");
        LastSession().Vendor.Should().Be(AgentVendor.Grok);
        LastSession().Main.Step.Should().Match<AgentStep>(s => s.Phase == AgentPhase.Reading && s.Text == "Reading index.ts");
    }

    [Fact]
    public async Task Stopping_a_grok_session_denies_its_next_tool()
    {
        await Hook(AgentVendor.Grok, "UserPromptSubmit", Grok("UserPromptSubmit"));
        await _provider.ExecuteAsync(new StopAgent(AgentVendor.Grok, "g1"), CancellationToken.None);

        var reply = JsonNode.Parse((await Hook(AgentVendor.Grok, "PreToolUse", Grok("PreToolUse", ",\"toolName\":\"bash\",\"toolInput\":{}")))!)!;

        reply["decision"]!.GetValue<string>().Should().Be("deny");
        reply["reason"]!.GetValue<string>().Should().Be(GrokAdapter.StopReason);
    }

    [Fact]
    public async Task Grok_calling_claude_code_hooks_is_ignored()
    {
        // Grok reads ~/.claude/settings.json too, so Claude's hooks get called with Grok's bodies.
        (await Hook(AgentVendor.Claude, "PreToolUse", Grok("PreToolUse", ",\"toolName\":\"bash\",\"toolInput\":{}"))).Should().BeNull();

        _events.Should().BeEmpty();
    }

    [Fact]
    public async Task The_same_session_id_from_two_agents_is_two_sessions()
    {
        await Hook(AgentVendor.Claude, "UserPromptSubmit", "{\"session_id\":\"same\",\"cwd\":\"C:\\\\a\",\"hook_event_name\":\"UserPromptSubmit\"}");
        await Hook(AgentVendor.Codex, "UserPromptSubmit", "{\"session_id\":\"same\",\"cwd\":\"C:\\\\b\",\"hook_event_name\":\"UserPromptSubmit\"}");

        _events.OfType<ActivityStarted>().Select(e => e.ActivityId).Should().Equal("agent:claude:same", "agent:codex:same");
    }

    [Fact]
    public async Task A_disabled_agent_is_ignored()
    {
        _options = _options with { Codex = new(Enabled: false, Connected: true) };

        (await Hook(AgentVendor.Codex, "UserPromptSubmit", Codex("UserPromptSubmit"))).Should().BeNull();

        _events.Should().BeEmpty();
    }

    [Fact]
    public async Task A_stop_left_over_after_the_turn_ends_does_not_touch_the_next_prompt()
    {
        await Hook(AgentVendor.Claude, "UserPromptSubmit", "{\"session_id\":\"s\",\"cwd\":\"\",\"hook_event_name\":\"UserPromptSubmit\"}");
        await _provider.ExecuteAsync(new StopAgent(AgentVendor.Claude, "s"), CancellationToken.None);
        await Hook(AgentVendor.Claude, "Stop", "{\"session_id\":\"s\",\"cwd\":\"\",\"hook_event_name\":\"Stop\"}");

        (await Hook(AgentVendor.Claude, "UserPromptSubmit", "{\"session_id\":\"s\",\"cwd\":\"\",\"hook_event_name\":\"UserPromptSubmit\"}")).Should().BeNull();
        (await Hook(AgentVendor.Claude, "PreToolUse", "{\"session_id\":\"s\",\"cwd\":\"\",\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"Read\",\"tool_input\":{}}")).Should().BeNull();
    }

    [Fact]
    public async Task Listening_writes_the_port_for_the_shim()
    {
        var port = await _provider.ListenAsync();

        port.Should().BeGreaterThan(0);
        File.ReadAllText(Path.Combine(_dir, "notch", "hook.json")).Should().Contain($"\"port\": {port}");
        _provider.Status.Should().Be(HookServerStatus.Listening);
    }

    [Fact]
    public async Task A_taken_port_is_replaced_by_a_free_one()
    {
        await _provider.StopAsync(CancellationToken.None);
        using var other = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        other.Server.ExclusiveAddressUse = true;
        other.Start();
        var taken = ((System.Net.IPEndPoint)other.LocalEndpoint).Port;
        _options = _options with { Port = taken };

        await _provider.StartAsync(CancellationToken.None);

        _provider.Status.Should().Be(HookServerStatus.Listening);
        _provider.Port.Should().NotBe(taken).And.BeGreaterThan(0);
        File.ReadAllText(Path.Combine(_dir, "notch", "hook.json")).Should().Contain($"\"port\": {_provider.Port}");
    }

    [Theory]
    [InlineData("sessionId", "session_id")]
    [InlineData("hookEventName", "hook_event_name")]
    [InlineData("session_id", "session_id")]
    [InlineData("toolInput", "tool_input")]
    public void Camel_case_keys_become_snake_case(string key, string expected) => GrokAdapter.SnakeCase(key).Should().Be(expected);

    [Fact]
    public void A_patch_lists_every_file_it_touches() =>
        ToolClassifier.PatchFiles("*** Begin Patch\r\n*** Add File: a.txt\r\n+x\r\n*** Delete File: b.txt\r\n*** Update File: c/d.cs\r\n*** End Patch")
            .Should().Equal("a.txt", "b.txt", "c/d.cs");

    [Theory]
    [InlineData("/notch/hooks/PreToolUse", AgentVendor.Claude, null)]
    [InlineData("/notch/hooks/claude/Stop", AgentVendor.Claude, "Stop")]
    [InlineData("/notch/hooks/codex/PermissionRequest", AgentVendor.Codex, "PermissionRequest")]
    [InlineData("/notch/hooks/grok/PreToolUse", AgentVendor.Grok, "PreToolUse")]
    [InlineData("/notch/hooks/cursor/PreToolUse", AgentVendor.Claude, null)]
    [InlineData("/notch/hooks/codex/a/b", AgentVendor.Claude, null)]
    [InlineData("/notch/hooks/", AgentVendor.Claude, null)]
    [InlineData("/other", AgentVendor.Claude, null)]
    public void Hook_paths_route_to_a_vendor(string path, AgentVendor vendor, string? eventName) =>
        HookServer.Route(path).Should().Be((vendor, eventName));

    private sealed class Observer(Action<ActivityEvent> onNext) : IObserver<ActivityEvent>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(ActivityEvent value) => onNext(value);
    }
}
