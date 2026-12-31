using System.Data.Entity.Infrastructure;
using System.Net;
using Microsoft.Data.SqlClient;
using NosGm.Cluster.Contracts.V1;
using NosGm.Communication.Client;
using NosGm.Core.Networking.Modern;
using NosGm.DAL;
using NosGm.DAL.EF;
using NosGm.Data;
using NosGm.Domain;
using NosGm.Master.Library.Client;
using NosGm.World.Runtime;
using NosGM.PacketInspector;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;

if (args.Length != 3 || args[0] != "--isolated" || !Guid.TryParseExact(args[1], "N", out var run) ||
    run == Guid.Empty || !int.TryParse(args[2], out int limit) || limit is < 1 or > 250 ||
    !Console.IsInputRedirected || !Console.IsOutputRedirected || !OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("Explicit private Windows session and connection limit required.");
    return 2;
}

string stage = "configuration";
try
{
    string side = Environment.GetEnvironmentVariable("NOSGM_LAB_HANDOFF");
    string waveSize = Environment.GetEnvironmentVariable("NOSGM_LAB_RECOVERY_PLAYERS");
    bool wave = waveSize != null;
    bool recovery = side is "catalog" or "east" or "west" || (wave && side == "central");
    int fixturesCount = limit;
    if (wave && (!recovery || !int.TryParse(waveSize, out fixturesCount) ||
        fixturesCount is not (10 or 50 or 252) || limit != (fixturesCount + 2) / 3))
        throw new InvalidOperationException("Invalid private three-channel recovery configuration.");
    if (recovery != (Environment.GetEnvironmentVariable(LocalIdentity.GenerationVariable) != null))
        throw new InvalidOperationException("Recovery requires explicit generation and side.");
    if (side != null && ((!recovery && side is not ("source" or "target")) || (!wave && limit != 6) ||
        Environment.GetEnvironmentVariable("NOSGM_LAB_CHANNEL") != null ||
        Environment.GetEnvironmentVariable("NOSGM_MEASURE_WORLD") != "0" ||
        Environment.GetEnvironmentVariable("NOSGM_SHARED_LAB") == "1" ||
        Environment.GetEnvironmentVariable("NOSGM_LAB_TRANSFER") != "0")) throw new InvalidOperationException();
    var options = LocalIdentity.For(ClusterNodeRole.World, side == null ? null : "local403-" + side);
    using var world = new GrpcClusterCommunicationTransport(options);
    using var authority = new ModernWorldPermitAdmission(options);
    string channelText = Environment.GetEnvironmentVariable("NOSGM_LAB_CHANNEL");
    int channel = channelText == null ? 0 : int.Parse(channelText);
    if (channel is < 0 or > 2) throw new InvalidOperationException();
    bool shared = Environment.GetEnvironmentVariable("NOSGM_SHARED_LAB") == "1";
    bool sqlLogin = Environment.GetEnvironmentVariable("NOSGM_LAB_SQL_LOGIN") == "1";
    if (sqlLogin && (limit != 3 || side != null || shared || channelText != null ||
        Environment.GetEnvironmentVariable("NOSGM_MEASURE_WORLD") != "0" ||
        Environment.GetEnvironmentVariable("NOSGM_LAB_TRANSFER") != "0")) throw new InvalidOperationException();
    bool owner = recovery ? side == "catalog" : side != "target" && (!shared || channel == 0);
    string Marker(string name) => Path.Combine(Path.GetTempPath(), $"NosGM401_{run:N}", "barrier", name);
    async Task WaitFor(string name)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        while (!File.Exists(Marker(name))) await Task.Delay(100, deadline.Token);
    }
    if (shared && (Environment.GetEnvironmentVariable("NOSGM_LAB_CHANNELS") != "3" ||
        channelText == null || limit is not (10 or 84) || Environment.GetEnvironmentVariable("NOSGM_MEASURE_WORLD") != "1" ||
        !Directory.Exists(Path.GetDirectoryName(Marker("seeded"))))) throw new InvalidOperationException();
    if (shared && !owner) await WaitFor("seeded");
    // The supervisor starts the second process only after source readiness.
    Guid catalog = sqlLogin || shared || side != null ? run : Guid.NewGuid();
    // The caller cannot supply a connection string, database name or attach path.
    var builder = new SqlConnectionStringBuilder(
        $@"Data Source=(localdb)\NosGM401_{run:N};Initial Catalog=NosGM401_{catalog:N};" +
        "Integrated Security=True;Pooling=False;Connect Timeout=20;Encrypt=True;TrustServerCertificate=True");
    NosGmContext Open() => new(new SqlConnection(builder.ConnectionString));
    // This private instance belongs exclusively to this run. Never reset its counters.
    (long Log, long Locks, long Io) Waits()
    {
        using var monitor = new SqlConnection(builder.ConnectionString);
        monitor.Open();
        using var cmd = monitor.CreateCommand();
        cmd.CommandTimeout = 5;
        cmd.CommandText = @"SELECT
            SUM(CASE WHEN wait_type = 'WRITELOG' THEN wait_time_ms ELSE 0 END),
            SUM(CASE WHEN wait_type LIKE 'LCK[_]M[_]%' THEN wait_time_ms ELSE 0 END),
            SUM(CASE WHEN wait_type LIKE 'PAGEIOLATCH[_]%' THEN wait_time_ms ELSE 0 END)
            FROM sys.dm_os_wait_stats";
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) throw new InvalidOperationException("Missing SQL wait counters");
        return (reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2));
    }
    long Deadlocks()
    {
        using var db = Open();
        return db.Database.SqlQuery<long>(@"SELECT COALESCE(MAX(cntr_value), CONVERT(bigint,-1))
            FROM sys.dm_os_performance_counters WHERE counter_name='Number of Deadlocks/sec'
            AND instance_name='_Total' AND object_name LIKE '%:Locks'").Single();
    }
    Dictionary<int, (string Kind, string Drive, long Writes, long Bytes, long Stall, long Pages)> FileCounters()
    {
        using var db = new SqlConnection(builder.ConnectionString);
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandTimeout = 5;
        cmd.CommandText = @"SELECT f.file_id, f.type_desc,
            CASE WHEN LEFT(f.physical_name,2) LIKE '[A-Za-z]:' THEN LEFT(f.physical_name,2) ELSE '?' END,
            v.num_of_writes, v.num_of_bytes_written, v.io_stall_write_ms, CONVERT(bigint,f.size)
            FROM sys.database_files AS f
            JOIN sys.dm_io_virtual_file_stats(DB_ID(), NULL) AS v ON v.file_id=f.file_id
            WHERE f.type IN (0,1)";
        using var reader = cmd.ExecuteReader();
        var result = new Dictionary<int, (string, string, long, long, long, long)>();
        while (reader.Read())
            result.Add(reader.GetInt32(0), (reader.GetString(1), reader.GetString(2), reader.GetInt64(3),
                reader.GetInt64(4), reader.GetInt64(5), reader.GetInt64(6)));
        return result;
    }
    stage = "fresh schema";
    using var schema = Open();
    if (!builder.EquivalentTo(new SqlConnectionStringBuilder(schema.Database.Connection.ConnectionString)) ||
        schema.Database.Exists() == owner) throw new InvalidOperationException();
    var model = ((IObjectContextAdapter)schema).ObjectContext;
    bool measure = Environment.GetEnvironmentVariable("NOSGM_MEASURE_WORLD") == "1";
    bool pooling = Environment.GetEnvironmentVariable("NOSGM_LAB_SQL_POOLING") != "0";
    string runtimeSql = new SqlConnectionStringBuilder(builder.ConnectionString) { Pooling = pooling }.ConnectionString;
    if (owner)
    {
        stage = "private catalog creation";
        model.CommandTimeout = 120;
        model.CreateDatabase();
    }
    try
    {
        // Lab A/B switch. Only runtime operations pool; schema creation, fixtures
        // and readback keep the unpooled string so nothing else changes.
        using var fixtures = new RuntimePersistenceScope(Open);
        stage = "isolated fixtures";
        if (owner)
        {
            var grid = new byte[4 + 32 * 32];
            grid[0] = grid[2] = 32;
            if (fixtures.Definitions.Maps.Insert(new MapDTO { MapId = 20001, GridMapId = 20001,
                Name = "Private401", Data = grid }) == null) throw new InvalidOperationException();
            // Channels share one authority, so account names and ids must not collide.
            for (int seed = 0; seed < (shared ? 3 : 1); seed++)
            using (var db = Open())
            {
                // Never-used identity on a fresh table: the first row takes this value.
                if (!shared && channel > 0)
                {
                    // Fixed statements only, on the new private catalog. The shared
                    // authority checks character uniqueness across all worlds too.
                    db.Database.ExecuteSqlCommand(channel == 1
                        ? "DBCC CHECKIDENT ('dbo.Account', RESEED, 1001); DBCC CHECKIDENT ('dbo.Character', RESEED, 1001);"
                        : "DBCC CHECKIDENT ('dbo.Account', RESEED, 2001); DBCC CHECKIDENT ('dbo.Character', RESEED, 2001);");
                }
                string suffix = shared ? seed.ToString() : channelText;
                for (int i = 0; i < fixturesCount; i++)
                {
                    var account = new Account { Name = $"Lab{run.ToString("N")[..8]}{suffix}{i:D3}",
                        Authority = AuthorityType.User, Language = "en" };
                    db.Account.Add(account);
                    db.Character.Add(new Character { Account = account, Name = $"LabHero{suffix}{i:D3}",
                        Slot = 0, State = (byte)CharacterState.Active, MapId = 20001, Level = 1, Hp = 100, Mp = 100 });
                    if (sqlLogin && i < 2)
                        db.Character.Add(new Character { Account = account, Name = i == 0 ? "LabSecond" : "LabRetired",
                            Slot = 1, JobLevel = 2, State = (byte)(i == 0 ? CharacterState.Active : CharacterState.Inactive),
                            MapId = 20001, Level = 1, Hp = 100, Mp = 100 });
                }
                db.SaveChanges();
                if (sqlLogin)
                {
                    LocalRewards.Create(db);
                    var hero = db.Character.Single(c => c.Name == "LabSecond");
                    void Equip(short vnum, EquipmentType slot)
                    {
                        var definition = new NosGm.DAL.EF.Item { VNum = vnum, Name = $"Fixture{vnum}",
                            EquipmentSlot = slot, IsColored = slot == EquipmentType.Hat };
                        db.Item.Add(definition);
                        db.ItemInstance.Add(new NosGm.DAL.EF.ItemInstance { Id = Guid.NewGuid(), Character = hero,
                            Item = definition, ItemVNum = vnum, Type = InventoryType.Wear, Slot = (short)slot,
                            Design = 7, Amount = 1 });
                    }
                    void Give(Character owner, short number, InventoryType type, short slot, EquipmentType equipment)
                    {
                        var item = new NosGm.DAL.EF.Item { VNum = number, Name = $"Lab{number}", EquipmentSlot = equipment };
                        db.Item.Add(item);
                        db.ItemInstance.Add(new NosGm.DAL.EF.ItemInstance { Id = Guid.NewGuid(), Character = owner,
                            Item = item, ItemVNum = number, Type = type, Slot = slot, Amount = 1 });
                    }
                    LocalTrade.Seed(db, hero, db.Character.Single(c => c.Name == "LabHero001"));
                    LocalRewards.SeedStacks(db, hero);
                    Give(hero, LocalRewards.Ring, InventoryType.Equipment, 0, EquipmentType.Ring);
                    Give(db.Character.Single(c => c.Name == "LabHero001"), LocalRewards.Potion, InventoryType.Main, 1, default);
                    Equip(301, EquipmentType.Hat);
                    Equip(302, EquipmentType.MainWeapon);
                    Equip(303, EquipmentType.WeaponSkin);
                    var pet = new NosGm.DAL.EF.NpcMonster { NpcMonsterVNum = 401, Name = "LabPet", Speed = 10, MaxHP = 50 };
                    db.NpcMonster.Add(pet);
                    db.Mate.Add(new NosGm.DAL.EF.Entities.Mate { Character = hero, NpcMonster = pet,
                        NpcMonsterVNum = 401, Skin = 9, Name = "LabPet", MateType = MateType.Pet, Level = 1,
                        IsTeamMember = true, Hp = 50, Mp = 50 });
                    db.NpcMonster.Add(new NosGm.DAL.EF.NpcMonster { NpcMonsterVNum = 402, Name = "LabMob",
                        IsHostile = true, Speed = 10, MaxHP = 50 });
                    db.NpcMonster.Add(new NosGm.DAL.EF.NpcMonster { NpcMonsterVNum = 403, Name = "LabGuide", MaxHP = 50 });
                    db.SaveChanges();
                    db.MapMonster.Add(new NosGm.DAL.EF.MapMonster { MapMonsterId = 601, MapId = 20001, MonsterVNum = 402,
                        MapX = 6, MapY = 0, IsMoving = true });
                    db.MapNpc.Add(new NosGm.DAL.EF.MapNpc { MapNpcId = 602, MapId = 20001, NpcVNum = 403,
                        MapX = 8, MapY = 4, Dialog = 1 });
                    LocalShop.Seed(db);
                    var seeded = db.Account.ToList().OrderBy(a => a.Name, StringComparer.Ordinal).ToArray();
                    foreach (int index in new[] { 0, 2 })
                        db.PenaltyLog.Add(new PenaltyLog { AccountId = seeded[index].AccountId, AdminName = "TestKit",
                            DateStart = DateTime.Now.AddDays(-2), DateEnd = DateTime.Now.AddDays(index == 0 ? -1 : 1),
                            Penalty = PenaltyType.Banned, IP = "127.0.0.1", Reason = "synthetic Login fixture" });
                    db.SaveChanges();
                }
            }
            if (shared)
            {
                stage = "private deadlock counter";
                // Fresh run-owned LocalDB only. Synchronous counts, no event payloads.
                using var monitor = new SqlConnection(builder.ConnectionString);
                monitor.Open();
                using var cmd = monitor.CreateCommand();
                cmd.CommandText = @"CREATE EVENT SESSION [NosGM401Counts] ON SERVER
                    ADD EVENT sqlserver.xml_deadlock_report,
                    ADD EVENT sqlserver.sql_batch_starting(WHERE ([sqlserver].[client_app_name]=N'NosGM401Monitor'))
                    ADD TARGET package0.event_counter";
                cmd.ExecuteNonQuery();
                cmd.CommandText = "ALTER EVENT SESSION [NosGM401Counts] ON SERVER STATE=START";
                cmd.ExecuteNonQuery();
                File.WriteAllText(Marker("seeded"), "");
            }
        }
        var accounts = new Dictionary<string, long>(StringComparer.Ordinal);
        string prefix = $"Lab{run.ToString("N")[..8]}{channelText}";
        using (var db = Open())
        {
            var all = db.Account.ToList();
            if (all.Count != fixturesCount * (shared ? 3 : 1)) throw new InvalidOperationException("Fixture count");
            foreach (var row in all.Where(r => r.Name.StartsWith(prefix, StringComparison.Ordinal)))
                accounts.Add(row.Name, row.AccountId);
            if (accounts.Count != fixturesCount) throw new InvalidOperationException("Fixture ownership");
        }
        if (side == "catalog")
        {
            // Keep the disposable schema alive while the World processes are replaced.
            // This owner never listens on TCP. Row blocking is exclusive to the wave test.
            foreach (var pair in accounts) Console.WriteLine($"ROW {pair.Key} {pair.Value}");
            if (wave)
            {
                using var monitor = Open();
                var pid = monitor.Database.SqlQuery<int>("SELECT CAST(SERVERPROPERTY('ProcessID') AS int)").Single();
                Console.WriteLine($"SQLPID {pid}");
            }
            Console.WriteLine("CATALOG");
            Console.Out.Flush();
            while (await Console.In.ReadLineAsync() is string instruction)
            {
                if (instruction == "stop") return 0;
                if (wave && instruction.Split(' ') is ["block", var accountText] &&
                    long.TryParse(accountText, out long held) && accounts.ContainsValue(held))
                {
                    await RecoveryCatalog.HoldCheckpointAsync(builder.ConnectionString, held);
                    continue;
                }
                if (instruction != "positions") throw new InvalidOperationException("Unknown catalog request");
                using var readback = Open();
                var positions = readback.Character.ToList();
                if (positions.Count != fixturesCount || positions.Any(c => c.MapId != 20001))
                    throw new InvalidOperationException("Unexpected catalog state");
                Console.WriteLine(string.Join(" ", positions.Select(c => $"{c.AccountId},{c.CharacterId},{c.MapX},{c.MapY}")));
                Console.Out.Flush();
            }
            return 1;
        }
        var owned = accounts.Values.ToHashSet();
        if (measure)
        {
            using var db = Open();
            int sqlPid = db.Database.SqlQuery<int>("SELECT CAST(SERVERPROPERTY('ProcessID') AS int)").Single();
            Console.WriteLine($"SQLPID {sqlPid}");
            foreach (var row in db.Character.ToList().Where(r => owned.Contains(r.AccountId)))
                Console.WriteLine($"CHAR {row.AccountId} {row.CharacterId}");
        }
        using var scope = new RuntimePersistenceScope(() => new NosGmContext(ReadCommittedConnection.Create(runtimeSql)));
        var id = Guid.NewGuid();
        if (measure || wave) ModernWorldSessionAdmission.EnableLabCheckpointPacing(scope);
        using var admissionSlots = wave ? new SemaphoreSlim(2, 2) : null;
        var timing = new WorldAdmissionIngressOptions(2, TimeSpan.FromSeconds(30),
            // Leave room for logins, confirmations and release in the shared replay window.
            TimeSpan.FromMilliseconds(channelText == null && !wave ? 1000 : 1750), TimeSpan.FromSeconds(side == null || wave ? 300 : 30));
        bool transfer = Environment.GetEnvironmentVariable("NOSGM_LAB_TRANSFER") == "1";
        if (transfer && (measure || shared || channelText != null)) throw new InvalidOperationException();
        var origin = new TaskCompletionSource<(ModernWorldSessionAdmission Admission, int Session, string Name)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var handoff = side == "source" ? new ProcessHandoff() : null;
        var roster = sqlLogin ? new System.Collections.Concurrent.ConcurrentDictionary<long, LocalPlayerView>() : null;
        await using var actors = sqlLogin
            ? await WorldMapEntityRuntime.OpenCombatAsync(scope, id, 20001, CancellationToken.None)
                ?? throw new InvalidOperationException("Private entity runtime unavailable")
            : null;
        LocalEntityCatalog catalogView = null;
        if (sqlLogin)
        {
            using var db = Open();
            catalogView = LocalEntityCatalog.Read(db);
        }
        await using var combat = sqlLogin ? new LocalCombat(actors, catalogView.MonsterId, new LocalRewards(Open, actors)) : null;
        if (sqlLogin) await combat.Rewards.CheckContentionAsync(catalogView.OwnerId);
        if (sqlLogin) await LocalChat.VerifyAsync();
        var chat = sqlLogin ? new LocalChat(TimeProvider.System) : null;
        var shop = sqlLogin ? new LocalShop(Open, actors) : null;
        var trade = sqlLogin ? new LocalTrade(Open, actors) : null;
        IModernTcpSession Source(ModernTcpConnection socket)
        {
            if (handoff != null) return handoff.Create(socket, id, scope, authority, accounts, timing);
            if (sqlLogin)
            {
                var packets = new LocalMapPackets(roster, combat, catalogView, trade, shop, chat);
                return ModernWorldAdmissionSessions.Create(socket, id, scope, authority,
                    new LocalEntityPolicy(accounts, new LocalCharacterScreen(Open, packets), actors), timing);
            }
            if (!transfer)
                return ModernWorldAdmissionSessions.Create(socket, id, scope, authority, new LocalPolicy(accounts,
                    slots: admissionSlots), timing);
            ModernWorldSessionAdmission active = null;
            var policy = new LocalPolicy(accounts, (sessionId, name) =>
                origin.TrySetResult((active, sessionId, name)));
            return ModernWorldAdmissionSessions.Create(socket, id, scope, authority, policy, timing, out active);
        }
        stage = "loopback registration";
        await using var report = PacketReport.Start(InspectorHost.World);
        await using var server = new ModernTcpServer(new IPEndPoint(IPAddress.Loopback, 0), true,
            limit, (measure || wave) && limit >= 84 ? 128 : 64, 65536, TimeSpan.FromSeconds(30), Source, report?.Trace);
        var drain = new Lazy<Task>(async () => await server.StopAsync());
        long startedRegistration = System.Diagnostics.Stopwatch.GetTimestamp();
        var registration = side == null
            ? await world.RegisterWorldServerAsync(id, "127.0.0.1", server.LocalEndPoint.Port, limit, "local401", CancellationToken.None)
            : await world.RegisterLeasedWorldAsync(id, "127.0.0.1", server.LocalEndPoint.Port, limit, "local401", CancellationToken.None);
        if (registration.Result != Result.Success) throw new InvalidOperationException();
        await using var heartbeat = side == null ? null : new WorldHeartbeat(world, id, startedRegistration, drain);
        Task<string> ReadCommandAsync() => heartbeat == null ? Console.In.ReadLineAsync() : heartbeat.ReadAsync();
        try
        {
            stage = "serving";
            if (shared) File.WriteAllText(Marker($"world-{channel}"), id.ToString("N"));
            if (side != null) Console.WriteLine($"WORLD {id:D}");
            if (!wave)
                foreach (var pair in accounts) Console.WriteLine($"ROW {pair.Key} {pair.Value}");
            Console.WriteLine($"READY {server.LocalEndPoint.Port}");
            Console.Out.Flush();
            // EOF from the supervising process also drains all live connections.
            var command = await ReadCommandAsync();
            if (handoff != null && command != null)
            {
                stage = "cross-process checkpoint and release";
                await handoff.SendAsync(command, Open, scope, id);
                stage = "target checkpoint readback";
                command = await ReadCommandAsync();
                if (command != null)
                {
                    await handoff.WaitForCheckpointAsync(command, Open);
                    command = await ReadCommandAsync();
                }
            }
            if (transfer && command == "transfer")
            {
                stage = "source handoff";
                var source = await origin.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Guid destination = Guid.NewGuid();
                int claimed = 0;
                long opened = 0;
                long heroId = 0;
                bool Claim(int sessionId, string name)
                {
                    long timestamp = Volatile.Read(ref opened);
                    return timestamp != 0 && sessionId == source.Session && name == source.Name &&
                        System.Diagnostics.Stopwatch.GetElapsedTime(timestamp) < TimeSpan.FromSeconds(15) &&
                        Interlocked.CompareExchange(ref claimed, 1, 0) == 0;
                }
                void Verify(WorldCharacterBootstrap snapshot)
                {
                    if (snapshot.AccountId != accounts[source.Name] || snapshot.CharacterId != heroId ||
                        snapshot.MapId != 20001 || snapshot.MapX != 1 || snapshot.MapY != 0)
                        throw new InvalidOperationException("Destination bootstrap");
                }
                await using var target = new ModernTcpServer(new IPEndPoint(IPAddress.Loopback, 0), true,
                    limit, 64, 65536, TimeSpan.FromSeconds(30), socket =>
                        ModernWorldAdmissionSessions.Create(socket, destination, scope, authority,
                            new LocalPolicy(accounts, Claim, Verify), timing));
                if ((await world.RegisterWorldServerAsync(destination, "127.0.0.1", target.LocalEndPoint.Port,
                    limit, "local401", CancellationToken.None)).Result != Result.Success) throw new InvalidOperationException();
                try
                {
                    var released = await source.Admission.CloseForTransferAsync(destination);
                    if (released.Status != Result.Success || released.AccountId != accounts[source.Name] ||
                        (await source.Admission.CloseForTransferAsync(destination)).Status != Result.Conflict ||
                        WorldMapPresence.For(scope).Read(id, 20001).Occupants.Count != 0)
                        throw new InvalidOperationException("Source ownership");
                    heroId = released.CharacterId;
                    using (var db = Open())
                        if (!db.Character.Any(c => c.CharacterId == heroId && c.AccountId == released.AccountId &&
                            c.MapId == 20001 && c.MapX == 1 && c.MapY == 0)) throw new InvalidOperationException("Transfer SQL");
                    stage = "destination handoff";
                    Volatile.Write(ref opened, System.Diagnostics.Stopwatch.GetTimestamp());
                    Console.WriteLine($"TARGET {target.LocalEndPoint.Port} {heroId}");
                    Console.Out.Flush();
                    command = await Console.In.ReadLineAsync();
                    if (command != "stop" || Volatile.Read(ref claimed) != 1) throw new InvalidOperationException();
                }
                finally
                {
                    try
                    {
                        await target.StopAsync().WaitAsync(TimeSpan.FromSeconds(40));
                        if (target.ActiveConnections != 0 || WorldMapPresence.For(scope).Read(destination, 20001).Occupants.Count != 0)
                            throw new InvalidOperationException("Destination drain");
                    }
                    finally
                    {
                        if (await world.UnregisterWorldServerAsync(destination, CancellationToken.None) != Result.Success)
                            throw new InvalidOperationException("Destination unregister");
                    }
                }
            }
            if (shared)
            {
                stage = "foreign World admission and checkpoint rejection";
                // The live session arrives on the private stdin pipe only.
                if (command?.Split(' ') is not ["verify", var key, var value] ||
                    !long.TryParse(key, out long accountId) || !owned.Contains(accountId) ||
                    !int.TryParse(value, out int session)) throw new InvalidOperationException();
                var other = Guid.ParseExact(File.ReadAllText(Marker($"world-{(channel+1)%3}")), "N");
                if (other == id) throw new InvalidOperationException();
                using var verifier = new NosGm.Authentication.Client.WorldPermitAdmissionClient(options);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var attempt = Guid.NewGuid();
                if (await verifier.AdmitAsync(other, accountId, session, IPAddress.Loopback, attempt, deadline.Token)
                    != Result.Conflict) throw new InvalidOperationException("Duplicate admission");
                using var check = Open();
                var character = check.Character.Single(c => c.AccountId == accountId);
                bool rejected = false;
                bool written = await scope.WorldPositionCheckpoint.SaveAsync(accountId, character.CharacterId,
                    20001, 0, 0, 1, 0, async ct =>
                    {
                        var result = await verifier.PulseAsync(other, accountId, session, attempt, ct);
                        rejected = result == Result.Conflict;
                        return result == Result.Success;
                    }, deadline.Token);
                using var readback = Open();
                if (written || !rejected || !readback.Character.Any(c => c.AccountId == accountId && c.MapX == 0 && c.MapY == 0) ||
                    await verifier.ReleaseAsync(other, accountId, session, attempt, false, deadline.Token) != Result.Conflict)
                    throw new InvalidOperationException("Foreign lease");
                Console.WriteLine("OWNERSHIP_OK");
                Console.Out.Flush();
                command = await Console.In.ReadLineAsync();
            }
            if (measure && command == "begin")
            {
                var beforeIo = FileCounters();
                var initialWaits = Waits();
                long initialDeadlocks = shared ? Deadlocks() : -1;
                WorldTiming.Begin(limit, Environment.GetEnvironmentVariable("NOSGM_LOAD_SECONDS") == "1800");
                var before = Enumerable.Range(0, 3).Select(GC.CollectionCount).ToArray();
                long bytes = GC.GetTotalAllocatedBytes(true);
                Console.WriteLine(pooling ? "MEASURING POOLED" : "MEASURING");
                Console.Out.Flush();
                // A dedicated producer keeps measuring when pool workers are busy.
                // Only one pending callback, joined before trace export.
                using var stopSampler = new ManualResetEvent(false);
                using var done = new AutoResetEvent(false);
                var sampler = new Thread(() =>
                {
                    while (!stopSampler.WaitOne(100))
                    {
                        long queued = WorldTiming.Now();
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            WorldTiming.End(WorldTiming.Stage.WorkerDispatch, queued);
                            done.Set();
                        });
                        done.WaitOne();
                    }
                }) { IsBackground = true };
                sampler.Start();
                try { command = await Console.In.ReadLineAsync(); }
                finally
                {
                    stopSampler.Set();
                    sampler.Join();
                }
                Console.WriteLine($"GC {GC.GetTotalAllocatedBytes(true) - bytes} " +
                    string.Join(" ", Enumerable.Range(0, 3).Select(i => GC.CollectionCount(i) - before[i])));
                var finalWaits = Waits();
                if (shared)
                {
                    long current = Deadlocks();
                    Console.WriteLine($"DEADLOCKS {(initialDeadlocks < 0 || current < initialDeadlocks ? -1 : current - initialDeadlocks)}");
                }
                var afterIo = FileCounters();
                if (beforeIo.Count != afterIo.Count) throw new InvalidOperationException("File set changed");
                foreach (var (fileId, current) in afterIo)
                {
                    var initial = beforeIo[fileId];
                    if (initial.Kind != current.Kind || initial.Drive != current.Drive)
                        throw new InvalidOperationException("File identity changed");
                    Console.WriteLine($"FILEIO {fileId} {current.Kind} {current.Drive} {current.Writes-initial.Writes} {current.Bytes-initial.Bytes} {current.Stall-initial.Stall} {initial.Pages} {current.Pages}");
                }

                Console.WriteLine($"WAITS {finalWaits.Log-initialWaits.Log} {finalWaits.Locks-initialWaits.Locks} {finalWaits.Io-initialWaits.Io}");
            }
            if (command != null && command != "stop") throw new InvalidOperationException();
        }
        finally
        {
            stage = "drain";
            try
            {
                await drain.Value.WaitAsync(TimeSpan.FromSeconds(40));
                if (server.ActiveConnections != 0 || WorldMapPresence.For(scope).Read(id, 20001).Occupants.Count != 0)
                    throw new InvalidOperationException();
                if (measure)
                {
                    using var trace = File.Open(Path.Combine(AppContext.BaseDirectory, "timings.bin"), FileMode.CreateNew, FileAccess.Write);
                    WorldTiming.Export(trace);
                }
                if (wave)
                {
                    // The independent catalog owner checks every row after all three exits.
                    if (admissionSlots.CurrentCount != 2) throw new InvalidOperationException("Unreleased admission slot");
                }
                else
                {
                    using var db = Open();
                    if (sqlLogin)
                    {
                        LocalShop.Verify(db);
                        LocalTrade.Verify(db, catalogView.OwnerId);
                        var stacks = db.ItemInstance.Where(i => i.ItemVNum == LocalRewards.Material).OrderBy(i => i.Slot).ToArray();
                        if (stacks.Length != 2 || stacks.Any(i => i.CharacterId != catalogView.OwnerId || i.Type != InventoryType.Main) ||
                            stacks[0].Slot != 3 || stacks[0].Amount != 20 || stacks[1].Slot != 4 || stacks[1].Amount != 3 ||
                            db.Database.SqlQuery<int>("SELECT Revision FROM dbo.LocalStackVersion").Single() != 6)
                            throw new InvalidOperationException("Private stack conservation");
                        var ring = db.ItemInstance.Single(i => i.ItemVNum == LocalRewards.Ring);
                        if (ring.CharacterId != db.Character.Single(c => c.Name == "LabSecond").CharacterId ||
                            ring.Type != InventoryType.Equipment || ring.Slot != 0 || ring.Amount != 1 ||
                            db.ItemInstance.Any(i => i.ItemVNum == LocalRewards.Potion))
                            throw new InvalidOperationException("Private inventory readback");
                        var winner = db.Character.Single(c => c.Name == "LabHero001");
                        var item = db.ItemInstance.Single(i => i.ItemVNum == LocalRewards.ItemNumber);
                        if (item.CharacterId != winner.CharacterId || item.Type != InventoryType.Main ||
                            item.Slot != 0 || item.Amount != 1 ||
                            db.Character.Any(c => c.CharacterId != winner.CharacterId && (c.Level != 1 || c.LevelXp != 0)) ||
                            db.Database.SqlQuery<int>("SELECT COUNT(*) FROM dbo.LocalReward WHERE Claimed=1").Single() != 1)
                            throw new InvalidOperationException("Private reward isolation");
                        Console.WriteLine($"REWARD {winner.CharacterId} {winner.Level} {winner.LevelXp} {item.ItemVNum}");
                    }
                    foreach (var row in db.Character.ToList().Where(r => owned.Contains(r.AccountId)))
                        Console.WriteLine(sqlLogin
                            ? $"SLOT {row.AccountId} {row.Slot} {row.MapX} {row.MapY}"
                            : $"SAVED {row.AccountId} {row.MapX} {row.MapY}");
                }
            }
            finally
            {
                if (heartbeat?.Lost != true && await world.UnregisterWorldServerAsync(id, CancellationToken.None) != Result.Success)
                    throw new InvalidOperationException();
            }
        }
    }
    finally
    {
        // Followers finish readback and clear pools before the creator drops the catalog.
        if (pooling)
        {
            using var poolKey = new SqlConnection(runtimeSql);
            SqlConnection.ClearPool(poolKey);
        }
        if (!owner)
        {
            if (shared) File.WriteAllText(Marker($"closed-{channel}"), "");
        }
        else
        {
            if (shared)
            {
                await WaitFor("closed-1");
                await WaitFor("closed-2");
                stage = "deadlock count after drain";
                using var monitor = new SqlConnection(new SqlConnectionStringBuilder(builder.ConnectionString)
                    { ApplicationName = "NosGM401Monitor" }.ConnectionString);
                monitor.Open();
                using var cmd = monitor.CreateCommand();
                try
                {
                    // Require a positive control before interpreting a missing event as zero.
                    cmd.CommandText = "SELECT 1";
                    cmd.ExecuteScalar();
                    cmd.CommandText = @"SELECT t.target_data FROM sys.dm_xe_sessions s
                        JOIN sys.dm_xe_session_targets t ON s.address=t.event_session_address
                        WHERE s.name='NosGM401Counts' AND t.target_name='event_counter'
                        AND s.dropped_event_count=0";
                    var events = System.Xml.Linq.XElement.Parse((string)cmd.ExecuteScalar()).Descendants("Event")
                        .ToDictionary(e => (string)e.Attribute("name"), e => (long)e.Attribute("count"));
                    if (events.GetValueOrDefault("sql_batch_starting") < 1)
                        throw new InvalidOperationException("No monitor control");
                    Console.WriteLine($"XEDEADLOCKS {events.GetValueOrDefault("xml_deadlock_report")}");
                }
                finally
                {
                    cmd.CommandText = "DROP EVENT SESSION [NosGM401Counts] ON SERVER";
                    cmd.ExecuteNonQuery();
                }
            }
            model.DeleteDatabase();
        }
    }
    return 0;
}
catch (WorldHeartbeatLostException)
{
    Console.Error.WriteLine("Local World drained after losing its authority heartbeat.");
    return 3;
}
catch (Exception ex)
{
    string code = ex is SqlException sql ? $" SQL number={sql.Number} state={sql.State}" : "";
    Console.Error.WriteLine($"Local World failed during {stage} ({ex.GetType().Name}).{code}");
    return 1;
}
