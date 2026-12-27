using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using NosGm.Authentication.Client;
using NosGm.Cluster.Contracts.V1;
using NosGm.Communication.Client;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;
using Auth = NosGm.Cluster.Contracts.Authentication.Runtime.AuthenticationTransportResultCode;
using static SyntheticWorldFrames;

internal static partial class AuthorityRecovery
{
    private static async Task ExecuteWave(ProcessStartInfo start, Process catalog, int sqlPid,
        List<(string Name, long Id)> rows, GrpcGameforgeAuthenticationTransport issuer,
        GrpcGameforgeAuthenticationTransport login, GrpcClusterCommunicationTransport registry,
        Func<int, GrpcGameforgeAuthenticationTransport, GrpcGameforgeAuthenticationTransport,
            GrpcClusterCommunicationTransport, Task<int>> authenticate,
        Func<TcpClient, int, int, int, Task> connect,
        Func<string, Task<(Process Host, Guid Id, int Port)>> launch, Func<Task<HashSet<string>>> positions,
        Func<Process, Task> stop, List<TcpClient> sockets, CancellationToken ct)
    {
        const int channels = 3, parallelism = 12;
        int count = rows.Count;
        int[] all = Enumerable.Range(0, count).ToArray();
        int[][] members = Enumerable.Range(0, channels).Select(c => all.Where(i => i % channels == c).ToArray()).ToArray();
        var initialRows = (await positions()).Select(s => s.Split(',')).ToDictionary(p => long.Parse(p[0]));
        var heroes = rows.Select(r => long.Parse(initialRows[r.Id][1])).ToArray();
        Check(heroes.Distinct().Count() == count && initialRows.Values.All(p => p is [_, _, "0", "0"]), "fresh heroes");
        var hosts = new (Process Host, Guid Id, int Port)[channels];
        var peers = new LoadRun.Peer[count];
        var sessions = new int[count];
        var latency = new double[count];
        var queue = new double[count];
        var service = new double[count];
        var restart = new Stopwatch();
        int peak = 0, running = 0;
        string Position(int i, int x) => $"{heroes[i]},{x},0";
        bool Saved(HashSet<string> snapshot, int x) => all.All(i => snapshot.Contains($"{rows[i].Id},{Position(i, x)}"));

        async Task StartWorlds()
        {
            hosts[0] = await launch("east");
            hosts[1] = await launch("west");
            hosts[2] = await launch("central");
        }

        async Task ReadPopulation(GrpcClusterCommunicationTransport accounts, bool active)
        {
            var list = await accounts.ListWorldServersAsync(ct);
            Check(list.Result == Result.Success && list.Worlds.Count() == (active ? channels : 0), "channel count");
            if (active)
                for (int c = 0; c < channels; c++)
                    Check(list.Worlds.Count(w => w.WorldId == hosts[c].Id &&
                        w.ConnectedAccounts == members[c].Length) == 1, "per-channel account count");
            await Parallel.ForEachAsync(all, new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = ct },
                async (i, token) =>
                {
                    var state = await accounts.IsAccountSessionRegisteredAsync(rows[i].Id, sessions[i], token);
                    Check(state.Result == Result.Success && state.Value == active, "exact session registration");
                });
        }

