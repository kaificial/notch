using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Notch.Agents.Adapters;
using Notch.Core.Agents;

namespace Notch.Agents.Hooks;

/// <summary>One hook call that passed the token check, on its way to the handler.</summary>
/// <param name="EventName">The last bit of the path: <c>/notch/hooks/codex/PreToolUse</c> → <c>PreToolUse</c>.</param>
/// <param name="Vendor">The agent, which is the bit before that.</param>
/// <param name="Pid">
/// The hook shim's process id (<see cref="HookServer.PidHeader"/>). Its parents lead us to the agent's terminal.
/// </param>
public sealed record HookRequest(string EventName, string Body, AgentVendor Vendor = AgentVendor.Claude, int? Pid = null);

/// <summary>
/// Where the hooks call in: a tiny HTTP/1.1 server, on <c>127.0.0.1</c> only. It's built on a raw
/// <see cref="TcpListener"/>, so there's no URL reservation, no admin rights and no web stack eating memory. One
/// request per connection (<c>Connection: close</c>). It turns away anything without the bearer token, with a Host that
/// isn't the loopback port, or with an <c>Origin</c> header (that's a browser page). If the connection closes while the
/// handler is holding a reply (Claude Code timed out, or the terminal answered), the handler's token gets cancelled.
/// </summary>
public sealed class HookServer : IAsyncDisposable
{
    private const string PathPrefix = "/notch/hooks/";

