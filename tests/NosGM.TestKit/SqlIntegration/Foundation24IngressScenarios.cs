#if NET11_0_OR_GREATER
using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NosGm.Core.Networking.Modern;
using NosGm.DAL;
using NosGm.World.Runtime;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;
using static SyntheticWorldFrames;

internal static partial class TradeSqlIntegration
{
    private static void RunFoundation24IngressScenarios() =>
        RunFoundation24IngressScenariosAsync().GetAwaiter().GetResult();

    private static async Task RunFoundation24IngressScenariosAsync()
    {
        using var scope = new RuntimePersistenceScope(CreateSecondaryDefinitionContext);
        var owner = scope.WorldEntryIdentity.ResolveAccountByName(EntryOwner);
        var character = scope.WorldEntryIdentity.ResolveCharacterBySlot(owner.AccountId, 0);
        Check(owner.Status == WorldEntryIdentityStatus.Success && character.Status == WorldEntryIdentityStatus.Success,
            "isolated identity fixture ready for socket admission");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var token = timeout.Token;

        // Operational test timing only. No production protocol/entry parser or
        // public listener; exercise the real existing transport with synthetic frames.
        var normal = new WorldAdmissionIngressOptions(2, TimeSpan.FromSeconds(10),
            TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(30));
        bool invalidHeartbeat = false;
        try { _ = new WorldAdmissionIngressOptions(2, TimeSpan.FromSeconds(10),
            TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(30)); }
        catch (ArgumentOutOfRangeException) { invalidHeartbeat = true; }
        Check(invalidHeartbeat, "heartbeat policy cannot exceed half the configured authority TTL");

        await ExerciseIngressAsync(scope, normal, Result.Success, token, async (client, policy, port) =>
        {
            var stream = client.GetStream();
            byte[] parameter = ParameterFrame("65535 1");
            byte[] part = PacketFrame("0 fixture-entry-one", 1);
            await stream.WriteAsync(parameter.AsMemory(0, 1), token);
            await stream.WriteAsync(parameter[1..].Concat(part[..2]).ToArray(), token);
            await stream.WriteAsync(part[2..], token);
            await policy.FirstEntry.Task.WaitAsync(token);
            Equal(0, port.Admissions, "partial entry never invokes authority");
            await stream.WriteAsync(PacketFrame("1 fixture-entry-two", 1)
                .Concat(PacketFrame("2 fixture-select", 1)).ToArray(), token);
            Equal(owner.AccountId, await policy.Account.Task.WaitAsync(token), "socket entry uses actual persisted account");
            Equal((owner.AccountId, character.CharacterId), await policy.Character.Task.WaitAsync(token),
                "coalesced selection uses actual owned slot");
            AssertFoundation26Bootstrap(await policy.Bootstrap.Task.WaitAsync(token), owner.AccountId, character.CharacterId);
            await port.FirstHeartbeat.Task.WaitAsync(token);
            Equal(1, port.Admissions, "one socket admission");
            Equal(1, port.Binds, "one socket character reservation");
            await stream.WriteAsync(PacketFrame("3 fixture-blocked-after-reservation", 1), token);
            Equal(Result.Success, await policy.Closed.Task.WaitAsync(token), "post-reservation input closes and releases");
            Equal(1, port.Releases, "post-reservation input cannot leak lease");
            Equal(2, policy.EntryFrames, "only complete entry frames reached policy");
            Equal(1, policy.SelectionFrames, "no gameplay or second selection dispatch");
        });

        // Normal peer EOF must go through the same actual socket close path.
        await ExerciseIngressAsync(scope, normal, Result.Success, token, async (client, policy, port) =>
        {
            await client.GetStream().WriteAsync(ParameterFrame("65535 1")
                .Concat(PacketFrame("0 fixture-entry-one", 1)).Concat(PacketFrame("1 fixture-entry-two", 1)).ToArray(), token);
            await policy.Account.Task.WaitAsync(token);
            client.Close();
            Equal(Result.Success, await policy.Closed.Task.WaitAsync(token), "peer EOF releases account lease");
            Equal(1, port.Releases, "EOF cleanup once");
        });

        var shortEntry = new WorldAdmissionIngressOptions(2, TimeSpan.FromMilliseconds(500),
            TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(30));
        await ExerciseIngressAsync(scope, shortEntry, Result.Success, token, async (client, policy, port) =>
        {
            await client.GetStream().WriteAsync(ParameterFrame("65535 1"), token);
            await policy.Parameter.Task.WaitAsync(token);
            Equal(Result.NotFound, await policy.Closed.Task.WaitAsync(token), "incomplete entry expires without lease");
            Equal(0, port.Admissions, "entry timeout never spends permit");
            Equal(0, port.Releases, "no fabricated cleanup tuple");
        });

        var oneFrame = new WorldAdmissionIngressOptions(1, TimeSpan.FromSeconds(10),
            TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(30));
        await ExerciseIngressAsync(scope, oneFrame, Result.Success, token, async (client, policy, port) =>
        {
            await client.GetStream().WriteAsync(ParameterFrame("65535 1")
                .Concat(PacketFrame("0 fixture-entry-one", 1)).Concat(PacketFrame("1 fixture-entry-two", 1)).ToArray(), token);
            Equal(Result.NotFound, await policy.Closed.Task.WaitAsync(token), "frame-budget exhaustion closes before admission");
            Equal(1, policy.EntryFrames, "coalesced tail is not dispatched after frame budget");
            Equal(0, port.Admissions, "frame budget never spends permit");
        });

        await ExerciseIngressAsync(scope, normal, Result.Conflict, token, async (client, policy, port) =>
        {
            await client.GetStream().WriteAsync(ParameterFrame("65535 1")
                .Concat(PacketFrame("0 fixture-entry-one", 1)).Concat(PacketFrame("1 fixture-entry-two", 1)).ToArray(), token);
            await policy.Account.Task.WaitAsync(token);
            await port.FirstHeartbeat.Task.WaitAsync(token);
            Equal(Result.Success, await policy.Closed.Task.WaitAsync(token), "rejected heartbeat closes and releases exact lease");
            Equal(1, port.Releases, "heartbeat denial cleanup once");
            Equal(0, policy.SelectionFrames, "failed heartbeat never dispatches character selection");
        });

        await ExerciseMapSyncAsync(scope, normal, token);
        VerifyFoundation22IdentityScenarios();
        Pass("Foundation 24 real loopback TCP and SQL session ingress, bounded entry, heartbeat and exact cleanup (controlled authority)");
    }

