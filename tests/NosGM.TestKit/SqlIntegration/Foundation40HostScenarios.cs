#if NET11_0_OR_GREATER
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NosGm.Authentication.Client;
using NosGm.Cluster.Contracts.Authentication.Runtime;
using NosGm.Cluster.Contracts.V1;
using NosGm.Communication.Client;
using NosGm.Core.Networking.Modern;
using NosGm.DAL;
using NosGm.Master.Library.Client;
using NosGm.World.Runtime;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;
using static SyntheticWorldFrames;

internal static partial class TradeSqlIntegration
{
    // A private fixture credential binds each synthetic frame to one prearranged
    // session. Real World permits and SQL ownership remain independently required.
    private sealed class HostPolicy(string[] tickets) : MapTestPolicy
    {
        private int _session;
        protected override string SelectionFrame => "1 fixture-select";
        public override ValueTask<bool> AcceptParameterAsync(ModernTcpConnection connection,
            int sessionId, ushort initialPacketId, CancellationToken token)
        {
            _session = sessionId;
            return ValueTask.FromResult(connection.NegotiatedWorldSessionId == 0 &&
                sessionId is >= 2 and <= 4 && IPAddress.IsLoopback(connection.RemoteEndPoint.Address));
        }

        public override ValueTask<WorldEntryDecision> ReadEntryAsync(ModernTcpConnection connection,
            string frame, CancellationToken token)
        {
            if (connection.NegotiatedWorldSessionId == _session && _session is >= 2 and <= 4)
            {
                ref string slot = ref tickets[_session - 2];
                string expected = Volatile.Read(ref slot);
                if (expected != null && frame == "0 ticket " + expected &&
                    ReferenceEquals(Interlocked.CompareExchange(ref slot, null, expected), expected))
                {
                    Other = _session == 3;
                    return ValueTask.FromResult(new WorldEntryDecision(WorldEntryAction.Admit,
                        Other ? EntryOther : EntryOwner));
                }
            }
            return ValueTask.FromResult(new WorldEntryDecision(WorldEntryAction.Reject));
        }
    }

    private static async Task Host40Async()
    {
        Check(Console.IsInputRedirected && Console.IsOutputRedirected, "private host pipes required");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        string[] tickets = new string[3];
        for (int i = 0; i < tickets.Length; i++)
        {
            tickets[i] = await Console.In.ReadLineAsync(token);
            Check(Guid.TryParseExact(tickets[i], "N", out var value) && value != Guid.Empty, "private host configuration");
        }
        Equal(3, tickets.Distinct().Count(), "distinct test credentials");
        ReadIds();
        using var scope = new RuntimePersistenceScope(CreateSecondaryDefinitionContext);
        var options = Foundation25Client(ClusterNodeRole.World);
        using var world = new GrpcClusterCommunicationTransport(options);
        using var authority = new ModernWorldPermitAdmission(options);
        var id = Guid.NewGuid();
        var timing = new WorldAdmissionIngressOptions(2, TimeSpan.FromSeconds(30),
            TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(300));
        await using var server = new ModernTcpServer(new IPEndPoint(IPAddress.Loopback, 0), true,
            4, 16, 16384, TimeSpan.FromSeconds(30), connection =>
                ModernWorldAdmissionSessions.Create(connection, id, scope, authority, new HostPolicy(tickets), timing));
        try
        {
            Equal(Result.Success, (await world.RegisterWorldServerAsync(id, IPAddress.Loopback.ToString(),
                server.LocalEndPoint.Port, 2, "foundation40", token)).Result, "register isolated World");
            Console.WriteLine("F40-READY " + server.LocalEndPoint.Port);
            Check(await Console.In.ReadLineAsync(token) == "stop", "controlled shutdown");
        }
        finally
        {
            try
            {
                await server.StopAsync().WaitAsync(token);
                Equal(0, server.ActiveConnections, "host drained");
                Equal(0, WorldMapPresence.For(scope).Read(id, DefinitionKey).Occupants.Count, "empty map");
            }
            finally
            {
                Equal(Result.Success, await world.UnregisterWorldServerAsync(id, CancellationToken.None), "unregister host");
            }
        }
    }

