#if NET11_0_OR_GREATER
using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using NosGm.Core.Networking.Modern;
using NosGm.DAL;
using NosGm.DAL.EF;
using NosGm.PathFinder;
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
    private class MapTestPolicy : IngressPolicy, IModernWorldMovementPolicy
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
        foreach (string destination in new[] { "2 0", "-1 0", "22 0" })
        {
            await second.GetStream().WriteAsync(PacketFrame($"{sequence++} walk {destination} 0 99", 1), token);
            Equal($"Correction|{b.CharacterId}|1|0", await secondReader.ReadLineAsync(token),
                "blocked or outside destination");
        }
        await second.GetStream().WriteAsync(PacketFrame($"{sequence++} walk 3 0 0 32767", 1), token);
        await ExpectMove(b.CharacterId, 1, 1);
        await ExpectMove(b.CharacterId, 2, 1);
        await ExpectMove(b.CharacterId, 3, 1);
        await ExpectMove(b.CharacterId, 3, 0);
        // A diagonal crossing the blocked corner (2,0) must take two legal cells.
        await second.GetStream().WriteAsync(PacketFrame($"{sequence++} walk 2 1 0 0", 1), token);
        await ExpectMove(b.CharacterId, 3, 1);
        await ExpectMove(b.CharacterId, 2, 1);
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
        // Both EOF paths must commit only the live coordinates before exact release.
        var savedA = await scope.WorldCharacterBootstrap.ReadAsync(a.AccountId, a.Slot, a.CharacterId, token);
        var savedB = await scope.WorldCharacterBootstrap.ReadAsync(b.AccountId, b.Slot, b.CharacterId, token);
        Check(savedA.Status == WorldEntryIdentityStatus.Success && savedB.Status == WorldEntryIdentityStatus.Success,
            "fresh bootstrap reads committed locations");
        Check(savedA.Snapshot.MapX == 1 && savedA.Snapshot.MapY == 1 &&
            savedB.Snapshot.MapX == 4 && savedB.Snapshot.MapY == 1, "position survives EOF and fresh SQL bootstrap");
        Equal(a.Gold, savedA.Snapshot.Gold, "checkpoint does not change gold");
        Equal(a.Inventory.Count, savedA.Snapshot.Inventory.Count, "checkpoint does not change inventory");
        Equal(a.Skills.Count, savedA.Snapshot.Skills.Count, "checkpoint does not change skills");
        var reentry = new ModernWorldSessionAdmission(scope, new SessionTestPort(), world);
        Equal(Result.Success, (await reentry.AdmitAsync(EntryOwner, token)).Status, "fresh session after EOF");
        var reopened = await reentry.SelectCharacterAsync(a.Slot, token);
        Check(reopened.Status == Result.Success && reopened.Bootstrap.MapX == 1 && reopened.Bootstrap.MapY == 1,
            "new lease resumes saved position");
        Equal(Result.Success, await reentry.CloseAsync(), "fresh session releases");
        await CheckPositionCheckpointAsync(scope, a, b, token);
        await CheckPositionCloseRaceAsync(scope, a, token);
        await CheckCheckpointOutsideGateAsync(scope, a, true, token);
        await CheckCheckpointOutsideGateAsync(scope, a, false, token);
        await CheckPeriodicBudgetAsync(token);
        ModernWorldSessionAdmission.EnableLabCheckpointPacing(scope);
        await CheckCheckpointOutsideGateAsync(scope, a, true, token);
        await CheckCheckpointOutsideGateAsync(scope, a, false, token);
        await CheckPooledIsolationResetAsync(token);
        await CheckRouteCacheAsync(a.Map, token);
        CheckRouteAlgorithms();
        await RunFoundation34NavigationScenariosAsync(scope, a, token);
        await Check250MapMovementAsync(scope, a, token);
        CheckMovementRace(scope, a);
        Pass("Foundation 32 TCP step synchronization, bounds, speed and corner rejection");
        CheckMapFanout(scope, a);
        Pass("Foundation 31 two loopback TCP peers, SQL identities, initial view, arrival and departure");
    }

    private static async Task CheckPeriodicBudgetAsync(CancellationToken token)
    {
        var budget = new ModernWorldSessionAdmission.PeriodicBudget();
        int entered = 0;
        var full = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int capacity = ModernWorldSessionAdmission.PeriodicBudget.Capacity;
        var pending = Enumerable.Range(0, capacity + 2).Select(i => budget.RunAsync(async () =>
        {
            if (Interlocked.Increment(ref entered) == capacity) full.TrySetResult(true);
            await release.Task;
            return i != 0;
        })).ToArray();
        try
        {
            await full.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Equal(capacity, Volatile.Read(ref entered), "only the configured writers entered");
            Check(!pending[^1].IsCompleted, "excess periodic writes wait");
        }
        finally { release.TrySetResult(true); }
        var outcomes = await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(5), token);
        Equal(capacity + 2, entered, "all queued writes drained");
        Check(!outcomes[0] && outcomes.Skip(1).All(ok => ok), "rejection propagated to its own caller");
        Pass("Foundation 40.2-G.2 bounded periodic writes and drain");
    }

    private static async Task CheckCheckpointOutsideGateAsync(RuntimePersistenceScope scope, WorldCharacterBootstrap a,
        bool confirmed, CancellationToken token)
    {
        var port = new SessionTestPort
        {
            CheckpointBarrier = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var session = new ModernWorldSessionAdmission(scope, port) { CheckpointInterval = TimeSpan.Zero };
        try
        {
            Equal(Result.Success, (await session.AdmitAsync(EntryOwner, token)).Status, "slow save admission");
            Equal(Result.Success, (await session.SelectCharacterAsync(a.Slot, token)).Status, "slow save selection");
            Check(await session.SubscribeMapAsync(token) != null, "slow save subscription");
            Check(await session.StepAsync(a.Map, 1, 0, true, token), "first dirty position");
            var pulse = session.PulseAsync(token);
            await port.CheckpointStarted.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
            Check(await session.StepAsync(a.Map, 1, 1, true, token).WaitAsync(TimeSpan.FromSeconds(2), token),
                "movement proceeds while the save is pending");
            Equal(Result.Success, await session.PulseAsync(token).WaitAsync(TimeSpan.FromSeconds(2), token),
                "heartbeat continues without starting a duplicate save");
            Equal(1, port.CheckpointCalls, "single pending checkpoint");
            var close = session.CloseAsync();
            Check(!close.IsCompleted && port.Releases == 0, "lease release waits for the pending save");
            port.CheckpointBarrier.SetResult(confirmed);
            Equal(confirmed ? Result.Success : Result.Unavailable, await pulse, "periodic save outcome");
            Equal(confirmed ? Result.Success : Result.Unavailable, await close, "close outcome");
            Equal(confirmed ? 2 : 1, port.CheckpointCalls, "only a confirmed save permits the final update");
            Equal(1, port.Releases, "one release after pending save");
            var saved = (await scope.WorldCharacterBootstrap.ReadAsync(a.AccountId, a.Slot, a.CharacterId, token)).Snapshot;
            Check(confirmed ? saved is { MapX: 1, MapY: 1 } : saved.MapX == a.MapX && saved.MapY == a.MapY,
                confirmed ? "final save follows the older periodic save" : "rejected save rolls back");
            Pass("Foundation 40.2-A.2 checkpoint outside the session gate (" +
                (confirmed ? "confirmed" : "rejected") + ")");
        }
        finally
        {
            port.CheckpointBarrier.TrySetResult(true);
            await session.CloseAsync();
            using var db = CreateSecondaryDefinitionContext();
            var row = db.Character.Single(c => c.CharacterId == a.CharacterId);
            row.MapX = a.MapX;
            row.MapY = a.MapY;
            db.SaveChanges();
        }
    }

    private static async Task CheckPooledIsolationResetAsync(CancellationToken token)
    {
        // One physical connection, so every open below reuses the same session.
        string pooled = new SqlConnectionStringBuilder(connection)
        {
            InitialCatalog = DefinitionDatabase, Pooling = true, MaxPoolSize = 1, ApplicationName = "NosGM-402D"
        }.ConnectionString;
        async Task<(int Session, int Level)> State(SqlConnection open, SqlTransaction current = null)
        {
            using var command = open.CreateCommand();
            command.Transaction = current;
            command.CommandText = "SELECT session_id, transaction_isolation_level " +
                "FROM sys.dm_exec_sessions WHERE session_id = @@SPID";
            using var reader = await command.ExecuteReaderAsync(token);
            Check(await reader.ReadAsync(token), "own session visible");
            return (Convert.ToInt32(reader.GetValue(0)), Convert.ToInt32(reader.GetValue(1)));
        }
        try
        {
            foreach (bool commit in new[] { true, false })
            {
                int used;
                using (var db = new NosGmContext(ReadCommittedConnection.Create(pooled)))
                {
                    db.Database.Connection.Open();
                    using (var tx = db.Database.BeginTransaction(System.Data.IsolationLevel.Serializable))
                    {
                        var during = await State((SqlConnection)db.Database.Connection,
                            (SqlTransaction)tx.UnderlyingTransaction);
                        Equal(4, during.Level, "transaction really was serializable");
                        used = during.Session;
                        if (commit) tx.Commit();
                        else tx.Rollback();
                    }
                    db.Database.Connection.Close();
                }
                using var next = ReadCommittedConnection.Create(pooled);
                await next.OpenAsync(token);
                var after = await State(next);
                Equal(used, after.Session, "same physical session reused");
                Equal(2, after.Level, commit ? "reset after commit" : "reset after rollback");
                using (var change = next.CreateCommand())
                {
                    change.CommandText = "SET TRANSACTION ISOLATION LEVEL SERIALIZABLE";
                    await change.ExecuteNonQueryAsync(token);
                }
                Equal(4, (await State(next)).Level, "explicit isolation change");
                next.Close();
                next.Open();
                var reopened = await State(next);
                Equal(used, reopened.Session, "same physical session on synchronous reopen");
                Equal(2, reopened.Level, "reset on synchronous reopen");
            }
            Pass("Foundation 40.2-D pooled session returns to READ COMMITTED");
        }
        finally
        {
            using var key = new SqlConnection(pooled);
            SqlConnection.ClearPool(key);
        }
    }

    private static async Task CheckPositionCloseRaceAsync(RuntimePersistenceScope scope, WorldCharacterBootstrap a,
        CancellationToken token)
    {
        var port = new SessionTestPort
        {
            PulseBarrier = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var session = new ModernWorldSessionAdmission(scope, port);
        try
        {
            Equal(Result.Success, (await session.AdmitAsync(EntryOwner, token)).Status, "close race admission");
            Equal(Result.Success, (await session.SelectCharacterAsync(a.Slot, token)).Status, "close race selection");
            Check(await session.SubscribeMapAsync(token) != null, "close race map subscription");
            Check(await session.StepAsync(a.Map, 1, 0, true, token), "dirty position");
            var pulse = session.PulseAsync(token);
            await port.PulseStarted.Task.WaitAsync(token);
            var close = session.CloseAsync();
            port.PulseBarrier.TrySetResult(true);
            Equal(Result.Unavailable, await pulse, "heartbeat sees closed socket");
            Equal(Result.Success, await close, "close persists position before exact release");
            Equal(1, port.Releases, "one close-race release");
            var saved = await scope.WorldCharacterBootstrap.ReadAsync(a.AccountId, a.Slot, a.CharacterId, token);
            Check(saved.Snapshot is { MapX: 1, MapY: 0 }, "EOF during heartbeat preserves dirty position");
            Pass("Foundation 33 checkpoint on close racing a successful heartbeat");
        }
        finally
        {
            port.PulseBarrier.TrySetResult(true);
            await session.CloseAsync();
            using var db = CreateSecondaryDefinitionContext();
            var row = db.Character.Single(c => c.CharacterId == a.CharacterId);
            row.MapX = a.MapX;
            row.MapY = a.MapY;
            db.SaveChanges();
        }
    }

    private static async Task CheckPositionCheckpointAsync(RuntimePersistenceScope scope, WorldCharacterBootstrap a,
        WorldCharacterBootstrap b, CancellationToken token)
    {
        try
        {
            bool called = false;
            Task<bool> Confirm(CancellationToken _) { called = true; return Task.FromResult(true); }
            var writer = scope.WorldPositionCheckpoint;
            Check(!await writer.SaveAsync(a.AccountId, a.CharacterId, a.MapId, 0, 0, 3, 1, Confirm, token) && !called,
                "stale coordinate CAS fails before authority confirmation");
            Check(!await writer.SaveAsync(b.AccountId, a.CharacterId, a.MapId, 1, 1, 3, 1, Confirm, token) && !called,
                "foreign character rejected before confirmation");
            Check(!await writer.SaveAsync(a.AccountId, a.CharacterId, a.MapId, 1, 1, 2, 0, Confirm, token) && !called,
                "blocked destination rejected against fresh SQL map");
            Check(!await writer.SaveAsync(a.AccountId, a.CharacterId, a.MapId, 1, 1, 3, 1,
                _ => Task.FromResult(false), token), "expired authority rolls back");
            var unchanged = await scope.WorldCharacterBootstrap.ReadAsync(a.AccountId, a.Slot, a.CharacterId, token);
            Check(unchanged.Snapshot is { MapX: 1, MapY: 1 }, "denied writes preserve durable position");

            // A new bootstrap cannot observe the pre-checkpoint position once
            // the writer has acquired the SQL exclusive lock.
            var locked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var save = writer.SaveAsync(a.AccountId, a.CharacterId, a.MapId, 1, 1, 3, 1, async ct =>
            {
                locked.TrySetResult(true);
                return await release.Task.WaitAsync(ct);
            }, token);
            await locked.Task.WaitAsync(token);
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var read = Task.Run(async () =>
            {
                started.TrySetResult(true);
                return await scope.WorldCharacterBootstrap.ReadAsync(a.AccountId, a.Slot, a.CharacterId, token);
            }, token);
            await started.Task.WaitAsync(token);
            try
            {
                await Task.Delay(100, token);
                Check(!read.IsCompleted, "bootstrap waits for locked position checkpoint");
            }
            finally { release.TrySetResult(true); }
            Check(await save, "confirmed checkpoint commits");
            var after = await read;
            Check(after.Status == WorldEntryIdentityStatus.Success && after.Snapshot is { MapX: 3, MapY: 1 },
                "waiting bootstrap sees committed position");
            Pass("Foundation 33 scoped SQL position recovery, stale authority and concurrent bootstrap");
        }
        finally
        {
            using var db = CreateSecondaryDefinitionContext();
            var first = db.Character.Single(c => c.CharacterId == a.CharacterId);
            var second = db.Character.Single(c => c.CharacterId == b.CharacterId);
            first.MapX = a.MapX;
            first.MapY = a.MapY;
            second.MapX = b.MapX;
            second.MapY = b.MapY;
            db.SaveChanges();
        }
    }

    private static async Task CheckRouteCacheAsync(WorldMapDefinition map, CancellationToken token)
    {
        var cache = new WorldRouteCache();
        var world = Guid.NewGuid();
        var origin = new RouteCell(0, 0);
        var goal = new RouteCell(3, 0);
        var first = await cache.FindAsync(world, map, origin, goal, token);
        var reused = await cache.FindAsync(world, map, origin, goal, token);
        Check(first.Status == RouteStatus.Found && ReferenceEquals(first.Steps, reused.Steps),
            "same immutable terrain and endpoints reuse a route");
        var other = await cache.FindAsync(Guid.NewGuid(), map, origin, goal, token);
        Check(!ReferenceEquals(first.Steps, other.Steps), "different world never shares cached route");
        for (int n = 0; n <= WorldRouteCache.Capacity; n++)
            await cache.FindAsync(Guid.NewGuid(), map, origin, goal, token);
        Equal(WorldRouteCache.Capacity, cache.Count, "strict cache entry limit");
        var evicted = await cache.FindAsync(world, map, origin, goal, token);
        Check(!ReferenceEquals(first.Steps, evicted.Steps), "least recent route evicted");
        Pass("Foundation 33 immutable terrain route cache and bounded eviction");
    }

    private static void CheckRouteAlgorithms()
    {
        static double Validate(RouteCell start, RouteCell goal, bool[,] grid, RouteResult result)
        {
            if (result.Status != RouteStatus.Found) return double.PositiveInfinity;
            bool Open(short x, short y) => x >= 0 && y >= 0 && x < grid.GetLength(0) &&
                y < grid.GetLength(1) && grid[x, y];
            double cost = 0;
            foreach (var next in result.Steps)
            {
                int dx = Math.Abs(next.X - start.X), dy = Math.Abs(next.Y - start.Y);
                Check(dx <= 1 && dy <= 1 && dx + dy > 0 && Open(next.X, next.Y) &&
                    (dx == 0 || dy == 0 || (Open(start.X, next.Y) && Open(next.X, start.Y))), "validated route cell");
                cost += dx + dy == 2 ? Math.Sqrt(2) : 1;
                start = next;
            }
            Equal(goal, start, "route reaches exact requested goal");
            return cost;
        }
        static (bool[,] Grid, RouteCell Start, RouteCell Goal) Sample(int seed, int size)
        {
            var rng = new Random(seed);
            var grid = new bool[size, size];
            for (int x = 0; x < size; x++)
            for (int y = 0; y < size; y++)
                grid[x, y] = rng.NextDouble() >= .23;
            var start = new RouteCell((short)rng.Next(size), (short)rng.Next(size));
            var goal = new RouteCell((short)rng.Next(size), (short)rng.Next(size));
            grid[start.X, start.Y] = grid[goal.X, goal.Y] = true;
            return (grid, start, goal);
        }
        static RouteResult Find((bool[,] Grid, RouteCell Start, RouteCell Goal) input, bool jump) =>
            BoundedRouteSearch.Find(input.Start, input.Goal,
                (x, y) => x >= 0 && y >= 0 && x < input.Grid.GetLength(0) && y < input.Grid.GetLength(1) &&
                    input.Grid[x, y], jump);

        // The previously shipped A* supplies independent results for small maps.
        for (int seed = 0; seed < 500; seed++)
        {
            var input = Sample(seed, 12);
            var (grid, start, goal) = input;
            var legacy = Enumerable.Range(0, 12).Select(x =>
                Enumerable.Range(0, 12).Select(y => new GridPos
                {
                    X = (short)x, Y = (short)y, Value = grid[x, y] ? (byte)0 : (byte)1
                }).ToArray()).ToArray();
            var expected = AStarPathFinder.FindPath(legacy[start.X][start.Y], legacy[goal.X][goal.Y], legacy);
            var astar = Find(input, false);
            var jps = Find(input, true);
            Check(astar.Status != RouteStatus.BudgetExceeded && astar.Status == jps.Status,
                "small-grid reachability parity");
            Equal(expected.Count > 0, astar.Status == RouteStatus.Found, "legacy reachability parity");
            var a = Validate(start, goal, grid, astar);
            var b = Validate(start, goal, grid, jps);
            Check(a == b || Math.Abs(a - b) < 1e-6, "strict collision shortest path parity");
            if (expected.Count > 0)
            {
                var cells = expected.Where(c => c.X != start.X || c.Y != start.Y)
                    .Select(c => new RouteCell(c.X, c.Y)).ToArray();
                var oldCost = Validate(start, goal, grid, new RouteResult(RouteStatus.Found, cells, 0));
                Check(Math.Abs(a - oldCost) < 1e-6, "legacy shortest path cost parity");
            }
        }

        // Identical 250-player request set, independent of SQL and wire output.
        // Large graphs may exhaust either budget; never treat exhaustion as a route.
        var inputs = Enumerable.Range(0, 250).Select(n => Sample(n + 1000, 64)).ToArray();
        var results = new RouteResult[3][];
        for (int algorithm = 0; algorithm < results.Length; algorithm++)
        {
            bool jump = algorithm == 1;
            bool hybrid = algorithm == 2;
            var times = new double[inputs.Length];
            var allocations = new long[inputs.Length];
            var output = results[algorithm] = new RouteResult[inputs.Length];
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            TimeSpan cpuStart = process.TotalProcessorTime;
            long ramStart = process.WorkingSet64;
            var wall = System.Diagnostics.Stopwatch.StartNew();
            Parallel.For(0, inputs.Length, new ParallelOptions { MaxDegreeOfParallelism = 8 }, n =>
            {
                long alloc = GC.GetAllocatedBytesForCurrentThread();
                long tick = System.Diagnostics.Stopwatch.GetTimestamp();
                if (hybrid)
                {
                    var input = inputs[n];
                    output[n] = BoundedRouteSearch.FindAdaptive(input.Start, input.Goal,
                        (x, y) => x >= 0 && y >= 0 && x < input.Grid.GetLength(0) &&
                            y < input.Grid.GetLength(1) && input.Grid[x, y]);
                }
                else output[n] = Find(inputs[n], jump);
                times[n] = System.Diagnostics.Stopwatch.GetElapsedTime(tick).TotalMilliseconds;
                allocations[n] = GC.GetAllocatedBytesForCurrentThread() - alloc;
            });
            wall.Stop();
            process.Refresh();
            Array.Sort(times);
            double P(double q) => times[(int)Math.Ceiling(times.Length * q) - 1];
            Console.WriteLine(FormattableString.Invariant(
                $"[ROUTE-BENCH] {(hybrid ? "HYBRID" : jump ? "JPS" : "A*")} requests=250 found={output.Count(r => r.Status == RouteStatus.Found)} budget={output.Count(r => r.Status == RouteStatus.BudgetExceeded)} p50_ms={P(.50):F3} p95_ms={P(.95):F3} p99_ms={P(.99):F3} rps={inputs.Length / Math.Max(.001, wall.Elapsed.TotalSeconds):F1} cpu_ms={(process.TotalProcessorTime - cpuStart).TotalMilliseconds:F1} allocated_bytes={allocations.Sum()} working_set_delta={process.WorkingSet64 - ramStart}"));
            for (int n = 0; n < inputs.Length; n++)
                Validate(inputs[n].Start, inputs[n].Goal, inputs[n].Grid, output[n]);
        }
        for (int n = 0; n < inputs.Length; n++)
        {
            var a = results[0][n];
            var b = results[1][n];
            var hybrid = results[2][n];
            if (a.Status != RouteStatus.BudgetExceeded)
            {
                Equal(a.Status, hybrid.Status, "hybrid preserves baseline reachability");
                var baseCost = Validate(inputs[n].Start, inputs[n].Goal, inputs[n].Grid, a);
                var hybridCost = Validate(inputs[n].Start, inputs[n].Goal, inputs[n].Grid, hybrid);
                Check(baseCost == hybridCost || Math.Abs(baseCost - hybridCost) < 1e-6, "hybrid cost parity");
            }
            if (a.Status == RouteStatus.BudgetExceeded || b.Status == RouteStatus.BudgetExceeded) continue;
            Equal(a.Status, b.Status, "250-player reachability parity within budget");
            var costA = Validate(inputs[n].Start, inputs[n].Goal, inputs[n].Grid, a);
            var costB = Validate(inputs[n].Start, inputs[n].Goal, inputs[n].Grid, b);
            Check(costA == costB || Math.Abs(costA - costB) < 1e-6, "250-player route cost parity");
        }
        Pass("Foundation 33 A* and strict JPS oracle and 250-player route benchmark");
    }

    private static async Task Check250MapMovementAsync(RuntimePersistenceScope scope,
        WorldCharacterBootstrap seed, CancellationToken token)
    {
        var presence = WorldMapPresence.For(scope);
        var world = Guid.NewGuid();
        var leases = Enumerable.Range(0, 250).Select(_ => Guid.NewGuid()).ToArray();
        var feeds = new System.Threading.Channels.ChannelReader<WorldMapUpdate>[leases.Length];
        var plans = new RouteResult[leases.Length];
        try
        {
            for (int i = 0; i < leases.Length; i++)
            {
                Check(presence.TryEnter(world, leases[i], seed with { CharacterId = i + 1 }), "250-member movement");
                feeds[i] = presence.Subscribe(world, i + 1, leases[i]);
            }
            foreach (var feed in feeds)
                while (feed.TryRead(out _)) { }
            var tasks = leases.Select(async (lease, i) =>
            {
                var route = await presence.PlanAsync(world, i + 1, lease, seed.Map, new(3, 0), token);
                Check(route is { Status: RouteStatus.Found }, "250 members get a detour");
                plans[i] = route.Value;
            });
            await Task.WhenAll(tasks);
            int length = plans[0].Steps.Count;
            for (int step = 0; step < length; step++)
            {
                Parallel.For(0, leases.Length, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
                {
                    var next = plans[i].Steps[step];
                    Check(presence.Step(world, i + 1, leases[i], seed.Map, next.X, next.Y, true), "concurrent step");
                });
                foreach (var feed in feeds)
                {
                    int count = 0;
                    while (feed.TryRead(out var update))
                    {
                        Equal(WorldMapChange.Move, update.Change, "only movement deltas");
                        count++;
                    }
                    Equal(leases.Length, count, "all 250 actors visible once per round");
                }
            }
            var final = presence.Read(world, DefinitionKey).Occupants;
            Check(final.Count == 250 && final.All(x => x.X == 3 && x.Y == 0),
                "250 synthetic actors arrive through legal detours");
            Pass("Foundation 33 concurrent movement and bounded fanout for 250 map members");
        }
        finally
        {
            for (int i = 0; i < leases.Length; i++) presence.Leave(world, i + 1, leases[i]);
        }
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
        public bool Other { get; set; }
        protected virtual string SelectionFrame => "2 fixture-select";
        public int EntryFrames, SelectionFrames, CloseCount;

        public virtual ValueTask<bool> AcceptParameterAsync(ModernTcpConnection connection, int sessionId, ushort initialPacketId, CancellationToken token)
        {
            Check(connection.NegotiatedWorldSessionId == 0 && sessionId == 1 &&
                IPAddress.IsLoopback(connection.RemoteEndPoint.Address), "actual negotiated peer not packet supplied");
            Parameter.TrySetResult(true);
            return ValueTask.FromResult(true);
        }

        public virtual ValueTask<WorldEntryDecision> ReadEntryAsync(ModernTcpConnection connection, string orderedFrame, CancellationToken token)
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
            return ValueTask.FromResult<byte?>(orderedFrame == SelectionFrame ? (byte)(Other ? 1 : 0) : null);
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
