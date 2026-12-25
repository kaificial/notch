using System.ComponentModel;
using System.Diagnostics;
using Notch.Agents.Adapters;
using Notch.Agents.Install;
using Notch.Core.Agents;

namespace Notch.Agents;

/// <summary>Finds the agents' own programs, for people who installed one but haven't run it yet.</summary>
public interface IAgentPrograms
{
    bool IsInstalled(AgentVendor vendor);
}

/// <summary>
/// Looks on PATH and in the install folders the vendors document. We read PATH fresh from the user and machine
/// environment, because Notch's own copy won't know about an agent installed while it's running.
/// </summary>
public sealed class AgentPrograms : IAgentPrograms
{
    private static readonly string[] Extensions = [".exe", ".cmd"];

    public bool IsInstalled(AgentVendor vendor)
    {
        var name = AgentNames.Slug(vendor); // claude, codex, grok: these are the program names too
        return Folders(vendor).Any(folder => Extensions.Any(ext => Exists(folder, name + ext)));
    }

    private static IEnumerable<string> Folders(AgentVendor vendor)
    {
        if (vendor == AgentVendor.Codex)
        {
            // Where CODEX_INSTALL_DIR points by default on Windows, according to the docs.
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "OpenAI", "Codex", "bin");
        }

        foreach (var target in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
        {
            foreach (var folder in (Environment.GetEnvironmentVariable("PATH", target) ?? string.Empty)
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                yield return folder;
            }
        }
    }

    private static bool Exists(string folder, string file)
    {
        try
        {
            return File.Exists(Path.Combine(folder.Trim('"'), file));
        }
        catch (ArgumentException)
        {
            return false; // someone's PATH has a broken entry
        }
    }
}

/// <summary>Runs the hook shim like an agent would, to test the connection.</summary>
public interface IHookHelper
{
    /// <summary>Is the shim where the hooks say it is?</summary>
    bool Exists { get; }

    /// <summary>
    /// Runs <c>notch-hook.exe {vendor} {event}</c> with <paramref name="body"/> on stdin and gives back its exit code.
    /// </summary>
    Task<int> RunAsync(string vendorSlug, string eventName, string body, CancellationToken ct);
}

/// <inheritdoc cref="IHookHelper"/>
public sealed class HookHelper(string shimPath) : IHookHelper
{
    public bool Exists => File.Exists(shimPath);

    public async Task<int> RunAsync(string vendorSlug, string eventName, string body, CancellationToken ct)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(shimPath)
            {
                ArgumentList = { vendorSlug, eventName },
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
            },
        };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new IOException($"{ShimCommand.FileName} could not start: {ex.Message}", ex);
        }

        try
        {
            try
            {
                await process.StandardInput.WriteAsync(body.AsMemory(), ct).ConfigureAwait(false);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // It quit without reading. The exit code tells us why.
            }

            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            process.Kill();
            throw;
        }
    }
}