        async Task<string> Read(int i)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            var line = await peers[i].Reader.ReadLineAsync(deadline.Token);
            Check(line != null, "unexpected socket close");
            return line;
        }

        async Task JoinAll(int x, GrpcGameforgeAuthenticationTransport bridge,
            GrpcGameforgeAuthenticationTransport signIn, GrpcClusterCommunicationTransport accounts)
        {
            var initial = new string[count];
            foreach (int i in all)
            {
                peers[i] = new LoadRun.Peer();
                sockets.Add(peers[i].Socket);
            }
            var wave = Stopwatch.StartNew();
            // Enqueue the entire population together, but never issue an unbounded
            // number of concurrent ticket, permit or SQL bootstrap requests.
            await Parallel.ForEachAsync(all, new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = ct },
                async (i, token) =>
                {
                    queue[i] = wave.Elapsed.TotalMilliseconds;
                    lock (sessions) peak = Math.Max(peak, ++running);
                    try
                    {
                        var peer = peers[i];
                        int session = await authenticate(i, bridge, signIn, accounts);
                        Check(session != sessions[i], "new distinct session");
                        sessions[i] = peer.Session = session;
                        Check(await signIn.IssueWorldPermitAsync(rows[i].Id, session, Loopback, token) == Auth.Success,
                            "wave permit");
                        await connect(peer.Socket, i, session, hosts[i % channels].Port);
                        peer.Reader = new StreamReader(peer.Socket.GetStream());
                        string frame = await Read(i);
                        Check(frame.StartsWith("Initial|", StringComparison.Ordinal), "initial map");
                        initial[i] = frame[8..];
                        service[i] = wave.Elapsed.TotalMilliseconds - queue[i];
                        latency[i] = restart.Elapsed.TotalMilliseconds;
                    }
                    finally { lock (sessions) running--; }
                });
            Check(running == 0 && peak > 1 && peak <= parallelism && sessions.Distinct().Count() == count,
                "bounded concurrent logins");
            // Concurrent selection may complete in any order. Every peer must see
            // each other character exactly once across its snapshot and subsequent joins.
            await Task.WhenAll(all.Select(async i =>
            {
                var others = members[i % channels].Where(j => j != i).Select(j => Position(j, x)).ToHashSet();
                foreach (var item in initial[i].Split(';', StringSplitOptions.RemoveEmptyEntries))
                    Check(others.Remove(item), "unexpected or duplicate bootstrap position");
                while (others.Count != 0)
                {
                    var enter = await Read(i);
                    Check(enter.StartsWith("Enter|", StringComparison.Ordinal) && others.Remove(enter[6..]),
                        "unexpected or duplicate arrival");
                }
            }));
            await ReadPopulation(accounts, true);
        }

        async Task Move(int x, bool onlyFirst = false)
        {
            await Task.WhenAll((onlyFirst ? new[] { 0 } : all).Select(async i =>
            {
                var peer = peers[i];
                await peer.Socket.GetStream().WriteAsync(PacketFrame($"{peer.Sequence++} walk {x} 0 0 10", peer.Session), ct);
            }));
            foreach (var group in members)
            {
                if (onlyFirst && group[0] != 0) continue;
                var expected = (onlyFirst ? new[] { 0 } : group).Select(i => "Move|" + Position(i, x)).ToHashSet();
                var deliveries = await Task.WhenAll(group.Select(async i =>
                {
                    var frames = new string[expected.Count];
                    for (int j = 0; j < frames.Length; j++) frames[j] = await Read(i);
                    return frames;
                }));
                Check(expected.SetEquals(deliveries[0]) && deliveries.All(d => d.SequenceEqual(deliveries[0])),
                    "ordered movement and unique characters");
            }
        }

        async Task WaitForSaves(int x)
        {
            var watch = Stopwatch.StartNew();
            while (!Saved(await positions(), x))
            {
                Check(watch.Elapsed < TimeSpan.FromSeconds(35), "periodic SQL checkpoints");
                await Task.Delay(250, ct);
            }
        }

        async Task Catalog(string command, string marker)
        {
            await catalog.StandardInput.WriteLineAsync(command);
            await catalog.StandardInput.FlushAsync(ct);
            Check(await catalog.StandardOutput.ReadLineAsync(ct) == marker, "SQL barrier " + marker);
        }

        using var sql = Process.GetProcessById(sqlPid);
        Check(sql.ProcessName.Equals("sqlservr", StringComparison.OrdinalIgnoreCase), "private SQL process");
        await StartWorlds();
        await JoinAll(0, issuer, login, registry);
        await Move(1);
        await WaitForSaves(1);
        await Catalog($"block {rows[0].Id}", "LOCKED");
        await Move(2, true);
        Check(await catalog.StandardOutput.ReadLineAsync(ct) == "PENDING", "live SQL checkpoint blocked");
        restart.Start();
        Console.WriteLine("RESTART_AUTHORITY");
        Console.Out.Flush();
        Guid generation = Guid.ParseExact(await Console.In.ReadLineAsync(ct), "D");
        int pid = int.Parse(await Console.In.ReadLineAsync(ct));
        long readyMs = restart.ElapsedMilliseconds;
        var oldLogin = LocalIdentity.For(ClusterNodeRole.Login);
        Check(generation != Guid.Empty && generation != oldLogin.AuthorityGeneration, "authority replaced");
        await Catalog("release", "RELEASED");
        using var authority = Process.GetProcessById(pid);
        Check(authority.ProcessName.Equals("NosGm.Authentication.Server", StringComparison.OrdinalIgnoreCase),
            "private replacement authority");
        await Task.WhenAll(hosts.Select(h => h.Host.WaitForExitAsync(ct))).WaitAsync(TimeSpan.FromSeconds(45), ct);
        Check(hosts.All(h => h.Host.ExitCode == 3), "all former channels self-drained");
        long drainedMs = restart.ElapsedMilliseconds;
        foreach (var peer in peers) peer.Dispose();
        Check(Saved(await positions(), 1), "blocked stale checkpoint did not overwrite committed SQL");
        var options = oldLogin.WithAuthorityGeneration(generation);
        using var accounts = new GrpcClusterCommunicationTransport(options);
        using var signIn = new GrpcGameforgeAuthenticationTransport(options);
        using var bridge = new GrpcGameforgeAuthenticationTransport(
            LocalIdentity.For(ClusterNodeRole.AuthBridge).WithAuthorityGeneration(generation));
        await ReadPopulation(accounts, false);
        Console.WriteLine($"[PASS] 40.3-E clients={count} blocked checkpoint, old sessions absent, confirmed SQL intact");
        start.Environment[LocalIdentity.GenerationVariable] = generation.ToString("D");
        await StartWorlds();
        // Hit the early-close path before reusing the same admission slots.
        await Task.WhenAll(Enumerable.Range(0, channels).Select(async i =>
        {
            using var stale = new TcpClient(AddressFamily.InterNetwork);
            await connect(stale, i, sessions[i], hosts[i].Port);
            try { Check(await stale.GetStream().ReadAsync(new byte[1], ct) == 0, "stale TCP login"); }
            catch (IOException e) when (e.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset }) { }
        }));
        using var probe = Process.GetCurrentProcess();
        var sampler = new RecoverySamples(hosts.Select(h => h.Host).ToArray(), authority, sql, probe);
        peak = 0;
        var resources = await sampler.MeasureAsync(() => JoinAll(1, bridge, signIn, accounts));
        using var duplicate = new WorldPermitAdmissionClient(
            LocalIdentity.For(ClusterNodeRole.World, "local403-west").WithAuthorityGeneration(generation));
        Check(await duplicate.AdmitAsync(hosts[1].Id, rows[0].Id, sessions[0], IPAddress.Loopback, Guid.NewGuid(), ct)
            == Result.Conflict, "cross-channel duplicate denied");
        await Move(0);
        await WaitForSaves(0);
        await Task.WhenAll(hosts.Select(h => stop(h.Host)));
        foreach (var peer in peers) peer.Dispose();
        await ReadPopulation(accounts, false);
        Check(Saved(await positions(), 0), "all final SQL positions");
        await stop(catalog);
        var report = new
        {
            passed = true, clients = count, channels, readyMs, drainedMs, peakInFlight = peak,
            reentryMs = LoadRun.Stats(latency.ToList()), queueMs = LoadRun.Stats(queue.ToList()),
            serviceMs = LoadRun.Stats(service.ToList()), restored = count, saved = count, released = count, resources
        };
        var json = JsonSerializer.Serialize(report);
        await File.WriteAllTextAsync(Path.Combine(Environment.GetEnvironmentVariable("NOSGM_REPORT_DIR"), "recovery.json"), json, ct);
        Console.WriteLine("[METRIC] 40.3-E " + json);
        Console.WriteLine($"[PASS] 40.3-E clients={count} restored, duplicate rejected, ordered moves, SQL and drain");
    }
}
