using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using Notch.Core.Settings;

namespace Notch.App.Hosting;

/// <summary>Whether we launch at sign-in, the way Settings → General shows it.</summary>
public enum StartupState
{
    /// <summary>We can't read or write the Run key (the registry is locked down), so the toggle is disabled.</summary>
    Unsupported,
    Enabled,
    Disabled,

    /// <summary>
    /// Turned off in Task Manager or Settings → Apps → Startup. Only the user can turn it back on, and only there.
    /// </summary>
    DisabledByUser,
}

/// <summary>
/// Launch at sign-in for the unpackaged app: the per-user Run value <c>Notch</c>, pointing at the running Notch.exe
/// (Velopack installs keep it at <c>%LOCALAPPDATA%\NotchApp\current\Notch.exe</c>, and that path stays the same across
/// updates). The registry is the truth and settings copy it, so if someone changes it in Task Manager our settings page
/// shows that. The path quoting and state rules are in <see cref="StartupRegistration"/> (Core, unit-tested).
/// </summary>
public sealed partial class StartupTaskService(ILogger<StartupTaskService> logger)
{
    private static StartupRegistration Registration => new(new RegistryRunKey(), CurrentExe);

    /// <summary>The exe the Run value should start, which is this one.</summary>
    private static string CurrentExe => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Notch.exe");

    public Task<StartupState> GetStateAsync()
    {
        try
        {
            // Only read here. A dev build shouldn't point an installed copy's entry at itself (updates fix it instead).
            return Task.FromResult(Map(Registration.State));
        }
        catch (Exception ex) when (IsRegistryFailure(ex))
        {
            LogFailed(logger, ex);
            return Task.FromResult(StartupState.Unsupported);
        }
    }

    /// <summary>Writes or removes the Run value, and tells you the state afterwards.</summary>
    public Task<StartupState> SetEnabledAsync(bool enabled)
    {
        try
        {
            var state = Map(Registration.SetEnabled(enabled));
            LogChanged(logger, state);
            return Task.FromResult(state);
        }
        catch (Exception ex) when (IsRegistryFailure(ex))
        {
            LogFailed(logger, ex);
            return Task.FromResult(StartupState.Unsupported);
        }
    }

    public static bool IsOn(StartupState state) => state is StartupState.Enabled;

    /// <summary>True if the Run value started this process at sign-in.</summary>
    public static bool LaunchedAtSignIn => StartupRegistration.IsStartupLaunch(Environment.GetCommandLineArgs().Skip(1));

    /// <summary>
    /// For Velopack's install / update / uninstall hooks (before there's any logging): <c>true</c> registers this exe,
    /// <c>false</c> removes the value, <c>null</c> only points an existing value at this exe. Never throws.
    /// </summary>
    public static void RegisterForCurrentExe(bool? enable)
    {
        try
        {
            var registration = Registration;
            if (enable is { } on)
            {
                registration.SetEnabled(on);
            }
            else
            {
                registration.Repair();
            }
        }
        catch (Exception ex) when (IsRegistryFailure(ex))
        {
            // Nothing to log to yet. The settings page will show the real state next time.
        }
    }

    private static StartupState Map(StartupRunState state) => state switch
    {
        StartupRunState.Enabled => StartupState.Enabled,
        StartupRunState.DisabledByUser => StartupState.DisabledByUser,
        _ => StartupState.Disabled,
    };

    private static bool IsRegistryFailure(Exception ex) =>
        ex is UnauthorizedAccessException or System.Security.SecurityException or IOException or ArgumentException;

    [LoggerMessage(Level = LogLevel.Information, Message = "Launch at sign-in is now {State}")]
    private static partial void LogChanged(ILogger logger, StartupState state);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Launch at sign-in unavailable")]
    private static partial void LogFailed(ILogger logger, Exception ex);
}

/// <summary><see cref="IStartupRunKey"/> over HKCU. Just the managed registry API, no P/Invoke.</summary>
internal sealed class RegistryRunKey : IStartupRunKey
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    public string? Read(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunPath);
        return key?.GetValue(name) as string;
    }

    public void Write(string name, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunPath, writable: true);
        key.SetValue(name, value, RegistryValueKind.String);
    }

    public void Delete(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunPath, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }

    public byte[]? ReadApproved(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(ApprovedPath);
        return key?.GetValue(name) as byte[];
    }
}