    private static async Task ExerciseIngressAsync(RuntimePersistenceScope scope, WorldAdmissionIngressOptions options,
        Result heartbeatResult, CancellationToken token, Func<TcpClient, IngressPolicy, SocketLeaseProbe, Task> exercise)
    {
        var policy = new IngressPolicy();
        var portReady = new TaskCompletionSource<SocketLeaseProbe>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new ModernTcpServer(new IPEndPoint(IPAddress.Loopback, 0), true,
            1, 8, 8192, TimeSpan.FromSeconds(10), connection =>
            {
                var port = new SocketLeaseProbe(connection, heartbeatResult);
                portReady.SetResult(port);
                return new ModernWorldIngressSession(new ModernWorldAdmissionIngress(connection,
                    new ModernWorldSessionAdmission(scope, port), policy, options));
            });
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(server.LocalEndPoint.Address, server.LocalEndPoint.Port, token);
        var probe = await portReady.Task.WaitAsync(token);
        await exercise(client, policy, probe);
        await server.StopAsync().WaitAsync(token);
        Equal(0, server.ActiveConnections, "real listener drains socket and workers");
        Equal(1, policy.CloseCount, "close policy invoked once");
    }

    // Synthetic output is confined to this loopback fixture. The host owns
    // the real wire codec and must explicitly opt in.
    private sealed class MapTestPolicy : IngressPolicy, IModernWorldMovementPolicy
    {
        public byte MovementSpeed => 10;
        private long _revision;
        public ReadOnlyMemory<byte> EncodeMapUpdate(WorldMapUpdate update)
        {
            var map = update.Map;
            Check(map.Revision > _revision && map.MapId == DefinitionKey, "ordered scoped map stream");
            _revision = map.Revision;
            var ids = string.Join(",", map.Occupants.Select(x => x.CharacterId));
            if (update.Change is WorldMapChange.Move or WorldMapChange.Correction)
            {
                var player = map.Occupants.Single();
                ids += $"|{player.X}|{player.Y}";
            }
            return System.Text.Encoding.ASCII.GetBytes($"{update.Change}|{ids}\n");
        }
    }