    private static async Task CheckHost40Async(string run)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        using var scope = new RuntimePersistenceScope(CreateSecondaryDefinitionContext);
        var loginOptions = Foundation25Client(ClusterNodeRole.Login);
        using var login = new GrpcGameforgeAuthenticationTransport(loginOptions);
        using var registration = new GrpcClusterCommunicationTransport(loginOptions);
        using var world = new GrpcClusterCommunicationTransport(Foundation25Client(ClusterNodeRole.World));
        long a = scope.WorldEntryIdentity.ResolveAccountByName(EntryOwner).AccountId;
        long b = scope.WorldEntryIdentity.ResolveAccountByName(EntryOther).AccountId;
        long ca = scope.WorldEntryIdentity.ResolveCharacterBySlot(a, 0).CharacterId;
        long cb = scope.WorldEntryIdentity.ResolveCharacterBySlot(b, 1).CharacterId;
        Check(a > 0 && b > 0 && a != b && ca > 0 && cb > 0 && ca != cb, "distinct recovered owners");
        var initialA = (await scope.WorldCharacterBootstrap.ReadAsync(a, 0, ca, token)).Snapshot;
        var initialB = (await scope.WorldCharacterBootstrap.ReadAsync(b, 1, cb, token)).Snapshot;
        Check(initialA is { MapX: 0, MapY: 0 } && initialB is { MapX: 0, MapY: 0 }, "isolated origin");
        var tickets = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid().ToString("N")).ToArray();
        var start = new ProcessStartInfo(Environment.ProcessPath)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true
        };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(TradeSqlIntegration).Assembly.Location);
        start.ArgumentList.Add("host40");
        start.ArgumentList.Add(run);
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("NOSGM_AUTH_GRPC_LIVE_LOGIN_",
            StringComparison.OrdinalIgnoreCase)).ToArray()) start.Environment.Remove(key);
        using var child = Process.Start(start);
        int port = 0;
        long Account(int session) => session == 3 ? b : a;

        async Task Issue(int session)
        {
            string peer = IPAddress.Loopback.ToString();
            Equal(Result.Success, await registration.RegisterAccountLoginAsync(Account(session), session, peer, token),
                "register private session");
            Equal(AuthenticationTransportResultCode.Success,
                await login.IssueWorldPermitAsync(Account(session), session, peer, token), "issue real permit");
        }

        async Task Released(int session)
        {
            while (true)
            {
                var registered = await registration.IsAccountSessionRegisteredAsync(Account(session), session, token);
                var connected = await world.IsAccountConnectedAsync(Account(session), token);
                Equal(Result.Success, registered.Result, "registration query");
                Equal(Result.Success, connected.Result, "connection query");
                if (!registered.Value && !connected.Value) return;
                await Task.Delay(25, token);
            }
        }

        async Task Connect(TcpClient client, int session, string ticket)
        {
            await client.ConnectAsync(IPAddress.Loopback, port, token);
            await client.GetStream().WriteAsync(ParameterFrame($"65535 {session}")
                .Concat(PacketFrame("0 ticket " + ticket, session))
                .Concat(PacketFrame("1 fixture-select", session)).ToArray(), token);
        }

        async Task Denied(string ticket)
        {
            using var invalid = new TcpClient(AddressFamily.InterNetwork);
            await Connect(invalid, 2, ticket);
            try
            {
                Equal(0, await invalid.GetStream().ReadAsync(new byte[1], token), "rejected before map publication");
            }
            catch (IOException e) when (e.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset }) { }
            var connected = await world.IsAccountConnectedAsync(a, token);
            Check(connected.Result == Result.Success && !connected.Value, "denied ticket cannot bind");
        }

        try
        {
            foreach (string ticket in tickets) await child.StandardInput.WriteLineAsync(ticket);
            await child.StandardInput.FlushAsync(token);
            while (await child.StandardOutput.ReadLineAsync(token) is string line)
                if (line.StartsWith("F40-READY ", StringComparison.Ordinal))
                {
                    port = int.Parse(line.Substring(10));
                    break;
                }
            Check(port > 0, "child host ready");
            var drain = child.StandardOutput.BaseStream.CopyToAsync(Stream.Null, token);
            await Issue(2);
            await Denied(Guid.NewGuid().ToString("N"));
            using var first = new TcpClient(AddressFamily.InterNetwork);
            await Connect(first, 2, tickets[0]);
            using var one = new StreamReader(first.GetStream());
            Equal("Initial|", await one.ReadLineAsync(token), "single player admission");
            await Issue(3);
            using var second = new TcpClient(AddressFamily.InterNetwork);
            await Connect(second, 3, tickets[1]);
            using var two = new StreamReader(second.GetStream());
            Equal($"Initial|{ca}", await two.ReadLineAsync(token), "second sees first");
            Equal($"Enter|{cb}", await one.ReadLineAsync(token), "first sees second");
            async Task Move(TcpClient client, int session, long id, int x, int y)
            {
                await client.GetStream().WriteAsync(PacketFrame($"2 walk {x} {y} 0 10", session), token);
                string frame = $"Move|{id}|{x}|{y}";
                Equal(frame, await one.ReadLineAsync(token), "first ordered movement");
                Equal(frame, await two.ReadLineAsync(token), "second ordered movement");
            }
            await Move(first, 2, ca, 1, 1);
            await Move(second, 3, cb, 1, 0);
            first.Client.LingerState = new LingerOption(true, 0);
            first.Close();
            Equal($"Leave|{ca}", await two.ReadLineAsync(token), "reset departure");
            await Released(2);
            await Issue(2); // Replay must fail even with a fresh authority permit.
            await Denied(tickets[0]);
            await login.RevokeWorldPermitAsync(a, 2, token);
            await registration.DisconnectAccountAsync(a, 2, false, token);
            await Released(2);
            await Issue(4);
            using var again = new TcpClient(AddressFamily.InterNetwork);
            await Connect(again, 4, tickets[2]);
            using var three = new StreamReader(again.GetStream());
            Equal($"Initial|{cb}", await three.ReadLineAsync(token), "fresh reconnect");
            Equal($"Enter|{ca}", await two.ReadLineAsync(token), "reconnect visible");
            second.Close();
            Equal($"Leave|{cb}", await three.ReadLineAsync(token), "clean departure");
            await Released(3);
            await again.GetStream().WriteAsync(PacketFrame("2 walk 0 1 0 10", 4), token);
            Equal($"Move|{ca}|0|1", await three.ReadLineAsync(token), "last move before stop");
            await child.StandardInput.WriteLineAsync("stop");
            await child.StandardInput.FlushAsync(token);
            await child.WaitForExitAsync(token);
            await drain;
            Equal(0, child.ExitCode, "child stopped and drained");
            await Released(4);
            using var fresh = new RuntimePersistenceScope(CreateSecondaryDefinitionContext);
            Check((await fresh.WorldCharacterBootstrap.ReadAsync(a, 0, ca, token)).Snapshot is { MapX: 0, MapY: 1 } &&
                (await fresh.WorldCharacterBootstrap.ReadAsync(b, 1, cb, token)).Snapshot is { MapX: 1, MapY: 0 },
                "durable positions after process exit");
        }
        finally
        {
            if (!child.HasExited)
            {
                try { child.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (child.HasExited) { }
            }
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            foreach (int session in new[] { 2, 3, 4 })
            {
                await login.RevokeWorldPermitAsync(Account(session), session, CancellationToken.None);
                await registration.DisconnectAccountAsync(Account(session), session, false, CancellationToken.None);
            }
            using var db = CreateSecondaryDefinitionContext();
            foreach (var row in db.Character.Where(c => c.CharacterId == ca || c.CharacterId == cb))
            {
                row.MapX = 0;
                row.MapY = 0;
            }
            db.SaveChanges();
        }
        Pass("Foundation 40 isolated process TCP, invalid/replayed ticket, two peers, reset, reconnect, drain and SQL positions (" +
            Environment.GetEnvironmentVariable(AuthenticationGrpcClientOptions.WireModeVariable) + ")");
    }
}
#endif
