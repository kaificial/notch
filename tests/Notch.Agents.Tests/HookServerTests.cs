using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Notch.Agents.Hooks;

namespace Notch.Agents.Tests;

public sealed class HookServerTests : IAsyncDisposable
{
    private const string Token = "secret-token";
    private readonly List<HookRequest> _seen = [];
    private readonly HookServer _server;
    private readonly HttpClient _http = new();
    private readonly TaskCompletionSource<string?> _reply = new();
    private CancellationToken _handlerToken;

    public HookServerTests()
    {
        _server = new HookServer(() => Token, async (request, ct) =>
        {
            lock (_seen)
            {
                _seen.Add(request);
            }

            _handlerToken = ct;
            return await _reply.Task.WaitAsync(ct);
        });
        _server.Start(0);
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _server.DisposeAsync();
    }

    private HttpRequestMessage Post(string path, string body = "{\"session_id\":\"s\"}", string? token = Token)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_server.Port}{path}")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (token is not null)
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return message;
    }

    [Fact]
    public async Task Passes_an_authenticated_hook_to_the_handler_and_returns_its_reply()
    {
        _reply.SetResult("{\"ok\":true}");

        using var response = await _http.SendAsync(Post("/notch/hooks/claude/PreToolUse"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("{\"ok\":true}");
        _seen.Should().ContainSingle(r => r.EventName == "PreToolUse" && r.Body == "{\"session_id\":\"s\"}");
    }

    [Fact]
    public async Task A_null_reply_is_an_empty_200()
    {
        _reply.SetResult(null);

        using var response = await _http.SendAsync(Post("/notch/hooks/claude/Stop"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong")]
    public async Task Refuses_a_missing_or_wrong_token(string? token)
    {
        using var response = await _http.SendAsync(Post("/notch/hooks/claude/Stop", token: token));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        _seen.Should().BeEmpty();
    }

    [Fact]
    public async Task Refuses_browser_requests()
    {
        var message = Post("/notch/hooks/claude/Stop");
        message.Headers.Add("Origin", "https://evil.example");

        using var response = await _http.SendAsync(message);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _seen.Should().BeEmpty();
    }

    [Fact]
    public async Task Refuses_a_foreign_host_header()
    {
        var message = Post("/notch/hooks/claude/Stop");
        message.Headers.Host = "attacker.example";

        using var response = await _http.SendAsync(message);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Unknown_paths_are_not_found()
    {
        using var response = await _http.SendAsync(Post("/other"));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_closed_connection_cancels_a_held_handler()
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, _server.Port);
        var stream = client.GetStream();
        var body = "{\"session_id\":\"s\"}";
        var request = $"POST /notch/hooks/claude/PermissionRequest HTTP/1.1\r\nHost: 127.0.0.1:{_server.Port}\r\nAuthorization: Bearer {Token}\r\nContent-Length: {body.Length}\r\n\r\n{body}";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request));

        await WaitUntil(() => _seen.Count == 1);
        client.Close();

        await WaitUntil(() => _handlerToken.IsCancellationRequested);
        _handlerToken.IsCancellationRequested.Should().BeTrue();
    }

    [Fact]
    public void A_busy_port_throws()
    {
        var act = () =>
        {
            var other = new HookServer(() => Token, (_, _) => Task.FromResult<string?>(null));
            other.Start(_server.Port);
        };

        act.Should().Throw<SocketException>();
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10);
        }
    }
}