    /// <summary>The hook shim's process id. We only use it to find the terminal window for "Open terminal".</summary>
    public const string PidHeader = "x-notch-pid";
    private const int MaxHeaderBytes = 16 * 1024;
    private const int MaxBodyBytes = 4 * 1024 * 1024;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);

    private readonly Func<string> _token;
    private readonly Func<HookRequest, CancellationToken, Task<string?>> _handler;
    private readonly CancellationTokenSource _stop = new();
    private TcpListener? _listener;
    private Task? _loop;

    /// <param name="token">
    /// The current bearer token. We read it on every request, so a reconnect counts right away.
    /// </param>
    /// <param name="handler">Gives back the reply JSON, or null for an empty 200.</param>
    public HookServer(Func<string> token, Func<HookRequest, CancellationToken, Task<string?>> handler)
    {
        _token = token;
        _handler = handler;
    }

    public int Port { get; private set; }

    /// <summary>
    /// Starts listening. Port 0 picks a free one. Throws <see cref="SocketException"/> if the port is taken.
    /// </summary>
    public void Start(int port)
    {
        if (_listener is not null)
        {
            throw new InvalidOperationException("Already started.");
        }

        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Server.ExclusiveAddressUse = true;
        listener.Start();
        _listener = listener;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _loop = AcceptLoopAsync(listener, _stop.Token);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        _listener?.Stop();
        if (_loop is not null)
        {
            try
            {
                await _loop.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                // Shutting down.
            }
        }

        _stop.Dispose();
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }

            _ = Task.Run(() => ServeAsync(client, ct), CancellationToken.None);
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken stopping)
    {
        using var _ = client;
        try
        {
            client.NoDelay = true;
            var stream = client.GetStream();
            HttpParse parsed;
            using (var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(stopping))
            {
                readTimeout.CancelAfter(ReadTimeout);
                parsed = await ReadRequestAsync(stream, readTimeout.Token).ConfigureAwait(false);
            }

            var status = Check(parsed);
            if (status != 200)
            {
                await WriteAsync(stream, status, null, stopping).ConfigureAwait(false);
                return;
            }

            // Keep an eye out for the other side hanging up while the handler holds the reply.
            using var held = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            var watch = WatchForCloseAsync(stream, held);
            string? reply;
            try
            {
                reply = await _handler(new HookRequest(parsed.EventName!, parsed.Body ?? string.Empty, parsed.Vendor, PidOf(parsed.Headers)), held.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                reply = null; // our bugs should never block the agent, so reply empty and move on
            }

            if (!held.IsCancellationRequested)
            {
                await WriteAsync(stream, 200, reply, stopping).ConfigureAwait(false);
            }

            await held.CancelAsync().ConfigureAwait(false);
            await watch.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidDataException)
        {
            // The other side left or sent garbage, so there's nothing to answer.
        }
    }

    private static int? PidOf(Dictionary<string, string> headers) =>
        headers.TryGetValue(PidHeader, out var text) && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var pid) && pid > 0 ? pid : null;

    private int Check(HttpParse r)
    {
        if (r.Method != "POST")
        {
            return 405;
        }

        if (r.Headers.ContainsKey("origin"))
        {
            return 403; // a browser page, no way
        }

        if (!r.Headers.TryGetValue("host", out var host) || !IsLoopbackHost(host))
        {
            return 403;
        }

        if (!r.Headers.TryGetValue("authorization", out var auth) || !TokenMatches(auth))
        {
            return 401;
        }

        return r.EventName is { Length: > 0 } ? 200 : 404;
    }

    private bool IsLoopbackHost(string host) =>
        string.Equals(host, $"127.0.0.1:{Port.ToString(CultureInfo.InvariantCulture)}", StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, $"localhost:{Port.ToString(CultureInfo.InvariantCulture)}", StringComparison.OrdinalIgnoreCase);

    private bool TokenMatches(string authorization)
    {
        const string Bearer = "Bearer ";
        var expected = _token();
        if (expected.Length == 0 || !authorization.StartsWith(Bearer, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var given = Encoding.UTF8.GetBytes(authorization[Bearer.Length..].Trim());
        return CryptographicOperations.FixedTimeEquals(given, Encoding.UTF8.GetBytes(expected));
    }

    private static async Task WatchForCloseAsync(NetworkStream stream, CancellationTokenSource held)
    {
        var buffer = new byte[1];
        try
        {
            var read = await stream.ReadAsync(buffer, held.Token).ConfigureAwait(false);
            if (read == 0)
            {
                await held.CancelAsync().ConfigureAwait(false); // they hung up, so drop the card
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            if (!held.IsCancellationRequested && ex is IOException)
            {
                await held.CancelAsync().ConfigureAwait(false);
            }
        }
    }

    private static async Task WriteAsync(NetworkStream stream, int status, string? body, CancellationToken ct)
    {
        var bytes = body is null ? [] : Encoding.UTF8.GetBytes(body);
        var reason = status switch
        {
            200 => "OK",
            401 => "Unauthorized",
            403 => "Forbidden",
            404 => "Not Found",
            405 => "Method Not Allowed",
            _ => "Error",
        };
        var head = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"HTTP/1.1 {status} {reason}\r\n")
            .Append(CultureInfo.InvariantCulture, $"Content-Length: {bytes.Length}\r\n")
            .Append(bytes.Length > 0 ? "Content-Type: application/json\r\n" : string.Empty)
            .Append("Connection: close\r\n\r\n")
            .ToString();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct).ConfigureAwait(false);
        if (bytes.Length > 0)
        {
            await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        }

        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary><c>/notch/hooks/{vendor}/{event}</c>. Anything else has no event and gets a 404.</summary>
    internal static (AgentVendor Vendor, string? EventName) Route(string path)
    {
        if (!path.StartsWith(PathPrefix, StringComparison.Ordinal))
        {
            return (AgentVendor.Claude, null);
        }

        var parts = path[PathPrefix.Length..].Split('/');
        return parts switch
        {
            [var slug, { Length: > 0 } name] when AgentNames.FromSlug(slug) is { } vendor => (vendor, name),
            _ => (AgentVendor.Claude, null),
        };
    }

    internal sealed record HttpParse(string Method, string? EventName, Dictionary<string, string> Headers, string? Body, AgentVendor Vendor = AgentVendor.Claude);

    /// <summary>Reads the request line, the headers and a Content-Length body (the shim always sends one).</summary>
    internal static async Task<HttpParse> ReadRequestAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new List<byte>(4096);
        var chunk = new byte[4096];
        int headerEnd;
        while ((headerEnd = IndexOfHeaderEnd(buffer)) < 0)
        {
            if (buffer.Count > MaxHeaderBytes)
            {
                throw new InvalidDataException("Headers too large.");
            }

            var read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read == 0)
            {
                throw new InvalidDataException("Connection closed before the headers ended.");
            }

            buffer.AddRange(chunk.AsSpan(0, read));
        }

        var headText = Encoding.ASCII.GetString(buffer.GetRange(0, headerEnd).ToArray());
        var lines = headText.Split("\r\n");
        var requestLine = lines[0].Split(' ');
        if (requestLine.Length < 2)
        {
            throw new InvalidDataException("Bad request line.");
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                headers[line[..colon].Trim().ToLowerInvariant()] = line[(colon + 1)..].Trim();
            }
        }

        var path = requestLine[1];
        var query = path.IndexOf('?', StringComparison.Ordinal);
        if (query >= 0)
        {
            path = path[..query];
        }

        var (vendor, eventName) = Route(path);

        var rest = buffer.GetRange(headerEnd + 4, buffer.Count - headerEnd - 4);
        byte[] body;
        if (headers.TryGetValue("content-length", out var lengthText) && int.TryParse(lengthText, NumberStyles.None, CultureInfo.InvariantCulture, out var length))
        {
            if (length > MaxBodyBytes)
            {
                throw new InvalidDataException("Body too large.");
            }

            body = await ReadExactlyAsync(stream, rest, length, ct).ConfigureAwait(false);
        }
        else
        {
            body = [];
        }

        return new HttpParse(requestLine[0].ToUpperInvariant(), eventName, headers, Encoding.UTF8.GetString(body), vendor);
    }

    private static int IndexOfHeaderEnd(List<byte> buffer)
    {
        for (var i = 0; i + 3 < buffer.Count; i++)
        {
            if (buffer[i] == '\r' && buffer[i + 1] == '\n' && buffer[i + 2] == '\r' && buffer[i + 3] == '\n')
            {
                return i;
            }
        }

        return -1;
    }

    private static async Task<byte[]> ReadExactlyAsync(Stream stream, List<byte> already, int length, CancellationToken ct)
    {
        var body = new byte[length];
        var have = Math.Min(already.Count, length);
        already.CopyTo(0, body, 0, have);
        if (have < length)
        {
            await stream.ReadExactlyAsync(body.AsMemory(have, length - have), ct).ConfigureAwait(false);
        }

        return body;
    }
}
