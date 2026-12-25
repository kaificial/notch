using System.Security.Cryptography;
using Notch.Agents;
using Notch.Agents.Install;
using Windows.Security.Credentials;

namespace Notch.App.Hosting;

/// <summary>
/// The token the agents' hooks use. It lives in Credential Locker under <c>Notch.Agents</c>, and in the user
/// environment variable <c>NOTCH_HOOK_TOKEN</c>. The hook shim reads that straight from the user environment and sends
/// it as its bearer token. Terminals that were already open work too, because the shim doesn't count on inheriting it.
/// </summary>
public sealed class HookTokenStore : IHookTokenStore
{
    private const string Resource = "Notch.Agents";
    private const string UserName = "hook-token";

    private readonly Lock _gate = new();
    private string? _cached;

    public string GetOrCreate()
    {
        lock (_gate)
        {
            if (_cached is not null)
            {
                return _cached;
            }

            var vault = new PasswordVault();
            if (Find(vault) is { } existing)
            {
                existing.RetrievePassword();
                _cached = existing.Password;
                return _cached;
            }

            _cached = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            vault.Add(new PasswordCredential(Resource, UserName, _cached));
            return _cached;
        }
    }

    public void PublishToEnvironment(string token)
    {
        // SetEnvironmentVariable(User) writes HKCU\Environment and broadcasts WM_SETTINGCHANGE (can take ~1 s).
        if (Environment.GetEnvironmentVariable(ClaudeHookInstaller.TokenVariable, EnvironmentVariableTarget.User) != token)
        {
            Environment.SetEnvironmentVariable(ClaudeHookInstaller.TokenVariable, token, EnvironmentVariableTarget.User);
        }

        Environment.SetEnvironmentVariable(ClaudeHookInstaller.TokenVariable, token, EnvironmentVariableTarget.Process);
    }

    public void RemoveFromEnvironment()
    {
        Environment.SetEnvironmentVariable(ClaudeHookInstaller.TokenVariable, null, EnvironmentVariableTarget.User);
        Environment.SetEnvironmentVariable(ClaudeHookInstaller.TokenVariable, null, EnvironmentVariableTarget.Process);
    }

    private static PasswordCredential? Find(PasswordVault vault)
    {
        try
        {
            // When nothing is stored, FindAllByResource throws (Element not found) instead of just returning empty.
            return vault.FindAllByResource(Resource).FirstOrDefault(c => c.UserName == UserName);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }
}
