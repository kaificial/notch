using System.Text.Json;
using Notch.Agents.Install;

namespace Notch.App.Hosting;

/// <summary>
/// Runs in Velopack's uninstall hook, before Notch's files get deleted. It takes our hooks out of every agent's config,
/// so no agent is left calling a program that's gone. No UI, no host, no log file. Every step stands alone: one broken
/// config shouldn't stop the others, or the uninstall.
/// </summary>
internal static class UninstallCleanup
{
    public static void Run()
    {
        var shim = Path.Combine(AppContext.BaseDirectory, ShimCommand.FileName);
        IHookInstaller[] installers =
        [
            new ClaudeHookInstaller(ClaudeHookInstaller.DefaultClaudeDir, shim, TimeProvider.System),
            new CodexHookInstaller(CodexHookInstaller.DefaultCodexHome, shim, TimeProvider.System),
            new GrokHookInstaller(GrokHookInstaller.DefaultGrokDir, shim, TimeProvider.System),
        ];
        foreach (var installer in installers)
        {
            Try(() => installer.Uninstall());
        }

        Try(new HookTokenStore().RemoveFromEnvironment);
    }

    private static void Try(Action step)
    {
        try
        {
            step();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or System.Security.SecurityException)
        {
            // The file is locked or we can't read it, so leave it be.
        }
    }
}
