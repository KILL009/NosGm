using System.Diagnostics;
using System.Net.Sockets;
using NosGm.Authentication.Client;
using NosGm.Cluster.Contracts.V1;
using NosGm.Communication.Client;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;
using Auth = NosGm.Cluster.Contracts.Authentication.Runtime.AuthenticationTransportResultCode;
using static SyntheticWorldFrames;

internal static partial class AuthorityRecovery
{
    private const string Loopback = "127.0.0.1";

    private static void Check(bool condition, string stage)
    {
        if (condition) return;
        Console.Error.WriteLine("Authority recovery check failed at " + stage);
        throw new InvalidOperationException();
    }

    internal static async Task Execute(ProcessStartInfo start, Process catalog, int sqlPid, List<(string Name, long Id)> rows,
        GrpcGameforgeAuthenticationTransport issuer, GrpcGameforgeAuthenticationTransport login,
        GrpcClusterCommunicationTransport registry,
        Func<int, GrpcGameforgeAuthenticationTransport, GrpcGameforgeAuthenticationTransport,
            GrpcClusterCommunicationTransport, Task<int>> authenticate,
        Func<TcpClient, int, int, int, Task> connect, Func<int> nextSession, CancellationToken ct)
    {
        var hosts = new List<Process>();
        var sockets = new List<TcpClient>();
        var identities = new HashSet<Guid>();
        var sessions = new int[5];
        var heroes = new long[2];
        var oldWorld = LocalIdentity.For(ClusterNodeRole.World, "local403-east");
        var oldLogin = LocalIdentity.For(ClusterNodeRole.Login);

        async Task<(Process Host, Guid Id, int Port)> Launch(string side)
        {
            start.Environment["NOSGM_LAB_HANDOFF"] = side;
            var child = Process.Start(start);
            hosts.Add(child);
            var (id, port) = await WorldRecovery.ReadReadyAsync(child, ct);
            Check(port > 0 && identities.Add(id), "distinct World generation");
            return (child, id, port);
        }

        async Task<HashSet<string>> Positions()
        {
            await catalog.StandardInput.WriteLineAsync("positions");
            await catalog.StandardInput.FlushAsync(ct);
            var snapshot = (await catalog.StandardOutput.ReadLineAsync(ct)).Split(' ').ToHashSet();
            Check(snapshot.Count == rows.Count, "complete SQL snapshot");
            return snapshot;
        }

        bool Saved(HashSet<string> snapshot, int x) => Enumerable.Range(0, 2)
            .All(i => snapshot.Contains($"{rows[2*i].Id},{heroes[i]},{x},0"));

        async Task VerifySessions(GrpcClusterCommunicationTransport accounts, bool active)
        {
            var list = await accounts.ListWorldServersAsync(ct);
            Check(list.Result == Result.Success && list.Worlds.Count() == (active ? 2 : 0) &&
                list.Worlds.All(w => w.ConnectedAccounts == 2), "Login channel population");
            for (int i = 0; i < sessions.Length; i++)
            {
                if (sessions[i] == 0) continue;
                var state = await accounts.IsAccountSessionRegisteredAsync(rows[i].Id, sessions[i], ct);
                Check(state.Result == Result.Success && state.Value == (active && i < 4), "exact session ownership");
            }
        }

        async Task JoinPair(int channel, int port, bool reentry, GrpcGameforgeAuthenticationTransport bridge,
            GrpcGameforgeAuthenticationTransport signIn, GrpcClusterCommunicationTransport accounts)
        {
            int index = channel * 2;
            // At most one new sign-in in flight, also when both channels recover together.
            async Task<TcpClient> Join(int i)
            {
                if (reentry) await Task.Delay(150, ct);
                int session = await authenticate(i, bridge, signIn, accounts);
                Check(session != sessions[i], "fresh Login");
                sessions[i] = session;
                Check(await signIn.IssueWorldPermitAsync(rows[i].Id, session, Loopback, ct) == Auth.Success, "fresh permit");
                var client = new TcpClient(AddressFamily.InterNetwork);
                sockets.Add(client);
                await connect(client, i, session, port);
                return client;
            }

            var first = await Join(index);
            using var one = new StreamReader(first.GetStream(), leaveOpen: true);
            Check(await one.ReadLineAsync(ct) == "Initial|", "first player");
            var second = await Join(index + 1);
            using var two = new StreamReader(second.GetStream(), leaveOpen: true);
            string initial = await two.ReadLineAsync(ct);
            Check(initial != null && initial.StartsWith("Initial|", StringComparison.Ordinal) &&
                (await one.ReadLineAsync(ct))?.StartsWith("Enter|", StringComparison.Ordinal) == true, "second player");
            if (!reentry) heroes[channel] = long.Parse(initial[8..].Split(',')[0]);
            int x = reentry ? 1 : 0;
            Check(initial == $"Initial|{heroes[channel]},{x},0", "same character and SQL position at admission");
            await first.GetStream().WriteAsync(PacketFrame($"2 walk {x+1} 0 0 10", sessions[index]), ct);
            string move = $"Move|{heroes[channel]},{x+1},0";
            Check(await one.ReadLineAsync(ct) == move && await two.ReadLineAsync(ct) == move, "ordered movement");
        }

        async Task Stop(Process child)
        {
            await child.StandardInput.WriteLineAsync("stop");
            await child.StandardInput.FlushAsync(ct);
            await child.StandardOutput.ReadToEndAsync(ct);
            await child.WaitForExitAsync(ct);
            Check(child.ExitCode == 0, "orderly shutdown");
        }

        try
        {
            if (rows.Count != 6)
            {
                await ExecuteWave(start, catalog, sqlPid, rows, issuer, login, registry, authenticate, connect,
                    Launch, Positions, Stop, sockets, ct);
                return;
            }
            var east = await Launch("east");
            var west = await Launch("west");
            await JoinPair(0, east.Port, false, issuer, login, registry);
            await JoinPair(1, west.Port, false, issuer, login, registry);
            var wait = Stopwatch.StartNew();
            HashSet<string> before;
            while (!Saved(before = await Positions(), 1))
            {
                Check(wait.Elapsed < TimeSpan.FromSeconds(20), "two confirmed checkpoints before crash");
                await Task.Delay(200, ct);
            }
            await VerifySessions(registry, true);

            // Leave a registered Login with an unused permit and a separate unconsumed ticket.
            sessions[4] = await authenticate(4, issuer, login, registry);
            var pending = Stopwatch.StartNew();
            Check(await login.IssueWorldPermitAsync(rows[4].Id, sessions[4], Loopback, ct) == Auth.Success, "pending permit");
            string code = Guid.NewGuid().ToString("D"), installation = Guid.NewGuid().ToString("D");
            Check(await issuer.IssueAuthTicketAsync(rows[5].Name, code, installation, 5, ct) == Auth.Success, "pending ticket");
            var elapsed = Stopwatch.StartNew();
            Console.WriteLine("RESTART_AUTHORITY");
            Console.Out.Flush();
            var next = Guid.ParseExact(await Console.In.ReadLineAsync(ct), "D");
            Check(next != Guid.Empty && next != oldWorld.AuthorityGeneration, "new authority generation");
            long readyMs = elapsed.ElapsedMilliseconds;

            // New connections with the old immutable options distinguish a server rejection
            // from a dead HTTP/2 socket. The certificates and endpoint have not changed.
            using var stale = new GrpcClusterCommunicationTransport(oldWorld);
            using var staleLogin = new GrpcGameforgeAuthenticationTransport(oldLogin);
            Check((await stale.RegisterLeasedWorldAsync(east.Id, Loopback, east.Port, 6, "local401", ct)).Result == Result.Conflict &&
                await stale.PulseWorldServerAsync(east.Id, ct) == Result.Conflict, "stale World registration and renewal");
            Check(await staleLogin.IssueWorldPermitAsync(rows[4].Id, sessions[4], Loopback, ct) == Auth.Conflict,
                "stale Login mutation");

            var current = oldLogin.WithAuthorityGeneration(next);
            using var accounts = new GrpcClusterCommunicationTransport(current);
            using var signIn = new GrpcGameforgeAuthenticationTransport(current);
            using var bridge = new GrpcGameforgeAuthenticationTransport(
                LocalIdentity.For(ClusterNodeRole.AuthBridge).WithAuthorityGeneration(next));
            using var world = new GrpcGameforgeAuthenticationTransport(oldWorld.WithAuthorityGeneration(next));
            await VerifySessions(accounts, false);
            Check((await signIn.ConsumeAuthTicketAsync(code, installation, 5, nextSession(), ct)).Result == Auth.NotFoundOrExpired &&
                await world.ConsumeWorldPermitAsync(rows[4].Id, sessions[4], Loopback, ct) == Auth.NotFoundOrExpired,
                "pre-crash credentials invalid");
            Check(pending.Elapsed < TimeSpan.FromSeconds(15), "before the pending permit TTL");

            // No new registration until both previous owners have actually exited.
            await Task.WhenAll(east.Host.WaitForExitAsync(ct), west.Host.WaitForExitAsync(ct))
                .WaitAsync(TimeSpan.FromSeconds(20), ct);
            Check(east.Host.ExitCode == 3 && west.Host.ExitCode == 3, "both Worlds self-drained");
            long drainedMs = elapsed.ElapsedMilliseconds;
            Check(before.SetEquals(await Positions()), "confirmed SQL unchanged across loss");
            await VerifySessions(accounts, false);
            Console.WriteLine("[PASS] Foundation 40.3-D old generation denied, both Worlds drained, SQL preserved");

            start.Environment[LocalIdentity.GenerationVariable] = next.ToString("D");
            var replacement = await Launch("east");
            var peer = await Launch("west");
            using (var replay = new TcpClient(AddressFamily.InterNetwork))
            {
                await connect(replay, 0, sessions[0], replacement.Port);
                try { Check(await replay.GetStream().ReadAsync(new byte[1], ct) == 0, "old TCP session refused"); }
                catch (IOException e) when (e.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset }) { }
            }
            await JoinPair(0, replacement.Port, true, bridge, signIn, accounts);
            await JoinPair(1, peer.Port, true, bridge, signIn, accounts);
            await VerifySessions(accounts, true);
            long reentryMs = elapsed.ElapsedMilliseconds;
            await Task.WhenAll(Stop(replacement.Host), Stop(peer.Host));
            await VerifySessions(accounts, false);
            Check(Saved(await Positions(), 2), "post-restart SQL");
            await Stop(catalog);
            Console.WriteLine($"[METRIC] 40.3-D readyMs={readyMs} drainedMs={drainedMs} reentryMs={reentryMs}");
            Console.WriteLine("[PASS] Foundation 40.3-D four fresh sessions, restored positions, movement and cleanup");
        }
        finally
        {
            foreach (var socket in sockets) socket.Dispose();
            foreach (var host in hosts)
            {
                using (host)
                {
                    if (host.HasExited) continue;
                    host.StandardInput.Close();
                    if (!host.WaitForExit(15000)) { host.Kill(true); await host.WaitForExitAsync(); }
                }
            }
        }
    }
}
