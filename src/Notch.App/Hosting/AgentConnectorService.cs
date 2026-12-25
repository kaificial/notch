using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Notch.Agents;

namespace Notch.App.Hosting;

/// <summary>
/// Runs the <see cref="AgentConnector"/>'s launch check in the background, so the notch doesn't have to wait for it (it
/// reads the agents' configs and starts the hook shim once). Registered after <see cref="ProviderSupervisorService"/>.
/// </summary>
internal sealed partial class AgentConnectorService(AgentConnector connector, ILogger<AgentConnectorService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        try
        {
            await connector.StartAsync(stoppingToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // If the check fails, log it. It should never take the app down.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            LogFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Checking the agents' connections failed")]
    private static partial void LogFailed(ILogger logger, Exception ex);
}
