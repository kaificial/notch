using Notch.Core.Manager;
using Notch.Core.Providers;
using Microsoft.Extensions.Hosting;

namespace Notch.App.Hosting;

/// <summary>
/// Runs the <see cref="ProviderSupervisor"/> along with the host: starts providers at launch, stops them at exit.
/// </summary>
/// <param name="manager">
/// We only ask for this so it exists, and is listening, before the first provider says anything.
/// </param>
internal sealed class ProviderSupervisorService(ProviderSupervisor supervisor, IActivityManager manager) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(manager);
        supervisor.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => supervisor.StopAsync(cancellationToken);
}