    private static async Task ExerciseMapSyncAsync(RuntimePersistenceScope scope,
        WorldAdmissionIngressOptions options, CancellationToken token)
    {
        var world = Guid.NewGuid();
        var policies = new[] { new MapTestPolicy(), new MapTestPolicy { Other = true } };
        int accepted = 0;
        await using var server = new ModernTcpServer(new IPEndPoint(IPAddress.Loopback, 0), true,
            2, 8, 8192, TimeSpan.FromSeconds(10), connection =>
            {
                var policy = policies[Interlocked.Increment(ref accepted) - 1];
                var port = new SocketLeaseProbe(connection, Result.Success);
                return new ModernWorldIngressSession(new ModernWorldAdmissionIngress(connection,
                    new ModernWorldSessionAdmission(scope, port, world), policy, options));
            });

        async Task SelectAsync(TcpClient client)
        {
            await client.ConnectAsync(server.LocalEndPoint.Address, server.LocalEndPoint.Port, token);
            await client.GetStream().WriteAsync(ParameterFrame("65535 1")
                .Concat(PacketFrame("0 fixture-entry-one", 1))
                .Concat(PacketFrame("1 fixture-entry-two", 1))
                .Concat(PacketFrame("2 fixture-select", 1)).ToArray(), token);
        }

        using var first = new TcpClient(AddressFamily.InterNetwork);
        await SelectAsync(first);
        using var firstReader = new System.IO.StreamReader(first.GetStream());
        Equal("Initial|", await firstReader.ReadLineAsync(token), "first peer receives empty map without self");
        var a = await policies[0].Bootstrap.Task.WaitAsync(token);
        using var second = new TcpClient(AddressFamily.InterNetwork);
        await SelectAsync(second);
        using var secondReader = new System.IO.StreamReader(second.GetStream());
        var b = await policies[1].Bootstrap.Task.WaitAsync(token);
        Check(a.CharacterId != b.CharacterId && a.AccountId != b.AccountId, "two independent SQL owners");
        Equal($"Initial|{a.CharacterId}", await secondReader.ReadLineAsync(token), "new peer sees existing peer");
        Equal($"Enter|{b.CharacterId}", await firstReader.ReadLineAsync(token), "existing peer sees arrival");
        Equal(2, WorldMapPresence.For(scope).Read(world, DefinitionKey).Occupants.Count, "two concurrent TCP peers");
        Check(!WorldWalkTarget.TryParse("3 walk 1 2 3", out _) &&
            !WorldWalkTarget.TryParse("3 walk 32768 1 0 10", out _) &&
            !WorldWalkTarget.TryParse("3 other 1 1 0 10", out _), "strict walk frame");
        async Task ExpectMove(long id, int x, int y)
        {
            string expected = $"Move|{id}|{x}|{y}";
            Equal(expected, await firstReader.ReadLineAsync(token), "first socket sees authoritative step");
            Equal(expected, await secondReader.ReadLineAsync(token), "second socket sees same step");
        }
        await second.GetStream().WriteAsync(PacketFrame("3 walk 1 0 0 32767", 1), token);
        await ExpectMove(b.CharacterId, 1, 0);
        // The seeded map blocks (2,0). Neither that tile nor the diagonal
        // through its corner may be entered. Corrections stay on the mover.
        int sequence = 4;
        foreach (string destination in new[] { "2 0", "2 1", "-1 0", "22 0", "3 0" })
        {
            await second.GetStream().WriteAsync(PacketFrame($"{sequence++} walk {destination} 0 99", 1), token);
            Equal($"Correction|{b.CharacterId}|1|0", await secondReader.ReadLineAsync(token),
                "blocked, corner, bounds and intermediate obstruction");
        }
        await second.GetStream().WriteAsync(PacketFrame($"{sequence++} walk 1 1 0 0", 1), token);
        await ExpectMove(b.CharacterId, 1, 1);
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        await second.GetStream().WriteAsync(PacketFrame($"{sequence++} walk 4 1 0 32767", 1), token);
        for (int x = 2; x <= 4; x++) await ExpectMove(b.CharacterId, x, 1);
        Check(elapsed.ElapsedMilliseconds >= 250, "three steps respect two server intervals despite client speed");
        var occupants = WorldMapPresence.For(scope).Read(world, DefinitionKey).Occupants;
        Equal(new WorldMapOccupant(b.CharacterId, 4, 1), occupants.Single(x => x.CharacterId == b.CharacterId),
            "late map reads use live coordinates");
        await first.GetStream().WriteAsync(PacketFrame("3 walk 1 1 0 10", 1), token);
        await ExpectMove(a.CharacterId, 1, 1);
        second.Close();
        Equal($"Leave|{b.CharacterId}", await firstReader.ReadLineAsync(token), "EOF publishes departure");
        Equal(Result.Success, await policies[1].Closed.Task.WaitAsync(token), "second socket released");
        first.Close();
        Equal(Result.Success, await policies[0].Closed.Task.WaitAsync(token), "first socket released");
        await server.StopAsync().WaitAsync(token);
        Equal(0, WorldMapPresence.For(scope).Read(world, DefinitionKey).Occupants.Count, "empty after drain");
        CheckMovementRace(scope, a);
        Pass("Foundation 32 TCP step synchronization, bounds, speed and corner rejection");
        CheckMapFanout(scope, a);
        Pass("Foundation 31 two loopback TCP peers, SQL identities, initial view, arrival and departure");
    }

