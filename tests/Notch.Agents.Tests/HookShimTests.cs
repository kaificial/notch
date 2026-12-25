using System.Text;
using Notch.Agents.Hooks;
using Notch.HookShim;

namespace Notch.Agents.Tests;

/// <summary>The hook shim against a real hook server on loopback.</summary>
public sealed class HookShimTests : IAsyncDisposable
{
    private const string Token = "shim-token";
    private readonly List<HookRequest> _seen = [];
    private readonly HookServer _server;

    public HookShimTests()
    {
        _server = new HookServer(() => Token, (request, _) =>
        {
            lock (_seen)
            {
                _seen.Add(request);
            }

            return Task.FromResult<string?>("{\"decision\":\"deny\"}");
        });
        _server.Start(0);
    }

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    private static async Task<(int Exit, string Output)> Run(string[] args, ShimEnvironment env, string body = "{\"session_id\":\"s\"}")
    {
        using var stdin = new MemoryStream(Encoding.UTF8.GetBytes(body));
        using var stdout = new MemoryStream();
        var exit = await Shim.RunAsync(args, stdin, stdout, env);
        return (exit, Encoding.UTF8.GetString(stdout.ToArray()));
    }

    private ShimEnvironment Env(string? token = Token) => new(() => _server.Port, () => token);

    [Fact]
    public async Task Forwards_the_body_to_the_vendors_path_and_prints_the_reply()
    {
        var (exit, output) = await Run(["codex", "PreToolUse"], Env(), "{\"session_id\":\"thr_1\",\"hook_event_name\":\"PreToolUse\"}");

        exit.Should().Be(0);
        output.Should().Be("{\"decision\":\"deny\"}");
        _seen.Should().ContainSingle().Which.Should().Be(new HookRequest("PreToolUse", "{\"session_id\":\"thr_1\",\"hook_event_name\":\"PreToolUse\"}", Core.Agents.AgentVendor.Codex, Environment.ProcessId));
    }

    [Theory]
    [InlineData("user", "old", "user")]
    [InlineData(null, "process", "process")]
    [InlineData("", "process", "process")]
    [InlineData(null, null, null)]
    public void The_users_current_token_beats_the_one_a_terminal_inherited(string? user, string? process, string? expected) =>
        ShimEnvironment.ChooseToken(user, process).Should().Be(expected);

    [Fact]
    public async Task A_wrong_token_fails_open()
    {
        (await Run(["grok", "Stop"], Env("nope"))).Should().Be((0, string.Empty));
    }

    [Fact]
    public async Task Notch_not_running_fails_open()
    {
        var port = _server.Port;
        await _server.DisposeAsync();

        (await Run(["codex", "Stop"], new ShimEnvironment(() => port, () => Token))).Should().Be((0, string.Empty));
    }

    [Fact]
    public async Task Not_connected_fails_open() =>
        (await Run(["codex", "Stop"], new ShimEnvironment(() => null, () => Token))).Should().Be((0, string.Empty));

    [Theory]
    [InlineData]
    [InlineData("codex")]
    [InlineData("codex", "Pre/../x")]
    [InlineData("codex", "Stop", "extra")]
    public async Task Bad_arguments_fail_open_without_calling_notch(params string[] args)
    {
        (await Run(args, Env())).Should().Be((0, string.Empty));
        _seen.Should().BeEmpty();
    }

    [Fact]
    public void The_port_file_is_read_and_anything_odd_is_no_port()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "{ \"port\": 4242, \"pid\": 77 }");
            ShimEnvironment.ReadPort(file, pid => pid == 77).Should().Be(4242);
            ShimEnvironment.ReadPort(file, _ => false).Should().BeNull("Notch crashed and left the file behind");
            File.WriteAllText(file, "{ \"port\": 4242 }");
            ShimEnvironment.ReadPort(file, _ => true).Should().BeNull();
            File.WriteAllText(file, "{ \"port\": 0, \"pid\": 77 }");
            ShimEnvironment.ReadPort(file, _ => true).Should().BeNull();
            File.WriteAllText(file, "not json");
            ShimEnvironment.ReadPort(file, _ => true).Should().BeNull();
            ShimEnvironment.ReadPort(file + ".missing", _ => true).Should().BeNull();
        }
        finally
        {
            File.Delete(file);
        }
    }
}
