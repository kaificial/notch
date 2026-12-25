using Notch.Core.Activities;
using Notch.Core.Agents;
using Notch.Core.Providers;
using Notch.Core.Reactive;
using Notch.Core.Settings;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Notch.App.Hosting;

/// <summary>
/// Puts the agent settings to work on running providers. Registered before <see cref="ProviderSupervisorService"/>. The
/// window handles its own settings (hotkey, placement, fullscreen, excluded apps), and <see cref="ThemeService"/>
/// handles the theme.
/// </summary>
public sealed partial class SettingsApplier(SettingsService settings, ProviderSupervisor supervisor, ILogger<SettingsApplier> logger)
    : IHostedService, IDisposable
{
    private IDisposable? _subscription;
    private readonly SemaphoreSlim _serial = new(1, 1);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await ApplyAsync(null, settings.Current, cancellationToken);
        _subscription = settings.Changes.Subscribe(new DelegateObserver<SettingsChange>(c =>
            _ = ApplyAsync(c.Old, c.New, CancellationToken.None)));
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _subscription?.Dispose();
        return Task.CompletedTask;
    }

    private async Task ApplyAsync(NotchSettings? old, NotchSettings now, CancellationToken ct)
    {
        await _serial.WaitAsync(ct);
        try
        {
            // Showing or hiding an agent restarts the agent provider. Connecting one doesn't, because AgentConnector
            // already told the provider, and a restart would drop every session and waiting card. The other toggles are
            // read on every hook.
            if (old is not null && Enum.GetValues<AgentVendor>().Any(v => old.Agents.For(v).Enabled != now.Agents.For(v).Enabled))
            {
                await supervisor.RestartAsync(ActivityKind.AgentSession, ct);
            }
        }
#pragma warning disable CA1031 // If this fails, log it. It should never crash the app.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            LogApplyFailed(logger, ex);
        }
        finally
        {
            _serial.Release();
        }
    }

    public void Dispose()
    {
        _subscription?.Dispose();
        _serial.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Applying settings to providers failed")]
    private static partial void LogApplyFailed(ILogger logger, Exception ex);
}