    private static void CheckMovementRace(RuntimePersistenceScope scope, WorldCharacterBootstrap seed)
    {
        Guid world = Guid.NewGuid(), lease = Guid.NewGuid();
        var presence = WorldMapPresence.For(scope);
        long id = seed.CharacterId;
        Check(presence.TryEnter(world, lease, seed), "movement race membership");
        var stream = presence.Subscribe(world, id, lease);
        Check(stream.TryRead(out _), "initial sync");
        presence.Step(world, id, lease, seed.Map, 1, 0, false);
        Check(stream.TryRead(out var frozen) && frozen.Change == WorldMapChange.Correction &&
            frozen.Map.Occupants.Single().X == 0, "frozen actor remains stationary");
        Parallel.Invoke(() => presence.Step(world, id, lease, seed.Map, 1, 0, true),
            () => presence.Leave(world, id, lease));
        Equal(0, presence.Read(world, DefinitionKey).Occupants.Count, "no resurrection after concurrent close");
        Guid fresh = Guid.NewGuid();
        Check(presence.TryEnter(world, fresh, seed), "replacement enters");
        var replacement = presence.Subscribe(world, id, fresh);
        Check(replacement.TryRead(out _), "replacement initial view");
        presence.Step(world, id, lease, seed.Map, 1, 0, true);
        Check(!replacement.TryRead(out _) && presence.Read(world, DefinitionKey).Occupants.Single().X == 0,
            "stale movement cannot mutate replacement");
        presence.Leave(world, id, fresh);
    }

    private static void CheckMapFanout(RuntimePersistenceScope scope, WorldCharacterBootstrap seed)
    {
        var world = Guid.NewGuid();
        var presence = WorldMapPresence.For(scope);
        var leases = Enumerable.Range(0, 250).Select(_ => Guid.NewGuid()).ToArray();
        var readers = new System.Threading.Channels.ChannelReader<WorldMapUpdate>[leases.Length];
        for (int i = 0; i < leases.Length; i++)
        {
            long id = i + 1;
            Check(presence.TryEnter(world, leases[i], seed with { CharacterId = id }), "synthetic map member");
            Check(presence.Subscribe(world, id, Guid.NewGuid()) == null, "foreign lease cannot subscribe");
            readers[i] = presence.Subscribe(world, id, leases[i]);
            Check(readers[i].TryRead(out var initial) && initial.Change == WorldMapChange.Initial &&
                initial.Map.Occupants.Select(x => x.CharacterId).SequenceEqual(Enumerable.Range(1, i).Select(x => (long)x)),
                "initial view contains exactly earlier peers");
        }
        // Leave reader zero stalled. All other peers consume every arrival.
        for (int i = 1; i < readers.Length; i++)
        {
            for (int j = i + 1; j < readers.Length; j++)
                Check(readers[i].TryRead(out var next) && next.Change == WorldMapChange.Enter &&
                    next.Map.Occupants.Single().CharacterId == j + 1, "ordered peer arrival");
            Check(!readers[i].TryRead(out _), "no duplicate arrival");
        }
        for (int i = leases.Length - 1; i >= 2; i--)
        {
            presence.Leave(world, i + 1, leases[i]);
            Check(readers[1].TryRead(out var next) && next.Change == WorldMapChange.Leave &&
                next.Map.Occupants.Single().CharacterId == i + 1, "healthy reader continues through overflow");
        }
        int buffered = 0;
        while (readers[0].TryRead(out _)) buffered++;
        Equal(256, buffered, "stalled feed bounded");
        Check(readers[0].Completion.Exception?.GetBaseException() is InvalidOperationException,
            "overflow invalidates only stalled feed");
        presence.Leave(world, 1, leases[0]);
        presence.Leave(world, 2, leases[1]);
        Equal(0, presence.Read(world, DefinitionKey).Occupants.Count, "synthetic map drained");
        Pass("Foundation 31 fanout across 250 synthetic map memberships with bounded slow reader");
    }

