using System.Diagnostics;
using System.Net.Sockets;
using NosGm.Cluster.Contracts.V1;
using NosGm.Communication.Client;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;
using static SyntheticWorldFrames;

internal static class ProcessHandoff
{
    internal static async Task Execute(ProcessStartInfo start, Process source, Guid sourceId, int sourcePort,
        long[] accounts, Func<int, Task<int>> authenticate, Func<int, int, Task> permit,
        Func<TcpClient, int, int, int, Task> connect, Func<int, int, Task> released,
        GrpcClusterCommunicationTransport registry, CancellationToken ct)
    {
        var sockets = new List<TcpClient>();
        TcpClient NewSocket()
        {
            var socket = new TcpClient(AddressFamily.InterNetwork);
            sockets.Add(socket);
            return socket;
        }
        static void Check(bool valid, string phase)
        {
            if (valid) return;
            Console.Error.WriteLine("Handoff check failed at " + phase);
            throw new InvalidOperationException();
        }
        async Task<string> Command(string command)
        {
            await source.StandardInput.WriteLineAsync(command);
            await source.StandardInput.FlushAsync(ct);
            return await source.StandardOutput.ReadLineAsync(ct);
        }
        async Task Deny(int port, int session, string phase)
        {
            using var attempt = NewSocket();
            await connect(attempt, 0, session, port);
            try { Check(await attempt.GetStream().ReadAsync(new byte[1], ct) == 0, phase); }
            catch (IOException e) when (e.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset }) { }
        }
        async Task<bool> Registered(int index, int session)
        {
            var check = await registry.IsAccountSessionRegisteredAsync(accounts[index], session, ct);
            Check(check.Result == Result.Success, "authority query");
            return check.Value;
        }
        start.Environment["NOSGM_LAB_HANDOFF"] = "target";
        using var target = Process.Start(start);
        try
        {
            var (destination, port) = await WorldRecovery.ReadReadyAsync(target, ct);
            Check(source.Id != target.Id && port > 0 && port != sourcePort && sourceId != Guid.Empty &&
                destination != Guid.Empty && destination != sourceId, "distinct Worlds");

            int[] sessions = new int[3];
            string[] moves = new string[2];
            for (int i = 0; i < 3; i++)
            {
                sessions[i] = await authenticate(i);
                await permit(i, sessions[i]);
                var socket = NewSocket();
                await connect(socket, i, sessions[i], sourcePort);
                using var reader = new StreamReader(socket.GetStream(), leaveOpen: true);
                Check((await reader.ReadLineAsync(ct))?.StartsWith("Initial|", StringComparison.Ordinal) == true, "source entry");
                if (i == 2) break;
                await socket.GetStream().WriteAsync(PacketFrame(i == 0 ? "2 walk 1 0 0 10" : "2 walk 0 1 0 10", sessions[i]), ct);
                moves[i] = await reader.ReadLineAsync(ct);
            }
            string sent = await Command($"send {destination:D} {accounts[0]} {accounts[1]} {accounts[2]}");
            if (sent?.Split(' ') is not ["SENT", var first, var second, var third]) throw new InvalidOperationException("Source release");
            Check(moves[0] == $"Move|{first},1,0" && moves[1] == $"Move|{second},0,1" &&
                first != second && first != third && second != third, "concurrent SQL releases");
            for (int i = 0; i < 3; i++) await permit(i, sessions[i]);
            // Both endpoints have the same fixtures. Only the authority can reject the wrong one.
            await Deny(sourcePort, sessions[0], "wrong World");
            var a = NewSocket();
            await connect(a, 0, sessions[0], port);
            using var one = new StreamReader(a.GetStream());
            Check(await one.ReadLineAsync(ct) == "Initial|", "target entry after wrong World");
            var b = NewSocket();
            await connect(b, 1, sessions[1], port);
            using var two = new StreamReader(b.GetStream());
            Check(await two.ReadLineAsync(ct) == $"Initial|{first},1,0" &&
                await one.ReadLineAsync(ct) == $"Enter|{second},0,1", "target positions");
            await Deny(port, sessions[0], "replay");
            await a.GetStream().WriteAsync(PacketFrame("2 walk 2 0 0 10", sessions[0]), ct);
            Check(await one.ReadLineAsync(ct) == $"Move|{first},2,0" &&
                await two.ReadLineAsync(ct) == $"Move|{first},2,0", "movement after replay");
            Check(await Command("checkpoint") == "COMMITTED", "independent target checkpoint");
            Check(await Registered(2, sessions[2]), "third transfer still pending");
            Console.WriteLine("[PASS] Foundation 40.3-B parallel releases, distinct World processes, scoped permits and SQL checkpoint");

            // Interrupt only the child we created. Two leases are active and the third is pending.
            int oldChannel = await WorldRecovery.VisibleChannelAsync(registry, sourceId, destination, ct);
            var elapsed = Stopwatch.StartNew();
            target.Kill(true);
            await target.WaitForExitAsync(ct);
            Check(target.ExitCode != 0 && await Registered(0, sessions[0]) && await Registered(2, sessions[2]),
                "abrupt target exit");
            for (int i = 0; i < 3; i++)
                Check(await registry.RegisterAccountLoginAsync(accounts[i], sessions[i] + 1, "127.0.0.1", ct)
                    == Result.Conflict, "no early takeover");
            long hiddenMs = await WorldRecovery.WaitForRemovalAsync(registry, sourceId, destination, elapsed, ct);
            Check(await Registered(0, sessions[0]), "dead channel still fenced");
            await released(2, sessions[2]);
            long pendingMs = elapsed.ElapsedMilliseconds;
            Check(await Registered(0, sessions[0]), "pending expires before live lease");
            await Task.WhenAll(released(0, sessions[0]), released(1, sessions[1]));
            long liveMs = elapsed.ElapsedMilliseconds;
            Console.WriteLine($"[METRIC] 40.3-C crash to hidden={hiddenMs}ms pendingReleased={pendingMs}ms liveReleased={liveMs}ms");
            await Deny(sourcePort, sessions[0], "stale session");

            for (int i = 0; i < 3; i++)
            {
                sessions[i] = await authenticate(i);
                await permit(i, sessions[i]);
                var socket = NewSocket();
                await connect(socket, i, sessions[i], sourcePort);
                using var reader = new StreamReader(socket.GetStream(), leaveOpen: true);
                string initial = await reader.ReadLineAsync(ct);
                Check(initial != null && initial.StartsWith("Initial|", StringComparison.Ordinal), "fresh login");
                var peers = initial[8..].Split(';', StringSplitOptions.RemoveEmptyEntries);
                Check(peers.Length == i && (i == 0 || peers.Contains($"{first},2,0")) &&
                    (i < 2 || peers.Contains($"{second},0,1")), "exact recovered presence");
                if (i == 2)
                {
                    await socket.GetStream().WriteAsync(PacketFrame("2 walk 1 0 0 10", sessions[i]), ct);
                    Check(await reader.ReadLineAsync(ct) == $"Move|{third},1,0", "pending character recovered");
                }
            }
            Console.WriteLine($"[METRIC] 40.3-C crash to three fresh logins and confirmed movement={elapsed.ElapsedMilliseconds}ms");
            await WorldRecovery.RestartAsync(start, registry, sourceId, destination, oldChannel, ct);
            await source.StandardInput.WriteLineAsync("stop");
            await source.StandardInput.FlushAsync(ct);
            string output = await source.StandardOutput.ReadToEndAsync(ct);
            await source.WaitForExitAsync(ct);
            var saved = output.Split('\n').Select(x => x.Trim()).ToHashSet();
            Check(source.ExitCode == 0 && saved.Contains($"SAVED {accounts[0]} 2 0") &&
                saved.Contains($"SAVED {accounts[1]} 0 1") && saved.Contains($"SAVED {accounts[2]} 1 0"), "final SQL");
            for (int i = 0; i < 3; i++) Check(!await Registered(i, sessions[i]), "exact final drain");
            Console.WriteLine("[PASS] Foundation 40.3-B target crash, pending and live expiry, fresh logins, positions and drain");
        }
        finally
        {
            foreach (var socket in sockets) socket.Dispose();
            if (!target.HasExited) { target.Kill(true); await target.WaitForExitAsync(); }
        }
    }
}
