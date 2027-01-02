using System.Diagnostics;
using NosGm.Authentication.Client;
using NosGm.Cluster.Contracts.V1;
using NosGm.Communication.Client;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;

internal static class WorldRecovery
{
    private static void Check(bool valid, string stage)
    {
        if (valid) return;
        Console.Error.WriteLine("World recovery check failed at " + stage);
        throw new InvalidOperationException();
    }

    internal static async Task<(Guid Id, int Port)> ReadReadyAsync(Process host, CancellationToken ct)
    {
        Guid worldId = Guid.Empty;
        while (await host.StandardOutput.ReadLineAsync(ct) is string line)
        {
            var parts = line.Split(' ');
            if (parts is ["WORLD", var id]) worldId = Guid.ParseExact(id, "D");
            if (parts is ["READY", var port] && worldId != Guid.Empty) return (worldId, int.Parse(port));
        }
        throw new InvalidOperationException("World unavailable");
    }

    private static async Task<int> ChannelAsync(GrpcClusterCommunicationTransport registry,
        Guid source, Guid target, CancellationToken ct)
    {
        var list = await registry.ListWorldServersAsync(ct);
        Check(list.Result == Result.Success && list.Worlds.Count(w => w.WorldId == source) == 1,
            "healthy source remains visible");
        return list.Worlds.Where(w => w.WorldId == target).Select(w => w.ChannelId).SingleOrDefault();
    }

    internal static async Task<int> VisibleChannelAsync(GrpcClusterCommunicationTransport registry,
        Guid source, Guid target, CancellationToken ct)
    {
        int channel = await ChannelAsync(registry, source, target, ct);
        Check(channel > 0, "target visible");
        return channel;
    }

    internal static async Task<long> WaitForRemovalAsync(GrpcClusterCommunicationTransport registry,
        Guid source, Guid target, Stopwatch elapsed, CancellationToken ct)
    {
        while (await ChannelAsync(registry, source, target, ct) != 0)
        {
            Check(elapsed.Elapsed < TimeSpan.FromSeconds(14), "automatic removal deadline");
            await Task.Delay(200, ct);
        }
        return elapsed.ElapsedMilliseconds;
    }

    internal static async Task RestartAsync(ProcessStartInfo start, GrpcClusterCommunicationTransport registry,
        Guid source, Guid retired, int channel, CancellationToken ct)
    {
        string key = AuthenticationGrpcClientOptions.AddressVariable;
        var address = new Uri(start.Environment[key]);
        Check(address.Scheme == "https" && address.Host == "127.0.0.1", "private authority");
        await using var link = new LoopbackLink(address.Port);
        start.Environment[key] = $"https://127.0.0.1:{link.Port}";
        using var next = Process.Start(start);
        try
        {
            var (current, port) = await ReadReadyAsync(next, ct);
            Check(current != retired && current != source && port > 0 &&
                await VisibleChannelAsync(registry, source, current, ct) == channel, "channel reuse, fresh identity");
            // Use the original instance identity, not a different role rejected before the generation check.
            using var old = new GrpcClusterCommunicationTransport(LocalIdentity.For(ClusterNodeRole.World, "local403-target"));
            Check(await old.PulseWorldServerAsync(retired, ct) == Result.NotFound &&
                await old.UnregisterWorldServerAsync(retired, ct) == Result.NotFound &&
                (await old.RegisterLeasedWorldAsync(retired, "127.0.0.1", port, 6, "local401", ct)).Result == Result.Conflict,
                "old generation refused");
            int before = link.Connections;
            link.Interrupt();
            // No players are connected to this World. It must outlive a full lease
            // using only the independent server pulse on a new TCP connection.
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            Check(before > 0 && link.Connections > before && !next.HasExited &&
                await VisibleChannelAsync(registry, source, current, ct) == channel, "short link interruption");
            Console.WriteLine("[PASS] Foundation 40.3-C restart, stale generation denied and idle heartbeat after TCP break");

            var outage = Stopwatch.StartNew();
            await link.DisconnectAsync();
            await next.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(12), ct);
            long stopped = outage.ElapsedMilliseconds;
            Check(next.ExitCode == 3, "host self-stop on sustained outage");
            long removed = await WaitForRemovalAsync(registry, source, current, outage, ct);
            Console.WriteLine($"[METRIC] 40.3-C disconnected World exit={stopped}ms hidden={removed}ms");
            Console.WriteLine("[PASS] Foundation 40.3-C sustained interruption, local drain and automatic channel retirement");
        }
        finally
        {
            if (!next.HasExited) { next.Kill(true); await next.WaitForExitAsync(); }
        }
    }
}
