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
    var options = LocalIdentity.For(ClusterNodeRole.World);
    using var world = new GrpcClusterCommunicationTransport(options);
    using var authority = new ModernWorldPermitAdmission(options);
    // The caller cannot supply a connection string, database name or attach path.
    var builder = new SqlConnectionStringBuilder(
        $@"Data Source=(localdb)\NosGM401_{run:N};Initial Catalog=NosGM401_{Guid.NewGuid():N};" +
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
        schema.Database.Exists()) throw new InvalidOperationException();
    var model = ((IObjectContextAdapter)schema).ObjectContext;
    bool measure = Environment.GetEnvironmentVariable("NOSGM_MEASURE_WORLD") == "1";
    bool pooling = Environment.GetEnvironmentVariable("NOSGM_LAB_SQL_POOLING") != "0";
    string runtimeSql = new SqlConnectionStringBuilder(builder.ConnectionString) { Pooling = pooling }.ConnectionString;
    model.CreateDatabase();
    try
    {
        // Lab A/B switch. Only runtime operations pool; schema creation, fixtures
        // and readback keep the unpooled string so nothing else changes.
        using var fixtures = new RuntimePersistenceScope(Open);
        stage = "isolated fixtures";
        var grid = new byte[4 + 32 * 32];
        grid[0] = grid[2] = 32;
        if (fixtures.Definitions.Maps.Insert(new MapDTO { MapId = 20001, GridMapId = 20001,
            Name = "Private401", Data = grid }) == null) throw new InvalidOperationException();
        var accounts = new Dictionary<string, long>(StringComparer.Ordinal);
        // Channels share one authority, so account names and ids must not collide.
        string channelText = Environment.GetEnvironmentVariable("NOSGM_LAB_CHANNEL");
        int channel = channelText == null ? 0 : int.Parse(channelText);
        if (channel is < 0 or > 2) throw new InvalidOperationException();
        using (var db = Open())
        {
            // Never-used identity on a fresh table: the first row takes this value.
            if (channel > 0)
            {
                // Fixed statements only, on the new private catalog. The shared
                // authority checks character uniqueness across all worlds too.
                db.Database.ExecuteSqlCommand(channel == 1
                    ? "DBCC CHECKIDENT ('dbo.Account', RESEED, 1001); DBCC CHECKIDENT ('dbo.Character', RESEED, 1001);"
                    : "DBCC CHECKIDENT ('dbo.Account', RESEED, 2001); DBCC CHECKIDENT ('dbo.Character', RESEED, 2001);");
            }
            var rows = new List<Account>();
            for (int i = 0; i < limit; i++)
            {
                var account = new Account { Name = $"Lab{run.ToString("N")[..8]}{(channelText == null ? "" : channel.ToString())}{i:D3}",
                    Authority = AuthorityType.User, Language = "en" };
                rows.Add(account);
                db.Account.Add(account);
                db.Character.Add(new Character { Account = account, Name = $"LabHero{channelText}{i:D3}",
                    Slot = 0, State = (byte)CharacterState.Active, MapId = 20001, Level = 1, Hp = 100, Mp = 100 });
            }
            db.SaveChanges();
            foreach (var row in rows) accounts.Add(row.Name, row.AccountId);
        }
        if (measure)
        {
            using var db = Open();
            int sqlPid = db.Database.SqlQuery<int>("SELECT CAST(SERVERPROPERTY('ProcessID') AS int)").Single();
            Console.WriteLine($"SQLPID {sqlPid}");
            foreach (var row in db.Character.ToList())
                Console.WriteLine($"CHAR {row.AccountId} {row.CharacterId}");
        }
        using var scope = new RuntimePersistenceScope(() => new NosGmContext(ReadCommittedConnection.Create(runtimeSql)));
        var id = Guid.NewGuid();
        if (measure) ModernWorldSessionAdmission.EnableLabCheckpointPacing(scope);
        var timing = new WorldAdmissionIngressOptions(2, TimeSpan.FromSeconds(30),
            // Leave room for logins, confirmations and release in the shared replay window.
            TimeSpan.FromMilliseconds(channelText == null ? 1000 : 1750), TimeSpan.FromSeconds(300));
        stage = "loopback registration";
        await using var server = new ModernTcpServer(new IPEndPoint(IPAddress.Loopback, 0), true,
            limit, measure && limit >= 84 ? 128 : 64, 65536, TimeSpan.FromSeconds(30), socket =>
                ModernWorldAdmissionSessions.Create(socket, id, scope, authority, new LocalPolicy(accounts), timing));
        if ((await world.RegisterWorldServerAsync(id, "127.0.0.1", server.LocalEndPoint.Port,
            limit, "local401", CancellationToken.None)).Result != Result.Success) throw new InvalidOperationException();
        try
        {
            stage = "serving";
            foreach (var pair in accounts) Console.WriteLine($"ROW {pair.Key} {pair.Value}");
            Console.WriteLine($"READY {server.LocalEndPoint.Port}");
            Console.Out.Flush();
            // EOF from the supervising process also drains all live connections.
            var command = await Console.In.ReadLineAsync();
            if (measure && command == "begin")
            {
                var beforeIo = FileCounters();
                var initialWaits = Waits();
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
                await server.StopAsync().WaitAsync(TimeSpan.FromSeconds(40));
                if (server.ActiveConnections != 0 || WorldMapPresence.For(scope).Read(id, 20001).Occupants.Count != 0)
                    throw new InvalidOperationException();
                if (measure)
                {
                    using var trace = File.Open(Path.Combine(AppContext.BaseDirectory, "timings.bin"), FileMode.CreateNew, FileAccess.Write);
                    WorldTiming.Export(trace);
                }
                using var db = Open();
                foreach (var row in db.Character.ToList())
                    Console.WriteLine($"SAVED {row.AccountId} {row.MapX} {row.MapY}");
            }
            finally
            {
                if (await world.UnregisterWorldServerAsync(id, CancellationToken.None) != Result.Success)
                    throw new InvalidOperationException();
            }
        }
    }
    finally
    {
        // Only reached after this process successfully created the random catalog.
        if (pooling)
        {
            using var poolKey = new SqlConnection(runtimeSql);
            SqlConnection.ClearPool(poolKey);
        }
        model.DeleteDatabase();
    }
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Local World failed during {stage} ({ex.GetType().Name}).");
    return 1;
}
