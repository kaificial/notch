using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Notch.HookShim;

/// <summary>How the shim finds Notch: the port file and the token. Tests can swap this out.</summary>
/// <param name="Port">The hook server's port, or null if Notch isn't connected.</param>
/// <param name="Token">The bearer token, or null.</param>
internal sealed record ShimEnvironment(Func<int?> Port, Func<string?> Token)
{
    public const string TokenVariable = "NOTCH_HOOK_TOKEN";

    public static string PortFile { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Notch", "hook.json");

    public static ShimEnvironment Default { get; } = new(() => ReadPort(PortFile, IsRunning), ReadToken);

    /// <summary>
    /// <c>{ "port": 4242, "pid": 77 }</c> → 4242 while process 77 is running, anything else → null. We check the
    /// process because if Notch crashed, every hook would lose about 2 s (Windows keeps retrying a refused local
    /// connection for that long).
    /// </summary>
    public static int? ReadPort(string path, Func<int, bool> isRunning)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.TryGetProperty("port", out var p) && p.TryGetInt32(out var port) && port is > 0 and < 65536
                && doc.RootElement.TryGetProperty("pid", out var i) && i.TryGetInt32(out var pid) && isRunning(pid)
                ? port
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Try the user environment first, since it always has the current token. An agent started before Connect has none
    /// in its own environment, or an old one. The process environment is the backup.
    /// </summary>
    private static string? ReadToken() =>
        ChooseToken(Environment.GetEnvironmentVariable(TokenVariable, EnvironmentVariableTarget.User), Environment.GetEnvironmentVariable(TokenVariable));

    internal static string? ChooseToken(string? user, string? process) => user is { Length: > 0 } ? user : process;
}

/// <summary>
/// Passes one hook call to Notch and prints what Notch says. It always fails open: whatever goes wrong (Notch isn't
/// running, isn't connected, a bad argument, a timeout), it exits 0 with no output, and every agent reads that as
/// "carry on". Notch is here to help, so it should never be why an agent stops working.
/// </summary>
internal static class Shim
{
    private const int MaxBodyBytes = 4 * 1024 * 1024;

    /// <summary>
    /// Longer than any hook timeout Notch writes, so the agent kills the shim at its own timeout first.
    /// </summary>
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(5);

    public static async Task<int> RunAsync(string[] args, Stream stdin, Stream stdout, ShimEnvironment env, HttpMessageHandler? handler = null)
    {
        try
        {
            if (args is not [var vendor, var eventName] || !IsName(vendor) || !IsName(eventName)
                || env.Port() is not { } port || env.Token() is not { Length: > 0 } token)
            {
                return 0;
            }

            var body = await ReadAllAsync(stdin).ConfigureAwait(false);
            if (body is null)
            {
                return 0;
            }

            using var client = new HttpClient(handler ?? new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(2), UseProxy = false }, disposeHandler: handler is null)
            {
                Timeout = RequestTimeout,
            };
            using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/notch/hooks/{vendor}/{eventName}")
            {
                Content = new ByteArrayContent(body) { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } },
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Add("X-Notch-Pid", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            using var response = await client.SendAsync(request).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return 0;
            }

            var reply = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            if (reply.Length > 0)
            {
                await stdout.WriteAsync(reply).ConfigureAwait(false);
                await stdout.FlushAsync().ConfigureAwait(false);
            }
        }
#pragma warning disable CA1031 // Fail open: nothing gets out of here.
        catch (Exception)
#pragma warning restore CA1031
        {
            // Ignored on purpose (see the class summary).
        }

        return 0;
    }

    /// <summary>Letters only (vendor slugs and event names), so nothing weird ends up in the URL.</summary>
    internal static bool IsName(string s) => s.Length is > 0 and <= 64 && s.All(char.IsAsciiLetter);

    private static async Task<byte[]?> ReadAllAsync(Stream stdin)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stdin.ReadAsync(chunk).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.Length > 0 ? buffer.ToArray() : Encoding.UTF8.GetBytes("{}");
    }
}
