namespace Notch.Core.Settings;

/// <summary>
/// The per-user Run key (<c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c>) and the one Task Manager keeps
/// beside it (<c>...\Explorer\StartupApproved\Run</c>). The App does it with the registry, tests fake it.
/// </summary>
public interface IStartupRunKey
{
    /// <summary>The Run value, or null if there isn't one.</summary>
    string? Read(string name);

    void Write(string name, string value);

    void Delete(string name);

    /// <summary>The StartupApproved value Task Manager writes when the user flips the entry, or null.</summary>
    byte[]? ReadApproved(string name);
}

/// <summary>Does Notch start at sign-in?</summary>
public enum StartupRunState
{
    Disabled,
    Enabled,

    /// <summary>
    /// Registered, but turned off in Task Manager → Startup apps. Only the user can turn it back on, and only there.
    /// </summary>
    DisabledByUser,
}

/// <summary>
/// Launch at sign-in for the unpackaged app: a Run value named <see cref="ValueName"/> with the quoted exe path and
/// <see cref="StartupArgument"/>. It's all pure apart from <see cref="IStartupRunKey"/>, so we can test the quoting and
/// state rules.
/// </summary>
public sealed class StartupRegistration
{
    public const string ValueName = "Notch";

    /// <summary>The Run value passes this, so a sign-in launch can skip the welcome window.</summary>
    public const string StartupArgument = "--startup";

    private readonly IStartupRunKey _key;
    private readonly string _command;

    public StartupRegistration(IStartupRunKey key, string exePath)
    {
        ArgumentNullException.ThrowIfNull(key);
        _key = key;
        _command = CommandFor(exePath);
    }

    /// <summary>
    /// The Run value for <paramref name="exePath"/>: the full path in quotes (spaces are common), then the flag.
    /// </summary>
    public static string CommandFor(string exePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exePath);
        var path = exePath.Trim().Trim('"');
        if (path.Length == 0 || path.Contains('"', StringComparison.Ordinal))
        {
            throw new ArgumentException("Not a usable exe path.", nameof(exePath)); // Windows paths can't have quotes in them
        }

        if (!Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException("The exe path must be absolute: the Run key starts it from any folder.", nameof(exePath));
        }

        return $"\"{path}\" {StartupArgument}";
    }

    /// <summary>True if the Run value started this process.</summary>
    public static bool IsStartupLaunch(IEnumerable<string> args) =>
        args?.Any(a => string.Equals(a, StartupArgument, StringComparison.OrdinalIgnoreCase)) == true;

    /// <summary>
    /// Task Manager's StartupApproved bytes. The first one is even (02, 06) when it's on and odd (03, 07) when the user
    /// turned it off. Missing or empty means it's on.
    /// </summary>
    public static bool IsApproved(byte[]? approved) => approved is not { Length: > 0 } || (approved[0] & 1) == 0;

    public StartupRunState State
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_key.Read(ValueName)))
            {
                return StartupRunState.Disabled;
            }

            return IsApproved(_key.ReadApproved(ValueName)) ? StartupRunState.Enabled : StartupRunState.DisabledByUser;
        }
    }

    /// <summary>Writes or deletes the Run value, and tells you the state afterwards.</summary>
    public StartupRunState SetEnabled(bool enabled)
    {
        if (enabled)
        {
            _key.Write(ValueName, _command);
        }
        else
        {
            _key.Delete(ValueName);
        }

        return State;
    }

    /// <summary>
    /// If it's registered for a different exe (the install moved, or a dev build registered itself), points it at this
    /// one. True if it rewrote it. If there's no entry we leave it that way, because the user turned it off.
    /// </summary>
    public bool Repair()
    {
        var current = _key.Read(ValueName);
        if (string.IsNullOrWhiteSpace(current) || string.Equals(current, _command, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        _key.Write(ValueName, _command);
        return true;
    }
}
