namespace NosGm.Authentication.Server.State;

// One authority timer, including when all callers are offline.
internal sealed class WorldLeaseMonitor(ClusterCommunicationState state, TimeProvider clock) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
            state.SweepWorlds();
    }
}