    private class IngressPolicy : IModernWorldAdmissionPolicy
    {
        public readonly TaskCompletionSource<bool> Parameter = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> FirstEntry = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<long> Account = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<(long, long)> Character = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<WorldCharacterBootstrap> Bootstrap = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<Result> Closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Other { get; init; }
        public int EntryFrames, SelectionFrames, CloseCount;

        public ValueTask<bool> AcceptParameterAsync(ModernTcpConnection connection, int sessionId, ushort initialPacketId, CancellationToken token)
        {
            Check(connection.NegotiatedWorldSessionId == 0 && sessionId == 1 &&
                IPAddress.IsLoopback(connection.RemoteEndPoint.Address), "actual negotiated peer not packet supplied");
            Parameter.TrySetResult(true);
            return ValueTask.FromResult(true);
        }

        public ValueTask<WorldEntryDecision> ReadEntryAsync(ModernTcpConnection connection, string orderedFrame, CancellationToken token)
        {
            Check(connection.NegotiatedWorldSessionId == 1, "ordered entry follows negotiation");
            EntryFrames++;
            if (EntryFrames == 1 && orderedFrame == "0 fixture-entry-one")
            {
                FirstEntry.TrySetResult(true);
                return ValueTask.FromResult(new WorldEntryDecision(WorldEntryAction.NeedMore));
            }
            return ValueTask.FromResult(EntryFrames == 2 && orderedFrame == "1 fixture-entry-two"
                ? new WorldEntryDecision(WorldEntryAction.Admit, Other ? EntryOther : EntryOwner)
                : new WorldEntryDecision(WorldEntryAction.Reject));
        }

        public ValueTask AccountReadyAsync(ModernTcpConnection connection, long accountId, CancellationToken token)
        {
            Account.TrySetResult(accountId);
            return ValueTask.CompletedTask;
        }

        public ValueTask<byte?> ReadCharacterSlotAsync(ModernTcpConnection connection, string orderedFrame, CancellationToken token)
        {
            SelectionFrames++;
            return ValueTask.FromResult<byte?>(orderedFrame == "2 fixture-select" ? (byte)(Other ? 1 : 0) : null);
        }

        public ValueTask CharacterPreparedAsync(ModernTcpConnection connection, WorldCharacterBootstrap bootstrap, CancellationToken token)
        {
            Bootstrap.TrySetResult(bootstrap);
            Character.TrySetResult((bootstrap.AccountId, bootstrap.CharacterId));
            return ValueTask.CompletedTask;
        }

        public ValueTask ClosedAsync(ModernTcpConnection connection, TcpCloseReason reason, Result releaseResult)
        {
            Interlocked.Increment(ref CloseCount);
            Closed.TrySetResult(releaseResult);
            return ValueTask.CompletedTask;
        }
    }

    // Deterministic authority only; IsReady, disconnect and peer lifetime are
    // the actual accepted socket. Real mTLS authority remains tested separately.
    private sealed class SocketLeaseProbe(ModernTcpConnection connection, Result heartbeatResult) : IWorldSessionLeasePort
    {
        public bool IsReady => connection.IsConnected && connection.NegotiatedWorldSessionId == 1;
        public int Admissions, Binds, Releases;
        private long _account;
        private Guid _lease;
        public readonly TaskCompletionSource<bool> FirstHeartbeat = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Disconnect() => connection.Disconnect();

        public Task<Result> AdmitAsync(long accountId, Guid lease, CancellationToken token)
        {
            Check(IsReady && accountId > 0 && lease != Guid.Empty, "only negotiated real socket admits");
            _account = accountId;
            _lease = lease;
            Admissions++;
            return Task.FromResult(Result.Success);
        }

        private void Exact(long accountId, Guid lease) =>
            Check(accountId == _account && lease == _lease && lease != Guid.Empty, "exact admitted lease on socket lifecycle");

        public Task<Result> PulseAsync(long accountId, Guid lease, CancellationToken token)
        {
            Exact(accountId, lease);
            FirstHeartbeat.TrySetResult(true);
            return Task.FromResult(heartbeatResult);
        }

        public Task<Result> BindAsync(long accountId, Guid lease, long characterId, CancellationToken token)
        {
            Exact(accountId, lease);
            Check(characterId > 0 && IsReady, "owned ID and live socket at bind");
            Binds++;
            return Task.FromResult(Result.Success);
        }

        public Task<Result> ReleaseAsync(long accountId, Guid lease)
        {
            Exact(accountId, lease);
            Check(!connection.IsConnected && connection.NegotiatedWorldSessionId == 1,
                "closed socket retains exact session for cleanup");
            Releases++;
            return Task.FromResult(Result.Success);
        }
    }
}
#endif
