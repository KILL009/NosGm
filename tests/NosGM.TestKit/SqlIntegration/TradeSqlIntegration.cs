using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Data.SqlClient;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NosGm.DAL.DAO;
using NosGm.DAL;
using Newtonsoft.Json;
using NosGm.DAL.EF;
using NosGm.DAL.EF.Helpers;
using NosGm.Data;
using NosGm.Data.Enums;
using NosGm.Domain;
using NosGm.Mapper.Mappers;

internal static partial class TradeSqlIntegration
{
    private static string connection;
    private static string database;
    private static readonly string[] Names = { "TestKitA", "TestKitB", "TestKitC", "TestKitD" };
    private static long[] ids;
    private static Guid firstGeneratedSerial;
    private static Guid Id(int value) { return new Guid(value, 0, 0, new byte[8]); }
    private static Guid Op(int value) { return Id(1000 + value); }

    public static int Main(string[] args)
    {
        try
        {
            Guid token;
            if (args.Length != 2 || !Guid.TryParseExact(args[1], "N", out token) ||
                token == Guid.Empty) throw new InvalidOperationException("Expected isolated run token.");
            string suffix = token.ToString("N");
            database = "NosGMTrade_" + suffix;
            var entry = ConfigurationManager.ConnectionStrings["NosGmContext"];
            if (entry == null || entry.ProviderName != "System.Data.SqlClient")
                throw new InvalidOperationException("Missing isolated SQL configuration.");
            var builder = new SqlConnectionStringBuilder(entry.ConnectionString);
            var soakModes = new[] {"soak-5-pooled","soak-5-unpooled","soak-15-pooled","soak-15-unpooled","soak-30-pooled","soak-30-unpooled"};
            bool soak = soakModes.Contains(args[0]);
            bool pooled = soak && args[0].EndsWith("-pooled",StringComparison.Ordinal);
            // Cleanup may use the same isolated pooled config after a soak.
            // All standard modes retain the original unpooled requirement.
            string pipe = Environment.GetEnvironmentVariable("NOSGM_TESTKIT_PRIVATE_SQL_PIPE");
            string volume = Environment.GetEnvironmentVariable("NOSGM_TESTKIT_PRIVATE_SQL_VOLUME_ROOT");
            bool redirected = !string.IsNullOrEmpty(volume);
            bool endpointMatches = redirected
                ? !string.IsNullOrEmpty(pipe) && builder.DataSource == pipe &&
                    System.Text.RegularExpressions.Regex.IsMatch(pipe, @"\Anp:\\\\\.\\pipe\\LOCALDB#[0-9a-fA-F]{8}\\tsql\\query\z",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)
                : string.IsNullOrEmpty(pipe) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NOSGM_TESTKIT_PRIVATE_SQL_PID")) &&
                    builder.DataSource == @"(localdb)\NosGMTestKit_" + suffix;
            if (!endpointMatches ||
                builder.InitialCatalog != database || !builder.IntegratedSecurity ||
                builder.UserID.Length != 0 || builder.Password.Length != 0 ||
                builder.AttachDBFilename.Length != 0 || builder.FailoverPartner.Length != 0 ||
                (builder.Pooling && !(pooled || args[0]=="cleanup")) ||
                (soak && builder.Pooling!=pooled) ||
                (builder.Pooling && (builder.MaxPoolSize!=16 || builder.MinPoolSize!=0 || builder.ConnectTimeout!=30)))
                throw new InvalidOperationException("Refusing non-isolated SQL configuration.");
            connection = builder.ConnectionString;
            if (redirected) VerifyPrivatePipeBeforeWork(builder, suffix, volume);
            // The private fixture previously had no configured production
            // logger, hiding SQL exceptions behind SaveResult.Error.
            log4net.Config.BasicConfigurator.Configure();
            NosGm.Core.Logger.Log = log4net.LogManager.GetLogger("NosGM.TestKit.SQL");

            if (args[0] == "cleanup") { Cleanup(); return 0; }
            Database.SetInitializer<NosGmContext>(null);
            if (args[0] == "run") Run();
            else if (args[0] == "verify") VerifyRecovery();
            else if (args[0] == "advanced") RunAdvanced(args[1]);
            else if (soak) RunMixedEconomySoak(int.Parse(args[0].Split('-')[1]),pooled);
            else if (args[0] == "crash-before" || args[0] == "crash-after") CrashWorker(args[0]);
            else if (args[0] == "channel-a" || args[0] == "channel-b") ChannelWorker(args[0]);
            else if (args[0] == "session-rollover") SessionRolloverWorker();
            else throw new InvalidOperationException("Unknown test mode.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    // Every executable mode, including cleanup and fault-injection workers,
    // independently checks the live engine and exact file ownership before
    // touching any database. The runner never supplies an arbitrary server.
    private static void VerifyPrivatePipeBeforeWork(SqlConnectionStringBuilder builder, string suffix, string volume)
    {
        int expectedPid;
        Check(int.TryParse(Environment.GetEnvironmentVariable("NOSGM_TESTKIT_PRIVATE_SQL_PID"), out expectedPid) &&
            expectedPid > 0, "validated private SQL process ID");
        Check(Path.IsPathRooted(volume) && string.Equals(Path.GetFullPath(volume), Path.GetPathRoot(volume),
            StringComparison.OrdinalIgnoreCase), "validated private volume root");
        string expected = Path.Combine(volume, "Profile-" + suffix, "AppData", "Local",
            "Microsoft", "Microsoft SQL Server Local DB", "Instances", "NosGMTestKit_" + suffix);
        string directory = Environment.GetEnvironmentVariable("NOSGM_TESTKIT_PRIVATE_SQL_DIRECTORY");
        Check(!string.IsNullOrEmpty(directory) && Path.IsPathRooted(directory) &&
            string.Equals(Path.GetFullPath(directory).TrimEnd('\\'), expected, StringComparison.OrdinalIgnoreCase),
            "exact private instance directory");
        string marker = Path.Combine(volume, "NosGM-private-" + suffix + ".marker");
        Check(File.Exists(marker) && (File.GetAttributes(marker) & FileAttributes.ReparsePoint) == 0 &&
            File.ReadAllText(marker).Trim() == suffix, "validated private volume marker");
        Check(Directory.Exists(expected) && (File.GetAttributes(expected) & FileAttributes.ReparsePoint) == 0,
            "ordinary private SQL instance directory");
        var master = new SqlConnectionStringBuilder(builder.ConnectionString) { InitialCatalog = "master", Pooling = false };
        using (var c = new SqlConnection(master.ConnectionString))
        using (var cmd = c.CreateCommand())
        {
            c.Open();
            cmd.CommandTimeout = 5;
            cmd.CommandText = "SELECT CASE WHEN DB_NAME()=N'master' AND SERVERPROPERTY('IsLocalDB')=1 " +
                "AND CONVERT(int,SERVERPROPERTY('ProcessID'))=@pid THEN 1 ELSE 0 END";
            cmd.Parameters.AddWithValue("@pid", expectedPid);
            Equal(1, Convert.ToInt32(cmd.ExecuteScalar()), "private pipe live engine identity");
            cmd.Parameters.Clear();
            cmd.CommandText = "SELECT physical_name FROM sys.master_files WHERE database_id IN (1,2,3,4)";
            int files = 0;
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    string file = Path.GetFullPath(reader.GetString(0));
                    Check(string.Equals(Path.GetDirectoryName(file), expected, StringComparison.OrdinalIgnoreCase) &&
                        File.Exists(file) && (File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0,
                        "private pipe system file identity");
                    files++;
                }
            }
            Check(files >= 8, "private pipe system file count");
            cmd.CommandText = "SELECT type,physical_name FROM sys.master_files WHERE database_id=DB_ID(@name)";
            cmd.Parameters.AddWithValue("@name", database);
            int fixtureFiles = 0;
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    int type = Convert.ToInt32(reader.GetValue(0));
                    string file = Path.GetFullPath(reader.GetString(1));
                    Check((type == 0 || type == 1) && string.Equals(file,
                        Path.Combine(expected, database + (type == 0 ? ".mdf" : "_log.ldf")),
                        StringComparison.OrdinalIgnoreCase) && File.Exists(file) &&
                        (File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0,
                        "private pipe existing fixture file identity");
                    fixtureFiles++;
                }
            }
            Check(fixtureFiles == 0 || fixtureFiles == 2, "private pipe existing fixture file count");
        }
        Pass("private pipe process and physical identity verified before work");
    }

    private static void Check(bool value, string label)
    {
        if (!value) throw new InvalidOperationException("SQL scenario failed: " + label);
    }

    private static void Pass(string label) { Console.WriteLine("[PASS] SQL " + label); }
    private static void Equal<T>(T expected, T actual, string label)
    {
        Check(EqualityComparer<T>.Default.Equals(expected, actual),
            label + " expected=" + expected + " actual=" + actual);
    }

    private static SqlConnection Open()
    {
        var c = new SqlConnection(connection);
        c.Open();
        if (c.Database != database) { c.Dispose(); throw new InvalidOperationException("Wrong database."); }
        return c;
    }

    private static object Scalar(string sql, params SqlParameter[] parameters)
    {
        using (var c = Open())
        using (var cmd = new SqlCommand(sql, c))
        {
            cmd.CommandTimeout = 30;
            cmd.Parameters.AddRange(parameters);
            return cmd.ExecuteScalar();
        }
    }

    private static void Execute(string sql)
    {
        using (var c = Open())
        using (var cmd = new SqlCommand(sql, c)) { cmd.CommandTimeout = 60; cmd.ExecuteNonQuery(); }
    }

    private static void Cleanup()
    {
        // Database and instance names are constructed from the validated run token.
        SqlConnection.ClearAllPools(); // Only this isolated harness process.
        var master = new SqlConnectionStringBuilder(connection) { InitialCatalog = "master", Pooling = false };
        using (var c = new SqlConnection(master.ConnectionString))
        using (var cmd = c.CreateCommand())
        {
            c.Open();
            cmd.CommandTimeout = 30;
            cmd.CommandText = "IF DB_ID(@name) IS NOT NULL BEGIN ALTER DATABASE [" + database +
                "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [" + database + "]; END";
            cmd.Parameters.AddWithValue("@name", database);
            cmd.ExecuteNonQuery();
        }
    }

    private static void CreatePrivateDatabase(NosGmContext context)
    {
        // Use the verified private master directory rather than LocalDB's
        // potentially incompatible default user-profile path. The DDL is
        // still generated by EF from the exact production store model.
        string expected = Environment.GetEnvironmentVariable("NOSGM_TESTKIT_PRIVATE_SQL_DIRECTORY");
        Check(!string.IsNullOrWhiteSpace(expected) && Path.IsPathRooted(expected), "private SQL directory supplied by runner");
        expected = Path.GetFullPath(expected);
        string suffix = database.Substring("NosGMTrade_".Length);
        string privateInstance = "NosGMTestKit_" + suffix;
        string volumeRoot = Environment.GetEnvironmentVariable("NOSGM_TESTKIT_PRIVATE_SQL_VOLUME_ROOT");
        if (string.Equals(expected,Path.GetPathRoot(expected),StringComparison.OrdinalIgnoreCase))
        {
            Check(!string.IsNullOrEmpty(volumeRoot) &&
                string.Equals(expected,Path.GetFullPath(volumeRoot),StringComparison.OrdinalIgnoreCase),
                "private SQL volume root supplied by validated runner");
            string marker = Path.Combine(expected,"NosGM-private-"+suffix+".marker");
            Check(File.Exists(marker) && File.ReadAllText(marker).Trim()==suffix,"private SQL volume token");
        }
        else
        {
            expected = expected.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
            Equal(privateInstance,Path.GetFileName(expected),"private SQL directory name");
        }
        string dataFile = Path.Combine(expected, database + ".mdf");
        string logFile = Path.Combine(expected, database + "_log.ldf");
        var master = new SqlConnectionStringBuilder(connection) { InitialCatalog = "master", Pooling = false };
        using (var c = new SqlConnection(master.ConnectionString))
        using (var cmd = c.CreateCommand())
        {
            c.Open();
            cmd.CommandTimeout = 60;
            cmd.CommandText = "SELECT physical_name FROM sys.master_files WHERE database_id=1 AND file_id=1";
            string actual = Path.GetFullPath(Path.GetDirectoryName(Convert.ToString(cmd.ExecuteScalar())));
            Check(string.Equals(expected,actual,StringComparison.OrdinalIgnoreCase), "SQL master physical directory matches runner");
            cmd.CommandText = "SELECT CASE WHEN DB_NAME()=N'master' AND SERVERPROPERTY('IsLocalDB')=1 AND DB_ID(@name) IS NULL THEN 1 ELSE 0 END";
            cmd.Parameters.AddWithValue("@name",database);
            Equal(1,Convert.ToInt32(cmd.ExecuteScalar()),"fresh private LocalDB database");
            cmd.Parameters.Clear();
            Check(!File.Exists(dataFile) && !File.Exists(logFile), "fresh private data and log files");
            cmd.CommandText = "CREATE DATABASE [" + database + "] ON PRIMARY (NAME=N'" + database +
                "', FILENAME=N'" + dataFile.Replace("'","''") + "') LOG ON (NAME=N'" + database +
                "_log', FILENAME=N'" + logFile.Replace("'","''") + "')";
            cmd.ExecuteNonQuery();
        }
        var ddl = ((IObjectContextAdapter)context).ObjectContext.CreateDatabaseScript();
        Check(!string.IsNullOrWhiteSpace(ddl), "production EF schema DDL");
        foreach (string batch in System.Text.RegularExpressions.Regex.Split(ddl, @"(?im)^[ \t]*GO[ \t]*\r?$"))
            if (!string.IsNullOrWhiteSpace(batch)) Execute(batch);
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT type,physical_name FROM sys.database_files";
            int found = 0;
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    int type = Convert.ToInt32(reader.GetValue(0));
                    Check(type == 0 || type == 1, "expected SQL data/log file type");
                    Check(string.Equals(type == 0 ? dataFile : logFile,
                        Path.GetFullPath(reader.GetString(1)),StringComparison.OrdinalIgnoreCase), "private SQL data/log placement");
                    found++;
                }
            }
            Equal(2,found,"exact private database file count");
        }
        Pass("explicit private SQL data/log placement and production EF DDL");
    }

    private static void Seed()
    {
        using (var ctx = DataAccessHelper.CreateContext())
        {
            // Uses the real EF model, not a hand-built approximation of the item table.
            Check(!ctx.Database.Exists(), "fresh database must not exist");
            // Generate the current production EF store model directly, without
            // discovering production migrations or changing their policy.
            var actual = new SqlConnectionStringBuilder(ctx.Database.Connection.ConnectionString);
            var expected = new SqlConnectionStringBuilder(connection);
            Check(actual.EquivalentTo(expected), "EF connection matches validated private database");
            CreatePrivateDatabase(ctx);
            Check(ctx.Database.Exists(), "isolated EF schema created");
            Execute(File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"WalletRevision.sql")));
            Execute(File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"EconomyLockIndexes.sql")));
            Equal(0, Convert.ToInt32(Scalar("SELECT CASE WHEN OBJECT_ID(N'dbo.TradeOperation', N'U') IS NULL THEN 0 ELSE 1 END")),
                "ledger absent before explicit SQL migration");
            ctx.Map.Add(new Map { MapId = 1, GridMapId = 1, Name = "TestKit", Data = new byte[0] });
            ctx.Item.Add(new Item { VNum = 30000, Name = "TestKit stack",
                Type = (byte)InventoryType.Main, ItemType = (byte)ItemType.Main, IsTradable = true, IsSoldable = true });
            var characters = new List<Character>();
            foreach (var name in Names)
            {
                var account = new Account { Name = name, Language = "en" };
                ctx.Account.Add(account);
                var ch = new Character { Name = name, Account = account, MapId = 1,
                    Level = 1, Hp = 100, Mp = 100, Gold = 1000, GoldBank = 2000 };
                characters.Add(ch);
                ctx.Character.Add(ch);
            }
            ctx.SaveChanges();
            ids = characters.Select(ch => ch.CharacterId).ToArray();
            Check(ids.All(id => id > 0) && ids.Distinct().Count() == 4, "seed character identities");
            foreach (var item in new[] { Row(1,0,0,100), Row(2,1,0,20),
                Row(3,0,1,5), Row(4,0,2,10), Row(5,2,0,50), Row(6,3,0,50) })
            {
                var entity = new ItemInstance();
                Check(ItemInstanceMapper.ToItemInstance(item, entity), "seed mapper");
                ctx.ItemInstance.Add(entity);
            }
            ctx.SaveChanges();
        }
        Pass("production EF schema and synthetic seed");
    }

    private static void ReadIds()
    {
        ids = Names.Select(n => Convert.ToInt64(Scalar(
            "SELECT CharacterId FROM dbo.[Character] WHERE Name=@name", new SqlParameter("@name",n)))).ToArray();
        Check(ids.All(id => id > 0) && ids.Distinct().Count() == 4, "restored identities");
    }

    private static ItemInstanceDTO Row(int key, int owner, short slot, short amount)
    {
        return new ItemInstanceDTO { Id = Id(key), EquipmentSerialId = Id(100 + key),
            CharacterId = ids[owner], ItemVNum = 30000, Type = InventoryType.Main,
            Slot = slot, Amount = amount };
    }

    private static TradeCommitDTO Request(int operation, int a, int b, long ga, long gb,
        long ba, long bb, long gold, long bank, ItemInstanceDTO[] before, ItemInstanceDTO[] after)
    {
        var r = new TradeCommitDTO { OperationId = Op(operation), FirstCharacterId = ids[a],
            SecondCharacterId = ids[b], FirstGoldBefore = ga, SecondGoldBefore = gb,
            FirstGoldAfter = ga - gold, SecondGoldAfter = gb + gold,
            FirstGoldBankBefore = ba, SecondGoldBankBefore = bb,
            FirstGoldBankAfter = ba - bank, SecondGoldBankAfter = bb + bank };
        r.BeforeItems.AddRange(before);
        r.AfterItems.AddRange(after);
        return r;
    }

    private static TradeCommitDTO First()
    {
        var created = Row(7,1,2,10);
        created.EquipmentSerialId = Guid.Empty;
        return Request(1,0,1,1000,1000,2000,2000,150,80,
            new[] {Row(1,0,0,100),Row(2,1,0,20),Row(3,0,1,5),Row(4,0,2,10)},
            new[] {Row(1,0,0,70),Row(2,1,0,50),Row(3,1,1,5),created});
    }

    private static TradeCommitDTO Second()
    {
        var created = Row(8,0,2,10);
        created.EquipmentSerialId = Guid.Empty;
        var prior = Row(7,1,2,10);
        prior.EquipmentSerialId = firstGeneratedSerial;
        return Request(2,0,1,850,1150,1920,2080,50,20,
            new[] {Row(1,0,0,70),Row(2,1,0,50),prior},
            new[] {Row(1,0,0,60),Row(2,1,0,60),created});
    }

    private static TradeCommitDTO Third()
    {
        return Request(3,0,1,800,1200,1900,2100,10,10,
            new[] {Row(1,0,0,60),Row(2,1,0,60)},
            new[] {Row(1,0,0,55),Row(2,1,0,65)});
    }

    private static TradeCommitDTO Fourth()
    {
        return Request(4,2,3,1000,1000,2000,2000,100,50,
            new[] {Row(5,2,0,50),Row(6,3,0,50)},
            new[] {Row(5,2,0,40),Row(6,3,0,60)});
    }

    private static TradeCommitResult Commit(TradeCommitDTO r) { return new TradeCommitDAO().Commit(r); }

    private static int CountLedger(int operation)
    {
        return Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.TradeOperation WHERE OperationId=@id",
            new SqlParameter("@id", Op(operation))));
    }

    private static Guid Serial(int key)
    {
        return (Guid)Scalar("SELECT EquipmentSerialId FROM dbo.ItemInstance WHERE Id=@id",
            new SqlParameter("@id", Id(key)));
    }

    private static void Wallet(int owner, long gold, long bank)
    {
        using (var c = Open())
        using (var cmd = new SqlCommand("SELECT Gold,GoldBank FROM dbo.[Character] WHERE CharacterId=@id", c))
        {
            cmd.Parameters.AddWithValue("@id", ids[owner]);
            using (var reader = cmd.ExecuteReader())
            {
                Check(reader.Read(), "wallet exists");
                Equal(gold, reader.GetInt64(0), "gold owner " + owner);
                Equal(bank, reader.GetInt64(1), "bank owner " + owner);
                Check(!reader.Read(), "unique wallet");
            }
        }
    }

    private static void Items(params ItemInstanceDTO[] expected)
    {
        using (var c = Open())
        using (var cmd = new SqlCommand("SELECT Id,CharacterId,Slot,Amount,ItemVNum,Type,EquipmentSerialId FROM dbo.ItemInstance", c))
        using (var reader = cmd.ExecuteReader())
        {
            var remaining = expected.ToDictionary(r => r.Id);
            while (reader.Read())
            {
                ItemInstanceDTO row;
                Check(remaining.TryGetValue(reader.GetGuid(0), out row), "no unexpected/duplicate item");
                Equal(row.CharacterId, reader.GetInt64(1), "persisted owner");
                Equal(row.Slot, reader.GetInt16(2), "persisted slot");
                Equal((int)row.Amount, reader.GetInt32(3), "persisted amount");
                Equal(row.ItemVNum, reader.GetInt16(4), "persisted template");
                Equal((byte)row.Type, reader.GetByte(5), "persisted type");
                Check(!reader.IsDBNull(6) && reader.GetGuid(6) != Guid.Empty, "persisted serial");
                remaining.Remove(row.Id);
            }
            Equal(0, remaining.Count, "all expected rows persisted");
        }
        Equal(235L, Convert.ToInt64(Scalar("SELECT SUM(CONVERT(bigint,Amount)) FROM dbo.ItemInstance")), "quantity conservation");
        Equal(4000L, Convert.ToInt64(Scalar("SELECT SUM(Gold) FROM dbo.[Character]")), "gold conservation");
        Equal(8000L, Convert.ToInt64(Scalar("SELECT SUM(GoldBank) FROM dbo.[Character]")), "bank conservation");
    }

    private static void FirstState()
    {
        Wallet(0,850,1920); Wallet(1,1150,2080); Wallet(2,1000,2000); Wallet(3,1000,2000);
        Items(Row(1,0,0,70),Row(2,1,0,50),Row(3,1,1,5),Row(7,1,2,10),Row(5,2,0,50),Row(6,3,0,50));
        Equal(1, CountLedger(1), "first ledger");
        Equal(0, CountLedger(2), "no second ledger");
    }

    private static void SecondState()
    {
        Wallet(0,800,1900); Wallet(1,1200,2100); Wallet(2,1000,2000); Wallet(3,1000,2000);
        Items(Row(1,0,0,60),Row(2,1,0,60),Row(3,1,1,5),Row(8,0,2,10),Row(5,2,0,50),Row(6,3,0,50));
        Equal(1, CountLedger(2), "single second ledger");
    }

    private static void FinalState()
    {
        Wallet(0,790,1890); Wallet(1,1210,2110); Wallet(2,900,1950); Wallet(3,1100,2050);
        Items(Row(1,0,0,55),Row(2,1,0,65),Row(3,1,1,5),Row(8,0,2,10),Row(5,2,0,40),Row(6,3,0,60));
        for (int i = 1; i <= 4; ++i) Equal(1, CountLedger(i), "operation ledger " + i);
        Equal(4, Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.TradeOperation")), "exact ledger count");
        Equal(5, Convert.ToInt32(Scalar("SELECT AffectedItemCount FROM dbo.TradeOperation WHERE OperationId=@id",
            new SqlParameter("@id",Op(1)))), "insert/update/delete ledger cardinality");
    }

    private static TradeCommitResult[] Race(params Func<TradeCommitResult>[] actions)
    {
        using (var ready = new CountdownEvent(actions.Length))
        using (var go = new ManualResetEventSlim(false))
        {
            var tasks = actions.Select(action => Task.Factory.StartNew(() =>
            {
                ready.Signal();
                if (!go.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException("race gate");
                return action();
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
            bool allReady = ready.Wait(TimeSpan.FromSeconds(30));
            go.Set();
            Check(allReady, "workers ready");
            Check(Task.WaitAll(tasks, TimeSpan.FromSeconds(90)), "workers complete");
            return tasks.Select(t => t.Result).ToArray();
        }
    }

    private static TradeCommitResult Retry(Func<TradeCommitDTO> create)
    {
        for (int i=0;i<3;i++)
        {
            var result = Commit(create());
            if (result != TradeCommitResult.Error) return result;
            Thread.Sleep(100 * (i+1));
        }
        return TradeCommitResult.Error;
    }

    private static void Run()
    {
        Seed();
        Equal(TradeCommitResult.MissingSchema, Commit(First()), "missing migration fails closed");
        Wallet(0,1000,2000); Wallet(1,1000,2000);
        Items(Row(1,0,0,100),Row(2,1,0,20),Row(3,0,1,5),Row(4,0,2,10),Row(5,2,0,50),Row(6,3,0,50));
        Pass("missing schema does not mutate state");
        var migration = File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TradeOperation.sql"));
        Execute(migration);
        Execute(migration); // The original migration must be safe to reapply.
        Equal(0, Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.TradeOperation")), "fresh ledger after migration and reapply");
        Equal(TradeCommitResult.Success, Commit(First()), "real commit");
        FirstState();
        var serial = Serial(7);
        firstGeneratedSerial = serial;
        Equal(TradeCommitResult.AlreadyCommitted, Commit(First()), "same operation retry");
        FirstState();
        Equal(serial, Serial(7), "retry does not regenerate serial");
        Pass("atomic insert/update/delete, wallet persistence and idempotent retry");

        // Existing production ownership guard must reject a third-party item.
        var conflict = Request(99,0,1,850,1150,1920,2080,0,0,
            new[] {Row(5,2,0,50)}, new[] {Row(5,1,3,50)});
        Equal(TradeCommitResult.Conflict, Commit(conflict), "foreign owner rejected");
        FirstState();
        Equal(0, CountLedger(99), "no conflict ledger");
        Pass("ownership conflict rolls back");

        // SaveChanges has executed before the DAO inserts the ledger row.
        // The database itself raises the fault; no production code test switch.
        Execute("CREATE TRIGGER dbo.TestKitLedgerFault ON dbo.TradeOperation AFTER INSERT AS BEGIN SET NOCOUNT ON; THROW 51001, 'TestKit forced ledger failure', 1; END");
        try
        {
            Equal(TradeCommitResult.Error, Commit(Second()), "forced SQL write failure");
            FirstState();
            Equal(serial, Serial(7), "rollback restores deleted row identity");
            Pass("real SQL rollback after item and wallet writes");
        }
        finally { Execute("DROP TRIGGER dbo.TestKitLedgerFault"); }

        var outcomes = Race(Enumerable.Range(0,8)
            .Select(i => new Func<TradeCommitResult>(() => Commit(Second()))).ToArray());
        Equal(1, outcomes.Count(x => x == TradeCommitResult.Success), "one concurrent commit");
        Equal(7, outcomes.Count(x => x == TradeCommitResult.AlreadyCommitted), "seven duplicate retries");
        SecondState();
        Pass("8 independent DAO calls, one operation ID, one durable result");

        var disjoint = Race(() => Retry(Third), () => Retry(Fourth));
        Check(disjoint.All(x => x == TradeCommitResult.Success || x == TradeCommitResult.AlreadyCommitted),
            "independent exchanges succeed after bounded retries");
        FinalState();
        File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"serial.txt"), Serial(8).ToString("D"));
        Pass("concurrent disjoint exchanges and final conserved state");
    }

    private static void VerifyRecovery()
    {
        ReadIds();
        FinalState();
        Equal(Guid.Parse(File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"serial.txt"))),
            Serial(8), "serial recovered after restart");
        Equal(TradeCommitResult.AlreadyCommitted, Commit(Second()), "old retry after restart");
        FinalState();
        Pass("durability after LocalDB stop/start and fresh process; old operation remains idempotent");
    }

    // Phase 6C: use independent fresh synthetic fixtures so one failed
    // invariant does not mask the other tests. Only the already validated
    // per-run database can be reset. The 6B run and restart checks precede this.
    private static void FreshFixture()
    {
        Cleanup();
        Seed();
        Execute(File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TradeOperation.sql")));
        InitialState();
    }

    private static void InitialState()
    {
        for (int i = 0; i < 4; ++i) Wallet(i, 1000, 2000);
        Items(Row(1,0,0,100),Row(2,1,0,20),Row(3,0,1,5),Row(4,0,2,10),Row(5,2,0,50),Row(6,3,0,50));
        Equal(0, Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.TradeOperation")), "empty ledger");
    }

    private static TradeCommitDTO Competing(int operation, int recipient, short transfer, int newKey)
    {
        var created = Row(newKey,recipient,3,transfer);
        created.EquipmentSerialId = Guid.Empty;
        return Request(operation,0,recipient,1000,1000,2000,2000,100,50,
            new[] {Row(1,0,0,100)}, new[] {Row(1,0,0,(short)(100-transfer)),created});
    }

    private static void CompetingInventory()
    {
        // Both requests claim the same original stack and wallet; recipients
        // and operation IDs differ. Together the requested quantity exceeds 100.
        Func<TradeCommitDTO> left = () => Competing(10,1,60,10);
        Func<TradeCommitDTO> right = () => Competing(11,2,70,11);
        var results = Race(() => Retry(left), () => Retry(right));
        Console.WriteLine("[SQL advanced] competing outcomes: " + string.Join(", ", results));
        int l = CountLedger(10), r = CountLedger(11);
        Console.WriteLine("[SQL advanced] competing ledger counts: " + l + "," + r);
        Equal(1, l+r, "exactly one overlapping snapshot may commit");
        int winner = l == 1 ? 0 : 1;
        Equal(TradeCommitResult.Success, results[winner], "winning trade");
        Equal(TradeCommitResult.Conflict, results[1-winner], "stale conflicting trade");
        // A retry after the winner commits must also reject the stale snapshot.
        Equal(TradeCommitResult.Conflict, Commit(winner == 0 ? right() : left()), "stale retry");
        int recipient = winner == 0 ? 1 : 2;
        short transfer = winner == 0 ? (short)60 : (short)70;
        int newKey = winner == 0 ? 10 : 11;
        Wallet(0,900,1950);
        for (int i=1;i<4;i++) Wallet(i,i==recipient?1100:1000,i==recipient?2050:2000);
        Items(Row(1,0,0,(short)(100-transfer)),Row(2,1,0,20),Row(3,0,1,5),Row(4,0,2,10),
            Row(5,2,0,50),Row(6,3,0,50),Row(newKey,recipient,3,transfer));
        Equal(1, Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.TradeOperation")), "one durable operation");
    }

    private static void CheckCharacterSave(bool concurrent)
    {
        var dao = new CharacterDAO();
        var control = dao.LoadById(ids[0]);
        Check(control != null, "load character for fresh-save control");
        control.Hp = 98;
        Equal(SaveResult.Updated, dao.InsertOrUpdateAsync(control).GetAwaiter().GetResult(), "fresh character save succeeds");
        Equal(98, Convert.ToInt32(Scalar("SELECT Hp FROM dbo.[Character] WHERE CharacterId=@id",
            new SqlParameter("@id",ids[0]))), "fresh HP persists");
        InitialState();
        var snapshot = dao.LoadById(ids[0]);
        Check(snapshot != null, "load pre-trade character snapshot");
        snapshot.Hp = 99;
        SaveResult save = SaveResult.Error;
        TradeCommitResult trade;
        if (concurrent)
        {
            var results = Race(() => Retry(First), () =>
            {
                save = dao.InsertOrUpdateAsync(snapshot).GetAwaiter().GetResult();
                return save == SaveResult.Updated ? TradeCommitResult.Success : TradeCommitResult.Error;
            });
            trade = results[0];
        }
        else
        {
            // Deterministic interleaving: read old character, commit trade,
            // then save old character through the production DAO.
            trade = Commit(First());
            save = dao.InsertOrUpdateAsync(snapshot).GetAwaiter().GetResult();
        }
        Console.WriteLine("[SQL advanced] character save=" + save + ", trade=" + trade);
        Equal(TradeCommitResult.Success, trade, "trade committed during character-save scenario");
        // Either reject a stale save or merge only unrelated character fields.
        // An accepted save must persist HP but must not restore old wallets.
        Check(save == SaveResult.Updated || save == SaveResult.Error, "recognized save outcome");
        if (save == SaveResult.Updated)
            Equal(99, Convert.ToInt32(Scalar("SELECT Hp FROM dbo.[Character] WHERE CharacterId=@id",
                new SqlParameter("@id", ids[0]))), "unrelated HP update");
        else
            Equal(98, Convert.ToInt32(Scalar("SELECT Hp FROM dbo.[Character] WHERE CharacterId=@id",
                new SqlParameter("@id",ids[0]))), "rejected save has no partial HP write");
        FirstState();
        Equal(1, Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.TradeOperation")), "trade ledger retained after save");
    }

    private static string CrashMarker()
    {
        return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "crash-after.marker");
    }

    private static void CrashWorker(string mode)
    {
        ReadIds();
        Equal(TradeCommitResult.Success, Commit(First()), "worker trade commit");
        if (mode == "crash-before")
            throw new InvalidOperationException("Worker unexpectedly completed before forced termination.");
        File.WriteAllText(CrashMarker(), "committed");
        // Remain alive for the parent to terminate after durable commit but
        // before this worker returns an acknowledgement to its caller.
        Thread.Sleep(TimeSpan.FromSeconds(60));
        throw new TimeoutException("Expected parent to terminate worker.");
    }

    private static void KillWorker(string mode, string token, Func<bool> ready)
    {
        var start = new ProcessStartInfo(typeof(TradeSqlIntegration).Assembly.Location, mode + " " + token)
        {
            UseShellExecute = false,
            WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
        };
        using (var worker = Process.Start(start))
        {
            Check(worker != null, "worker started");
            try
            {
                var deadline = Stopwatch.StartNew();
                while (!ready())
                {
                    Check(!worker.HasExited, "worker exited before crash checkpoint");
                    Check(deadline.Elapsed < TimeSpan.FromSeconds(30), "crash checkpoint timeout");
                    Thread.Sleep(100);
                }
                Check(!worker.HasExited, "worker alive at crash checkpoint");
                worker.Kill();
                Check(worker.WaitForExit(10000), "terminated worker exited");
                Check(worker.ExitCode != 0, "forced worker did not exit successfully");
                Pass("forcibly terminated private test worker: " + mode);
            }
            finally
            {
                if (!worker.HasExited)
                {
                    worker.Kill();
                    Check(worker.WaitForExit(10000), "worker cleanup");
                }
            }
        }
    }

    private static void CrashBeforeCommit(string token)
    {
        // The DAO writes items and wallets before inserting the ledger. The
        // trigger holds an application lock inside that same SQL transaction;
        // an independent connection can observe it without reading dirty data.
        Execute(@"CREATE TRIGGER dbo.TestKitCrashGate ON dbo.TradeOperation AFTER INSERT AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @result int;
    EXEC @result = sys.sp_getapplock @Resource=N'NosGM.TestKit.CrashGate',
        @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=0;
    IF @result < 0 THROW 51002, 'TestKit crash gate failed', 1;
    WAITFOR DELAY '00:00:25';
END");
        try
        {
            KillWorker("crash-before",token,() =>
                Convert.ToInt32(Scalar("SELECT APPLOCK_TEST('public','NosGM.TestKit.CrashGate','Shared','Session')")) == 0);
        }
        finally { Execute("DROP TRIGGER dbo.TestKitCrashGate"); }
        InitialState();
        Equal(TradeCommitResult.Success, Commit(First()), "retry after uncommitted process death");
        FirstState();
        Equal(TradeCommitResult.AlreadyCommitted, Commit(First()), "retry remains idempotent");
        FirstState();
    }

    private static void CrashAfterCommit(string token)
    {
        var marker = CrashMarker();
        if (File.Exists(marker)) File.Delete(marker);
        try
        {
            KillWorker("crash-after",token,() => File.Exists(marker) && File.ReadAllText(marker) == "committed");
            FirstState();
            var serial = Serial(7);
            Equal(TradeCommitResult.AlreadyCommitted, Commit(First()), "retry after lost acknowledgement");
            FirstState();
            Equal(serial, Serial(7), "durable generated serial after worker death");
        }
        finally { if (File.Exists(marker)) File.Delete(marker); }
    }

    private static void InvalidTradeSnapshots()
    {
        var amount = First();
        amount.BeforeItems[0].Amount--;
        Equal(TradeCommitResult.Conflict, Commit(amount), "changed source quantity rejected");
        InitialState();
        var serial = First();
        serial.BeforeItems[0].EquipmentSerialId = Id(999);
        Equal(TradeCommitResult.Conflict, Commit(serial), "changed source serial rejected");
        InitialState();
        var balance = First();
        balance.FirstGoldBefore--;
        Equal(TradeCommitResult.Conflict, Commit(balance), "stale wallet rejected");
        InitialState();
        var inflated = First();
        inflated.AfterItems[0].Amount++;
        Equal(TradeCommitResult.Conflict, Commit(inflated), "inflated inventory rejected");
        InitialState();
        var duplicate = First();
        duplicate.AfterItems.Add(duplicate.AfterItems[0]);
        Equal(TradeCommitResult.Conflict, Commit(duplicate), "duplicate row rejected");
        InitialState();
        Equal(TradeCommitResult.Success, Commit(First()), "valid trade still commits");
        FirstState();
    }

    private static void LegitimateWalletSaves()
    {
        var dao = new CharacterDAO();
        var fresh = dao.LoadById(ids[0]);
        Check(fresh != null, "fresh wallet DTO");
        fresh.Gold += 125;
        fresh.GoldBank -= 100;
        Equal(SaveResult.Updated, dao.InsertOrUpdateAsync(fresh).GetAwaiter().GetResult(), "legitimate gain and bank withdrawal");
        Wallet(0,1125,1900);
        fresh.Gold -= 50;
        fresh.GoldBank += 50;
        Equal(SaveResult.Updated, dao.InsertOrUpdate(fresh).GetAwaiter().GetResult(), "legitimate subsequent deposit");
        Wallet(0,1075,1950);
        var stale = dao.LoadById(ids[0]);
        Check(stale != null, "stale wallet DTO");
        fresh.Gold += 20;
        Equal(SaveResult.Updated, dao.InsertOrUpdateAsync(fresh).GetAwaiter().GetResult(), "new wallet write");
        stale.Gold += 500;
        Equal(SaveResult.Error, dao.InsertOrUpdate(stale).GetAwaiter().GetResult(), "stale modified wallet rejected");
        Wallet(0,1095,1950);
    }


    private static void CompatibilityPendingChanges()
    {
        var pending = Request(24,0,1,1125,1000,2000,2000,25,0,
            new[] {Row(1,0,0,110),Row(2,1,0,20)},
            new[] {Row(1,0,0,100),Row(2,1,0,30)});
        // An arbitrary unpersisted request is NOT authority to mint currency or
        // items. Verify fail-closed, then exercise legitimate persistence on a
        // fresh single-writer fixture before retrying the exact same request.
        Equal(TradeCommitResult.Conflict, Commit(pending), "unpersisted trade fails closed");
        InitialState();
        var characters = new CharacterDAO();
        var owner = characters.LoadById(ids[0]);
        Check(owner != null, "fresh owner for legitimate reward");
        owner.Gold += 125;
        Equal(SaveResult.Updated, characters.InsertOrUpdateAsync(owner).GetAwaiter().GetResult(), "persist legitimate reward");
        var itemDao = new ItemInstanceDAO();
        var stack = itemDao.LoadById(Id(1));
        Check(stack != null, "fresh stack for legitimate reward");
        stack.Amount += 10;
        Equal(SaveResult.Updated, itemDao.InsertOrUpdateFromListAsync(new[] {stack}).GetAwaiter().GetResult(), "persist legitimate stack gain");
        Equal(TradeCommitResult.Success, Commit(pending), "trade succeeds after fresh checkpoint");
        Wallet(0,1100,2000); Wallet(1,1025,2000);
        Equal(100, Convert.ToInt32(Scalar("SELECT Amount FROM dbo.ItemInstance WHERE Id=@id", new SqlParameter("@id",Id(1)))), "source after checkpoint trade");
        Equal(30, Convert.ToInt32(Scalar("SELECT Amount FROM dbo.ItemInstance WHERE Id=@id", new SqlParameter("@id",Id(2)))), "destination after checkpoint trade");
        Equal(245L, Convert.ToInt64(Scalar("SELECT SUM(CONVERT(bigint,Amount)) FROM dbo.ItemInstance")), "legitimate reward plus conserved trade");
        Equal(4125L, Convert.ToInt64(Scalar("SELECT SUM(Gold) FROM dbo.[Character]")), "legitimate gold plus conserved trade");
        Equal(1, CountLedger(24), "single checkpoint trade");
    }

    private static void PeriodicStaleInventorySave()
    {
        var characters = new CharacterDAO();
        var items = new ItemInstanceDAO();
        // Capture the same detached character and item snapshots that periodic
        // save uses. A zero-currency trade avoids masking the inventory bug
        // behind the already tested wallet check.
        var oldCharacter = characters.LoadById(ids[0]);
        var oldInventory = items.LoadByCharacterId(ids[0]).ToList();
        Check(oldCharacter != null && oldInventory.Count == 3, "pretrade save snapshots");
        var trade = Request(25,0,1,1000,1000,2000,2000,0,0,
            new[] {Row(1,0,0,100),Row(2,1,0,20),Row(3,0,1,5)},
            new[] {Row(1,0,0,90),Row(2,1,0,30),Row(3,1,1,5)});
        Equal(TradeCommitResult.Success, Commit(trade), "trade commits during detached save window");
        var characterResult = characters.InsertOrUpdateAsync(oldCharacter).GetAwaiter().GetResult();
        if (characterResult == SaveResult.Updated)
        {
            // Same bulk DAO invoked by CharacterSaveEventHandler. No SQL
            // mutation or mock is used to manufacture this stale write.
            var result = items.InsertOrUpdateFromListAsync(oldInventory).GetAwaiter().GetResult();
            Console.WriteLine("[SQL compatibility] stale periodic inventory result=" + result);
        }
        Items(Row(1,0,0,90),Row(2,1,0,30),Row(3,1,1,5),Row(4,0,2,10),Row(5,2,0,50),Row(6,3,0,50));
        Equal(1, CountLedger(25), "trade ledger retained after stale periodic save");
    }

    private static BazaarListingDTO Listing(int op, int sourceId, short beforeAmount, short listedAmount, long beforeGold, int newId)
    {
        var before = Row(sourceId,0,0,beforeAmount);
        var remaining = Row(sourceId,0,0,(short)(beforeAmount-listedAmount));
        var listed = Row(newId,0,0,listedAmount);
        listed.Type = InventoryType.Bazaar;
        return new BazaarListingDTO {
            OperationId = Op(op),
            SellerAccountId = Convert.ToInt64(Scalar("SELECT AccountId FROM dbo.[Character] WHERE CharacterId=@id", new SqlParameter("@id",ids[0]))),
            SellerCharacterId = ids[0],
            GoldBefore = beforeGold,
            GoldAfter = beforeGold,
            MaximumGold = 1000000000,
            SourceBefore = before,
            SourceAfter = remaining,
            BazaarItemAfter = listed,
            Listing = new BazaarItemDTO { Price = 100, Amount = listedAmount, Duration = 24,
                ItemInstanceId = listed.Id, SellerId = ids[0], RegistrationIP = "127.0.0.1", CurrentIp = "127.0.0.1" }
        };
    }

    private static BazaarListingResult SerializedListing(BazaarListingDTO plan)
    {
        // Use the real JSON serializer and service called by the remote command
        // handler. This is a transport DTO round trip, not a live HTTP host.
        var copy = JsonConvert.DeserializeObject<BazaarListingDTO>(JsonConvert.SerializeObject(plan));
        return BazaarListingService.Instance.Commit(copy);
    }

    private static void BazaarCompatibility()
    {
        Execute(File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BazaarListingOperation.sql")));
        Equal(BazaarListingResult.StateChanged, SerializedListing(Listing(30,1,100,10,1200,30)), "remote stale gold rejected");
        Equal(BazaarListingResult.StateChanged, SerializedListing(Listing(31,99,100,10,1000,31)), "remote missing source rejected");
        Equal(BazaarListingResult.StateChanged, SerializedListing(Listing(32,1,110,10,1000,32)), "remote stale quantity rejected");
        InitialState();
        Equal(0, Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.BazaarListingOperation")), "no rejected listing ledger");
        Equal(0, Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.BazaarItem")), "no rejected listing");
        var originalSerial = Serial(1);
        Equal(BazaarListingResult.Success, SerializedListing(Listing(33,1,100,10,1000,33)), "legitimate durable listing");
        Equal(originalSerial, Serial(1), "remote stack retains durable serial");
        Equal(BazaarListingResult.AlreadyCommitted, SerializedListing(Listing(33,1,100,10,1000,33)), "remote retry idempotent");
        Equal(BazaarListingResult.StateChanged, SerializedListing(Listing(34,1,100,10,500,34)), "distinct remote operation with stale source");
        Wallet(0,500,2000);
        Equal(90, Convert.ToInt32(Scalar("SELECT Amount FROM dbo.ItemInstance WHERE Id=@id", new SqlParameter("@id",Id(1)))), "listing source amount");
        Equal(10, Convert.ToInt32(Scalar("SELECT Amount FROM dbo.ItemInstance WHERE Id=@id AND Type=@type", new SqlParameter("@id",Id(33)),new SqlParameter("@type",(byte)InventoryType.Bazaar))), "listing durable destination");
        Equal(235L, Convert.ToInt64(Scalar("SELECT SUM(CONVERT(bigint,Amount)) FROM dbo.ItemInstance")), "listing conserves items");
        Equal(1, Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.BazaarListingOperation")), "one listing operation");
        Equal(1, Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.BazaarItem")), "one listing row");
    }

    private static string ChannelMarker(string name)
    {
        return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "channel-" + name + ".marker");
    }

    private static void ChannelWorker(string mode)
    {
        ReadIds();
        bool first = mode == "channel-a";
        File.WriteAllText(ChannelMarker(mode + "-ready"), "ready");
        var timer = Stopwatch.StartNew();
        while (!File.Exists(ChannelMarker("go")))
        {
            Check(timer.Elapsed < TimeSpan.FromSeconds(30), "cross-process start gate timeout");
            Thread.Sleep(50);
        }
        var result = Retry(() => first ? Competing(40,1,60,40) : Competing(41,2,70,41));
        Check(result == TradeCommitResult.Success || result == TradeCommitResult.Conflict, "cross-process recognized result " + result);
        File.WriteAllText(ChannelMarker(mode + "-result"), result.ToString());
    }

    private static void CrossProcessTrade(string token)
    {
        var names = new[] {"channel-a","channel-b"};
        var markers = names.SelectMany(name => new[] {ChannelMarker(name+"-ready"),ChannelMarker(name+"-result")})
            .Concat(new[] {ChannelMarker("go")}).ToArray();
        foreach (var marker in markers) if (File.Exists(marker)) File.Delete(marker);
        var children = new List<Process>();
        try
        {
            foreach (var name in names)
            {
                var child = Process.Start(new ProcessStartInfo(typeof(TradeSqlIntegration).Assembly.Location, name+" "+token) {
                    UseShellExecute = false, WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
                });
                Check(child != null, "channel worker started");
                children.Add(child);
            }
            var timer = Stopwatch.StartNew();
            while (!names.All(name => File.Exists(ChannelMarker(name+"-ready"))))
            {
                Check(children.All(child => !child.HasExited), "channel worker alive at gate");
                Check(timer.Elapsed < TimeSpan.FromSeconds(30), "channel workers ready timeout");
                Thread.Sleep(50);
            }
            File.WriteAllText(ChannelMarker("go"), "go");
            foreach (var child in children)
            {
                Check(child.WaitForExit(90000), "channel worker bounded completion");
                Equal(0, child.ExitCode, "channel worker success");
            }
            var results = names.Select(name => File.ReadAllText(ChannelMarker(name+"-result"))).ToArray();
            Equal(1, results.Count(result => result == "Success"), "one cross-process winner");
            Equal(1, results.Count(result => result == "Conflict"), "one cross-process conflict");
            int left = CountLedger(40), right = CountLedger(41);
            Equal(1,left+right,"one cross-process durable ledger");
            int recipient = left == 1 ? 1 : 2;
            short transfer = left == 1 ? (short)60 : (short)70;
            Wallet(0,900,1950);
            for (int i=1;i<4;i++) Wallet(i,i==recipient?1100:1000,i==recipient?2050:2000);
            Items(Row(1,0,0,(short)(100-transfer)),Row(2,1,0,20),Row(3,0,1,5),Row(4,0,2,10),
                Row(5,2,0,50),Row(6,3,0,50),Row(left==1?40:41,recipient,3,transfer));
        }
        finally
        {
            foreach (var child in children)
            {
                try { if (!child.HasExited) { child.Kill(); Check(child.WaitForExit(10000),"channel worker cleanup"); } }
                finally { child.Dispose(); }
            }
            foreach (var marker in markers) if (File.Exists(marker)) File.Delete(marker);
        }
    }


    private static int Quantity(int key)
    {
        return Convert.ToInt32(Scalar("SELECT Amount FROM dbo.ItemInstance WHERE Id=@id",new SqlParameter("@id",Id(key))));
    }

    private static void AtomicCheckpointRegression()
    {
        var characters = new CharacterDAO();
        var itemDao = new ItemInstanceDAO();
        var owner = characters.LoadById(ids[0]);
        var stale = itemDao.LoadById(Id(1));
        var deleted = itemDao.LoadById(Id(4));
        Check(owner != null && stale != null && deleted != null, "checkpoint snapshots loaded");
        Check(!string.IsNullOrEmpty(stale.PersistedVersion), "loaded durable token");
        var changed = itemDao.LoadById(Id(1));
        changed.Amount += 10;
        owner.Gold += 125;
        Equal(SaveResult.Updated, characters.SaveEconomyAsync(owner,new[] {changed},new[] {deleted}).GetAwaiter().GetResult(),
            "atomic legitimate reward and removal");
        Wallet(0,1125,2000);
        Equal(110,Quantity(1),"checkpoint new stack");
        Equal(0,Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.ItemInstance WHERE Id=@id",new SqlParameter("@id",Id(4)))),"explicit deletion");
        Check(changed.PersistedVersion != stale.PersistedVersion,"new durable token");

        var fresh = characters.LoadById(ids[0]);
        fresh.Gold += 50;
        var unrelated = itemDao.LoadById(Id(3));
        unrelated.Amount++;
        Equal(SaveResult.Error, characters.SaveEconomyAsync(fresh,new[] {unrelated,stale},new ItemInstanceDTO[0]).GetAwaiter().GetResult(),
            "stale row rejects entire checkpoint");
        Wallet(0,1125,2000);
        Equal(110,Quantity(1),"no stale overwrite");
        Equal(5,Quantity(3),"no partial unrelated write");
        Equal(SaveResult.Error, itemDao.InsertOrUpdateFromListAsync(new[] {deleted}).GetAwaiter().GetResult(),
            "deleted loaded identity cannot resurrect");
        Equal(SaveResult.Error, characters.SaveEconomyAsync(fresh,new ItemInstanceDTO[0],new[] {stale}).GetAwaiter().GetResult(),
            "stale deletion rejects entire checkpoint");
        Wallet(0,1125,2000);
        Equal(110,Quantity(1),"stale deletion did not remove changed row");

        var current = itemDao.LoadById(Id(1));
        current.Amount--;
        Execute("CREATE TRIGGER dbo.TestKitCheckpointFault ON dbo.[Character] AFTER UPDATE AS BEGIN SET NOCOUNT ON; THROW 51003, 'TestKit checkpoint failure', 1; END");
        try
        {
            Equal(SaveResult.Error, characters.SaveEconomyAsync(fresh,new[] {current},new ItemInstanceDTO[0]).GetAwaiter().GetResult(),
                "real SQL fault rolls back checkpoint");
            Wallet(0,1125,2000);
            Equal(110,Quantity(1),"SQL fault did not partially write item");
        }
        finally { Execute("DROP TRIGGER dbo.TestKitCheckpointFault"); }

        Equal(SaveResult.Updated,characters.SaveEconomyAsync(fresh,new[] {current},new ItemInstanceDTO[0]).GetAwaiter().GetResult(),
            "valid retry after SQL fault");
        Wallet(0,1175,2000);
        Equal(109,Quantity(1),"valid retry persisted item");
    }

    private static void SharedWarehouseCheckpoint()
    {
        // Only synthetic rows in the isolated fixture: A and B share an
        // account, C remains a different account.
        Execute("UPDATE dbo.[Character] SET Slot=1, AccountId=(SELECT AccountId FROM dbo.[Character] WHERE Name=N'TestKitA') WHERE Name=N'TestKitB'");
        Execute("UPDATE dbo.ItemInstance SET Type=10 WHERE Id='"+Id(2).ToString("D")+"' OR Id='"+Id(5).ToString("D")+"'");
        var characters = new CharacterDAO();
        var items = new ItemInstanceDAO();
        var owner = characters.LoadById(ids[0]);
        var warehouse = items.LoadById(Id(2));
        var stale = items.LoadById(Id(2));
        warehouse.CharacterId = ids[0];
        Equal(SaveResult.Updated,characters.SaveEconomyAsync(owner,new[] {warehouse},new ItemInstanceDTO[0]).GetAwaiter().GetResult(),
            "same account warehouse transfer");
        Equal(ids[0],items.LoadById(Id(2)).CharacterId,"warehouse ownership moved exactly once");
        var other = characters.LoadById(ids[1]);
        Equal(SaveResult.Error,characters.SaveEconomyAsync(other,new[] {stale},new ItemInstanceDTO[0]).GetAwaiter().GetResult(),
            "old same account warehouse copy cannot restore ownership");
        var foreign = items.LoadById(Id(5));
        foreign.CharacterId = ids[0];
        owner.Gold += 50;
        Equal(SaveResult.Error,characters.SaveEconomyAsync(owner,new[] {foreign},new ItemInstanceDTO[0]).GetAwaiter().GetResult(),
            "foreign account warehouse rejected");
        Equal(ids[2],items.LoadById(Id(5)).CharacterId,"foreign warehouse preserved");
        Wallet(0,1000,2000);
        Equal(235L,Convert.ToInt64(Scalar("SELECT SUM(CONVERT(bigint,Amount)) FROM dbo.ItemInstance")),"warehouse total conserved");
    }


    private static void SqlRowVersionAba()
    {
        string migration = File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"EconomicConcurrency.sql"));
        // Fresh production EF schema already has the columns. Re-applying the
        // migration twice must be harmless and validate the column definitions.
        Execute(migration);
        Execute(migration);
        var dao = new ItemInstanceDAO();
        var stale = dao.LoadById(Id(1));
        var original = stale.PersistedVersion;
        Execute("UPDATE dbo.ItemInstance SET Amount=99 WHERE Id='"+Id(1).ToString("D")+"'");
        Execute("UPDATE dbo.ItemInstance SET Amount=100 WHERE Id='"+Id(1).ToString("D")+"'");
        var current = dao.LoadById(Id(1));
        Check(current.PersistedVersion != original,"SQL rowversion changes despite identical content");
        Equal(SaveResult.Error,dao.InsertOrUpdateFromListAsync(new[] {stale}).GetAwaiter().GetResult(),
            "old identical-content snapshot rejected");
        stale.Amount++;
        Equal(SaveResult.Error,dao.InsertOrUpdateFromListAsync(new[] {stale}).GetAwaiter().GetResult(),
            "ABA snapshot cannot mutate");
        InitialState();
        current.Amount++;
        Equal(SaveResult.Updated,dao.InsertOrUpdateFromListAsync(new[] {current}).GetAwaiter().GetResult(),
            "fresh SQL rowversion permits legitimate change");
        Equal(101,Quantity(1),"fresh change durable");
    }

    private static void SessionRolloverWorker()
    {
        ReadIds();
        var dao = new CharacterDAO();
        var loaded = dao.LoadById(ids[0]);
        var active = dao.BeginEconomySession(loaded.AccountId,ids[0]);
        Check(active != null && active.EconomySessionEpoch > 0,"new independent channel acquires epoch");
        File.WriteAllText(ChannelMarker("session-epoch"),active.EconomySessionEpoch.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static void DistributedSessionFence(string token)
    {
        var dao = new CharacterDAO();
        var items = new ItemInstanceDAO();
        var old = dao.BeginEconomySession(dao.LoadById(ids[0]).AccountId,ids[0]);
        Check(old != null && old.EconomySessionEpoch > 0,"first channel session");
        var oldItem = items.LoadById(Id(1));
        var staleTrade = First();
        staleTrade.FirstSessionEpoch = old.EconomySessionEpoch;
        staleTrade.FirstWalletRevisionBefore = old.PersistedWalletRevision;
        foreach (var before in staleTrade.BeforeItems)
            before.PersistedVersion = items.LoadById(before.Id).PersistedVersion;
        var marker = ChannelMarker("session-epoch");
        if (File.Exists(marker)) File.Delete(marker);
        Process child = null;
        try
        {
            child = Process.Start(new ProcessStartInfo(typeof(TradeSqlIntegration).Assembly.Location,
                "session-rollover "+token) { UseShellExecute=false, WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory });
            Check(child != null && child.WaitForExit(60000),"independent channel rollover completes");
            Equal(0,child.ExitCode,"rollover worker succeeds");
            long newEpoch = long.Parse(File.ReadAllText(marker),System.Globalization.CultureInfo.InvariantCulture);
            Check(newEpoch > old.EconomySessionEpoch,"new channel has larger durable generation");
            old.Gold += 25;
            oldItem.Amount++;
            Equal(SaveResult.Error,dao.SaveEconomyAsync(old,new[] {oldItem},new ItemInstanceDTO[0]).GetAwaiter().GetResult(),
                "superseded channel cannot checkpoint");
            Equal(SaveResult.Error,dao.InsertOrUpdateAsync(old).GetAwaiter().GetResult(),"superseded wallet save rejected");
            Equal(TradeCommitResult.Conflict,Commit(staleTrade),"superseded trade rejected");
            // Even a generic SQL reload must not confer permission to write
            // an existing active account's inventory through a legacy API.
            var bypass = items.LoadById(Id(1));
            bypass.Amount++;
            Check(items.InsertOrUpdate(bypass,ids[0])==null,"legacy direct overwrite fenced");
            Equal(SaveResult.Error,items.InsertOrUpdateFromListAsync(new[] {bypass}).GetAwaiter().GetResult(),
                "legacy bulk overwrite fenced");
            Equal(DeleteResult.Error,items.Delete(Id(1)),"legacy ID-only delete fenced");
            var untracked = dao.LoadById(ids[0]);
            Equal(0L,untracked.EconomySessionEpoch,"generic load does not acquire session");
            untracked.Gold += 25;
            Equal(SaveResult.Error,dao.SaveEconomyAsync(untracked,new ItemInstanceDTO[0],new ItemInstanceDTO[0]).GetAwaiter().GetResult(),
                "zero epoch cannot bypass fence");
            Execute(File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"BazaarListingOperation.sql")));
            var listing = Listing(51,1,100,10,1000,51);
            listing.SellerSessionEpoch = old.EconomySessionEpoch;
            listing.SourceBefore.PersistedVersion = items.LoadById(Id(1)).PersistedVersion;
            Equal(BazaarListingResult.StateChanged,SerializedListing(listing),"superseded serialized bazaar request rejected");
            InitialState();
            // A test worker's exact committed epoch is read from its private
            // marker, never by upgrading an arbitrary stale runtime DTO.
            var active = dao.LoadById(ids[0]);
            active.EconomySessionEpoch = newEpoch;
            var fresh = items.LoadById(Id(1));
            active.Gold += 25;
            fresh.Amount++;
            Equal(SaveResult.Updated,dao.SaveEconomyAsync(active,new[] {fresh},new ItemInstanceDTO[0]).GetAwaiter().GetResult(),
                "new channel can persist legitimate changes");
            Wallet(0,1025,2000);
            Equal(101,Quantity(1),"new channel change durable");
            var valid = Request(52,0,1,1025,1000,2000,2000,25,0,
                new[] {items.LoadById(Id(1)),items.LoadById(Id(2))},
                new[] {Row(1,0,0,91),Row(2,1,0,30)});
            valid.FirstSessionEpoch = newEpoch;
            valid.FirstWalletRevisionBefore = active.PersistedWalletRevision;
            Equal(TradeCommitResult.Success,Commit(valid),"new session can execute legitimate versioned trade");
            Wallet(0,1000,2000); Wallet(1,1025,2000);
            Equal(91,Quantity(1),"valid new channel trade decrements source");
            Equal(30,Quantity(2),"valid new channel trade increments destination");
            Equal(1,CountLedger(52),"one new channel trade ledger");
        }
        finally
        {
            if (child != null)
            {
                try { if (!child.HasExited) { child.Kill(); Check(child.WaitForExit(10000),"session worker cleanup"); } }
                finally { child.Dispose(); }
            }
            if (File.Exists(marker)) File.Delete(marker);
        }
    }

    private static void AtomicFamilyWarehouse()
    {
        long familyId;
        using (var ctx = DataAccessHelper.CreateContext())
        {
            var family = new Family { Name="TestKitFamily", WarehouseSize=10,
                MemberAuthorityType=FamilyAuthorityType.PUT, ManagerAuthorityType=FamilyAuthorityType.PUT };
            ctx.Family.Add(family);
            ctx.SaveChanges();
            familyId = family.FamilyId;
            ctx.FamilyCharacter.Add(new FamilyCharacter { FamilyId=familyId,CharacterId=ids[0],Authority=FamilyAuthority.Head });
            ctx.FamilyCharacter.Add(new FamilyCharacter { FamilyId=familyId,CharacterId=ids[1],Authority=FamilyAuthority.Familydeputy });
            ctx.FamilyCharacter.Add(new FamilyCharacter { FamilyId=familyId,CharacterId=ids[2],Authority=FamilyAuthority.Member });
            ctx.SaveChanges();
        }
        var dao = new FamilyCharacterDAO();
        var items = new ItemInstanceDAO();
        var source = items.LoadById(Id(1));
        var before = source.PersistedVersion;
        Check(dao.DepositWarehouse(familyId,ids[3],0,Id(6),items.LoadById(Id(6)).PersistedVersion,5,0)==null,
            "nonmember cannot deposit");
        Check(dao.DepositWarehouse(familyId,ids[1],0,Id(1),before,5,0)==null,
            "member cannot deposit another member's source");
        Execute("CREATE TRIGGER dbo.TestKitFamilyFault ON dbo.ItemInstance AFTER INSERT,UPDATE AS BEGIN SET NOCOUNT ON; THROW 51004, 'TestKit family fault', 1; END");
        try
        {
            Check(dao.DepositWarehouse(familyId,ids[0],0,Id(1),before,10,0)==null,"family SQL failure rejects deposit");
            Equal(100,Quantity(1),"failed deposit keeps source");
            Equal(0,Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.ItemInstance WHERE Type=11")),"failed deposit leaves no stash row");
        }
        finally { Execute("DROP TRIGGER dbo.TestKitFamilyFault"); }
        var result = dao.DepositWarehouse(familyId,ids[0],0,Id(1),before,10,0);
        Check(result != null && result.Count==2,"valid partial deposit");
        Equal(90,Quantity(1),"source decremented");
        var stash = result.Single(i=>i.Type==InventoryType.FamilyWareHouse);
        Equal((short)10,stash.Amount,"stash amount");
        Equal(ids[0],stash.CharacterId,"stash owner is head");
        Check(stash.EquipmentSerialId!=source.EquipmentSerialId,"new split identity");
        Check(dao.DepositWarehouse(familyId,ids[0],0,Id(1),before,10,1)==null,"stale deposit rejected");
        Check(dao.DepositWarehouse(familyId,ids[0],0,Id(1),items.LoadById(Id(1)).PersistedVersion,10,0)==null,"occupied family slot rejected");
        Check(!dao.TransferHeadAndWarehouse(familyId,ids[2],0,ids[1]),"member cannot transfer leadership");
        Execute("CREATE TRIGGER dbo.TestKitFamilyHeadFault ON dbo.FamilyCharacter AFTER UPDATE AS BEGIN SET NOCOUNT ON; THROW 51005, 'TestKit family head fault', 1; END");
        try
        {
            Check(!dao.TransferHeadAndWarehouse(familyId,ids[0],0,ids[1]),"role-write SQL failure rolls back ownership");
            Equal(ids[0],items.LoadById(stash.Id).CharacterId,"failed transfer preserves stash owner");
            Equal(FamilyAuthority.Head,dao.LoadByCharacterId(ids[0]).Authority,"failed transfer preserves head");
        }
        finally { Execute("DROP TRIGGER dbo.TestKitFamilyHeadFault"); }
        Check(dao.TransferHeadAndWarehouse(familyId,ids[0],0,ids[1]),"atomic leadership transfer");
        Equal(ids[1],items.LoadById(stash.Id).CharacterId,"new head owns durable warehouse");
        Equal(FamilyAuthority.Head,dao.LoadByCharacterId(ids[1]).Authority,"new head role");
        Equal(FamilyAuthority.Familydeputy,dao.LoadByCharacterId(ids[0]).Authority,"old head demoted");
        Check(!dao.TransferHeadAndWarehouse(familyId,ids[0],0,ids[2]),"old head cannot replay");
        Equal(235L,Convert.ToInt64(Scalar("SELECT SUM(CONVERT(bigint,Amount)) FROM dbo.ItemInstance")),"family items conserved");
        var familyDao = new FamilyDAO();
        Equal(DeleteResult.Error,familyDao.DismissEmptyWarehouse(familyId,ids[1],0),"nonempty warehouse prevents dismissal");
        var stored = items.LoadById(stash.Id);
        Check(dao.WithdrawWarehouse(familyId,ids[2],0,stash.Id,stored.PersistedVersion,5,3)==null,"deposit-only member cannot withdraw");
        Check(dao.WithdrawWarehouse(familyId,ids[3],0,stash.Id,stored.PersistedVersion,5,3)==null,"nonmember cannot withdraw");
        Check(dao.WithdrawWarehouse(familyId,ids[1],0,stash.Id,stored.PersistedVersion,5,0)==null,"occupied withdrawal slot rejected");
        var partial = dao.WithdrawWarehouse(familyId,ids[1],0,stash.Id,stored.PersistedVersion,5,3);
        Check(partial!=null && partial.Count==2,"partial withdrawal");
        Check(dao.WithdrawWarehouse(familyId,ids[1],0,stash.Id,stored.PersistedVersion,5,4)==null,"stale withdrawal rejected");
        stored=items.LoadById(stash.Id);
        Equal((short)5,stored.Amount,"remaining warehouse quantity");
        var full=dao.WithdrawWarehouse(familyId,ids[1],0,stash.Id,stored.PersistedVersion,5,4);
        Check(full!=null && full.Count==1,"full withdrawal preserves identity");
        Equal(ids[1],items.LoadById(stash.Id).CharacterId,"withdrawal owner");
        Equal(235L,Convert.ToInt64(Scalar("SELECT SUM(CONVERT(bigint,Amount)) FROM dbo.ItemInstance")),"withdrawal conserves items");
        Equal(DeleteResult.Deleted,familyDao.DismissEmptyWarehouse(familyId,ids[1],0),"empty family dismissal commits");
        Check(familyDao.LoadById(familyId)==null,"family removed");

    }

    private static void CheckpointPerformance()
    {
        var dao = new CharacterDAO();
        var items = new ItemInstanceDAO();
        var owner = dao.LoadById(ids[0]);
        var batch = items.LoadByCharacterId(ids[0]).ToList();
        foreach (int size in new[] {3,40,100})
        {
            while (batch.Count<size)
            {
                var row = Row(100+batch.Count,0,(short)batch.Count,1);
                Check(items.InsertOrUpdate(row,ids[0])!=null,"synthetic performance row saved");
                batch.Add(row);
            }
            // Warm-up excluded from the timing sample.
            Equal(SaveResult.Updated,dao.SaveEconomyAsync(owner,batch,new ItemInstanceDTO[0]).GetAwaiter().GetResult(),"checkpoint warm-up");
            var times = new List<double>();
            for (int run=0;run<8;run++)
            {
                owner.Gold++;
                batch[0].Amount++;
                var watch=Stopwatch.StartNew();
                Equal(SaveResult.Updated,dao.SaveEconomyAsync(owner,batch,new ItemInstanceDTO[0]).GetAwaiter().GetResult(),"timed checkpoint");
                watch.Stop();
                times.Add(watch.Elapsed.TotalMilliseconds);
            }
            var ordered=times.OrderBy(x=>x).ToArray();
            Console.WriteLine("[SQL performance] checkpoint rows={0} samples={1} p50_ms={2:F2} max_ms={3:F2}",
                size,ordered.Length,(ordered[3]+ordered[4])/2,ordered[ordered.Length-1]);
            double previous = size==3 ? 28.93 : size==40 ? 186.68 : 550.87;
            double median = (ordered[3]+ordered[4])/2;
            Console.WriteLine("[SQL performance] comparison rows={0} previous_p50_ms={1:F2} current_p50_ms={2:F2} reduction_percent={3:F2}",
                size,previous,median,100*(previous-median)/previous);
            Equal(size,items.LoadByCharacterId(ids[0]).Count(),"timed checkpoint exact inventory count");
        }
        Wallet(0,1024,2000);
        // This is a small single-runner latency baseline, not a 250-player load test.
    }


    private static void WalletRevisionAba()
    {
        var dao = new CharacterDAO();
        var items = new ItemInstanceDAO();
        var stale = dao.LoadById(ids[0]);
        Check(stale.PersistedWalletRevision.HasValue,"wallet revision loaded");
        var stalePlan = First();
        stalePlan.FirstWalletRevisionBefore = stale.PersistedWalletRevision;
        Execute("UPDATE dbo.[Character] SET Gold=Gold+10 WHERE CharacterId="+ids[0]);
        Execute("UPDATE dbo.[Character] SET Gold=Gold-10 WHERE CharacterId="+ids[0]);
        var current = dao.LoadById(ids[0]);
        Equal(stale.PersistedWalletRevision.Value+2,current.PersistedWalletRevision.Value,"wallet ABA increments twice");
        Equal(SaveResult.Error,dao.SaveEconomyAsync(stale,items.LoadByCharacterId(ids[0]).ToList(),
            new ItemInstanceDTO[0]).GetAwaiter().GetResult(),"identical stale wallet checkpoint rejected");
        stale.Gold += 100;
        Equal(SaveResult.Error,dao.InsertOrUpdateAsync(stale).GetAwaiter().GetResult(),"stale wallet mutation rejected");
        Equal(TradeCommitResult.Conflict,Commit(stalePlan),"stale wallet trade rejected");
        InitialState();
        current.Gold += 100;
        Equal(SaveResult.Updated,dao.SaveEconomyAsync(current,items.LoadByCharacterId(ids[0]).ToList(),
            new ItemInstanceDTO[0]).GetAwaiter().GetResult(),"current wallet revision accepted");
        Equal(stale.PersistedWalletRevision.Value+3,current.PersistedWalletRevision.Value,"committed revision refreshed");
        Wallet(0,1100,2000);
        Execute(File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"WalletRevision.sql")));
        Equal(current.PersistedWalletRevision,dao.LoadById(ids[0]).PersistedWalletRevision,"migration reapplication preserves revision");
    }

    private static void DifferentialCheckpoint()
    {
        var dao = new CharacterDAO();
        var items = new ItemInstanceDAO();
        var owner = dao.LoadById(ids[0]);
        var batch = items.LoadByCharacterId(ids[0]).OrderBy(i=>i.Id).ToList();
        var before = batch.ToDictionary(i=>i.Id,i=>i.PersistedVersion);
        var walletRevision = owner.PersistedWalletRevision;
        Equal(SaveResult.Updated,dao.SaveEconomyAsync(owner,batch,new ItemInstanceDTO[0]).GetAwaiter().GetResult(),
            "unchanged checkpoint succeeds");
        foreach (var row in batch) Equal(before[row.Id],row.PersistedVersion,"unchanged item not rewritten");
        Equal(walletRevision,owner.PersistedWalletRevision,"unchanged wallet not advanced");
        batch[0].Amount++;
        owner.Gold++;
        Equal(SaveResult.Updated,dao.SaveEconomyAsync(owner,batch,new ItemInstanceDTO[0]).GetAwaiter().GetResult(),
            "differential checkpoint succeeds");
        Check(before[batch[0].Id]!=batch[0].PersistedVersion,"changed row advanced");
        foreach(var row in batch.Skip(1)) Equal(before[row.Id],row.PersistedVersion,"unrelated row unchanged");
        Equal(walletRevision.Value+1,owner.PersistedWalletRevision.Value,"wallet revision advanced once");
    }

    // Only the validated private LocalDB instance can be reached by Open().
    // Capture SQL deadlock graphs and lock-wait samples on that instance,
    // never a production server. The event session is stopped in finally.
    private static void StartCheckpointDiagnostics()
    {
        Execute(@"CREATE EVENT SESSION [NosGMTestKitCheckpointLocks] ON SERVER
            ADD EVENT sqlserver.xml_deadlock_report,
            ADD EVENT sqlserver.error_reported(WHERE ([error_number]=(1205)))
            ADD TARGET package0.ring_buffer(SET max_memory=(2048))
            WITH (MAX_MEMORY=4096 KB, MAX_DISPATCH_LATENCY=1 SECONDS, STARTUP_STATE=OFF)");
        Execute("ALTER EVENT SESSION [NosGMTestKitCheckpointLocks] ON SERVER STATE=START");
    }

    private static int ReportCheckpointDiagnostics()
    {
        // Extended Events dispatch asynchronously. Read the ring buffer before
        // stopping the session. Limit text output to the private fixture.
        Thread.Sleep(1500);
        object data = Scalar(@"SELECT CONVERT(nvarchar(max),t.target_data)
            FROM sys.dm_xe_sessions s JOIN sys.dm_xe_session_targets t
              ON s.address=t.event_session_address
            WHERE s.name=N'NosGMTestKitCheckpointLocks' AND t.target_name=N'ring_buffer'");
        Check(data!=null && data!=DBNull.Value,"private checkpoint diagnostic target present");
        var xml = new System.Xml.XmlDocument();
        xml.XmlResolver = null;
        xml.LoadXml(Convert.ToString(data));
        var deadlocks = xml.SelectNodes("//event[@name='xml_deadlock_report']");
        var errors = xml.SelectNodes("//event[@name='error_reported']");
        Console.WriteLine("[SQL diagnostics] deadlock_graphs={0} error_1205_events={1}",deadlocks.Count,errors.Count);
        foreach (System.Xml.XmlNode graph in deadlocks.Cast<System.Xml.XmlNode>().Take(8))
        {
            string output = graph.OuterXml;
            Console.WriteLine("[SQL deadlock] "+output.Substring(0,Math.Min(output.Length,24000)));
        }
        return deadlocks.Count;
    }

    private static void StopCheckpointDiagnostics()
    {
        Execute("IF EXISTS (SELECT 1 FROM sys.dm_xe_sessions WHERE name=N'NosGMTestKitCheckpointLocks') ALTER EVENT SESSION [NosGMTestKitCheckpointLocks] ON SERVER STATE=STOP");
        Execute("IF EXISTS (SELECT 1 FROM sys.server_event_sessions WHERE name=N'NosGMTestKitCheckpointLocks') DROP EVENT SESSION [NosGMTestKitCheckpointLocks] ON SERVER");
    }

    private static List<long> SeedConcurrentOwners(int maximumWorkers,int size)
    {
        var owners=ids.ToList();
        // Keep the EF change tracker bounded when seeding 250 players.
        for(int offset=owners.Count;offset<maximumWorkers;offset+=16)
        {
            using(var ctx=DataAccessHelper.CreateContext())
            {
                var extra=new List<Character>();
                for(int c=offset;c<Math.Min(offset+16,maximumWorkers);c++)
                {
                    var account=new Account {Name="TestKitLoad"+c,Language="en"};
                    ctx.Account.Add(account);
                    var character=new Character {Name="TestKitLoad"+c,Account=account,MapId=1,
                        Level=1,Hp=100,Mp=100,Gold=1000,GoldBank=2000};
                    ctx.Character.Add(character);
                    extra.Add(character);
                }
                ctx.SaveChanges();
                owners.AddRange(extra.Select(c=>c.CharacterId));
            }
        }
        for(int offset=0;offset<owners.Count;offset+=8)
        {
            using(var ctx=DataAccessHelper.CreateContext())
            {
                ctx.Configuration.AutoDetectChangesEnabled=false;
                for(int c=offset;c<Math.Min(offset+8,owners.Count);c++)
                {
                    long owner=owners[c];
                    int count=ctx.ItemInstance.Count(i=>i.CharacterId==owner);
                    for(int slot=count;slot<size;slot++)
                    {
                        var dto=new ItemInstanceDTO {Id=Id(10000+c*100+slot),
                            EquipmentSerialId=Id(100000+c*100+slot),CharacterId=owner,
                            ItemVNum=30000,Type=InventoryType.Main,Slot=(short)slot,Amount=1};
                        var entity=new ItemInstance();
                        Check(ItemInstanceMapper.ToItemInstance(dto,entity),"concurrent seed mapper");
                        ctx.ItemInstance.Add(entity);
                    }
                }
                ctx.ChangeTracker.DetectChanges();
                ctx.SaveChanges();
            }
        }
        Check(owners.Count==maximumWorkers && owners.Distinct().Count()==maximumWorkers,"independent concurrent accounts");
        return owners;
    }

    private static void RunCheckpointScale(IList<long> owners,int workerCount,int size,int iterations)
    {
        var dao=new CharacterDAO();
        var items=new ItemInstanceDAO();
        var batches=new List<ItemInstanceDTO>[workerCount];
        var initialGold=new long[workerCount];
        var initialBank=new long[workerCount];
        var initialAmount=new long[workerCount];
        for(int c=0;c<workerCount;c++)
        {
            batches[c]=items.LoadByCharacterId(owners[c]).OrderBy(i=>i.Id).ToList();
            Equal(size,batches[c].Count,"concurrent seed exact rows");
            var owner=dao.LoadById(owners[c]);
            initialGold[c]=owner.Gold; initialBank[c]=owner.GoldBank;
            initialAmount[c]=batches[c].Sum(i=>(long)i.Amount);
            Equal(SaveResult.Updated,dao.SaveEconomyAsync(owner,batches[c],new ItemInstanceDTO[0]).GetAwaiter().GetResult(),
                "concurrent benchmark warmup");
        }
        long initialTotal=Convert.ToInt64(Scalar("SELECT SUM(CONVERT(bigint,Amount)) FROM dbo.ItemInstance"));
        long initialGoldTotal=Convert.ToInt64(Scalar("SELECT SUM(CONVERT(bigint,Gold)) FROM dbo.[Character]"));
        using(var gate=new ManualResetEventSlim(false))
        using(var ready=new CountdownEvent(workerCount))
        using(var stopMonitor=new CancellationTokenSource())
        {
            int[] completed=new int[workerCount];
            int samples=0,blockedSamples=0,maxBlocked=0;
            var monitor=Task.Factory.StartNew(()=>{
                using(var client=Open())
                using(var cmd=client.CreateCommand())
                {
                    cmd.CommandTimeout=5;
                    cmd.CommandText=@"SELECT COUNT(*) FROM sys.dm_exec_requests
                        WHERE database_id=DB_ID() AND session_id<>@@SPID
                          AND (blocking_session_id>0 OR wait_type LIKE N'LCK_M_%')";
                    while(!stopMonitor.IsCancellationRequested)
                    {
                        int blocked=Convert.ToInt32(cmd.ExecuteScalar());
                        samples++;
                        if(blocked>0) blockedSamples++;
                        maxBlocked=Math.Max(maxBlocked,blocked);
                        if(stopMonitor.Token.WaitHandle.WaitOne(150)) break;
                    }
                }
            },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
            var workers=Enumerable.Range(0,workerCount).Select(c=>Task.Factory.StartNew(()=>{
                var local=new CharacterDAO();
                var owner=local.LoadById(owners[c]);
                var batch=batches[c];
                var times=new List<double>();
                ready.Signal();
                Check(gate.Wait(30000),"concurrent benchmark start");
                for(int run=0;run<iterations;run++)
                {
                    owner.Gold++;
                    batch[0].Amount++;
                    var watch=Stopwatch.StartNew();
                    var result=local.SaveEconomyAsync(owner,batch,new ItemInstanceDTO[0]).GetAwaiter().GetResult();
                    Equal(SaveResult.Updated,result,"concurrent checkpoint committed worker="+c+" iteration="+run);
                    completed[c]++;
                    times.Add(watch.Elapsed.TotalMilliseconds);
                }
                return times;
            },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default)).ToArray();
            var elapsed=new Stopwatch();
            try
            {
                Check(ready.Wait(30000),"all concurrent workers ready");
                elapsed.Start();
                gate.Set();
                Check(Task.WaitAll(workers,180000),"concurrent benchmark bounded completion");
                elapsed.Stop();
                var values=workers.SelectMany(t=>t.Result).OrderBy(t=>t).ToArray();
                Equal(workerCount*iterations,values.Length,"all concurrent checkpoint samples");
                Console.WriteLine("[SQL performance] concurrent workers={0} rows_per_worker={1} samples={2} p50_ms={3:F2} p95_ms={4:F2} max_ms={5:F2} commits_per_sec={6:F2}",
                    workerCount,size,values.Length,(values[values.Length/2-1]+values[values.Length/2])/2,
                    values[(int)Math.Ceiling(values.Length*0.95)-1],values.Last(),values.Length/elapsed.Elapsed.TotalSeconds);
                for(int c=0;c<workerCount;c++)
                {
                    var durable=dao.LoadById(owners[c]);
                    Equal(initialGold[c]+iterations,durable.Gold,"concurrent wallet exact");
                    Equal(initialBank[c],durable.GoldBank,"concurrent bank unchanged");
                    var durableItems=items.LoadByCharacterId(owners[c]).ToList();
                    Equal(size,durableItems.Count,"concurrent inventory count");
                    Equal(initialAmount[c]+iterations,durableItems.Sum(i=>(long)i.Amount),"per-owner quantity exact");
                }
                Equal(initialTotal+workerCount*iterations,Convert.ToInt64(Scalar("SELECT SUM(CONVERT(bigint,Amount)) FROM dbo.ItemInstance")),"concurrent quantity exact");
                Equal(initialGoldTotal+workerCount*iterations,Convert.ToInt64(Scalar("SELECT SUM(CONVERT(bigint,Gold)) FROM dbo.[Character]")),"concurrent total gold exact");
            }
            finally
            {
                gate.Set();
                stopMonitor.Cancel();
                Check(monitor.Wait(10000),"lock monitor bounded shutdown");
                Console.WriteLine("[SQL diagnostics] workers={0} completed={1}/{2} lock_samples={3} blocked_samples={4} max_blocked={5} per_worker={6}",
                    workerCount,completed.Sum(),workerCount*iterations,samples,blockedSamples,maxBlocked,string.Join(",",completed));
            }
        }
    }

    private static void CheckpointDeadlockRetry()
    {
        var dao=new CharacterDAO();
        var owner=dao.LoadById(ids[0]);
        var items=new ItemInstanceDAO().LoadByCharacterId(ids[0]).ToList();
        var originalVersion=owner.PersistedWalletRevision.Value;
        long amount=items.Sum(i=>(long)i.Amount);
        owner.Gold++;
        items[0].Amount++;
        Execute("CREATE TABLE dbo.TestKitCheckpointLock (Id int NOT NULL PRIMARY KEY, Value int NOT NULL); INSERT dbo.TestKitCheckpointLock VALUES(1,0)");
        // Deliberately introduce a cyclic lock dependency in the private DB.
        // The checkpoint is the low-priority victim, not the blocker.
        Execute(@"CREATE TRIGGER dbo.TestKitCheckpointDeadlock ON dbo.[Character] AFTER UPDATE AS
            BEGIN
                SET NOCOUNT ON;
                IF UPDATE(Gold)
                BEGIN
                    SET DEADLOCK_PRIORITY LOW;
                    UPDATE dbo.TestKitCheckpointLock SET Value=Value+1 WHERE Id=1;
                END
            END");
        StartCheckpointDiagnostics();
        Task<SaveResult> checkpoint=null;
        try
        {
            using(var blocker=Open())
            using(var tx=blocker.BeginTransaction())
            using(var cmd=blocker.CreateCommand())
            {
                cmd.Transaction=tx;
                cmd.CommandTimeout=30;
                cmd.CommandText="SELECT @@SPID";
                int spid=Convert.ToInt32(cmd.ExecuteScalar());
                cmd.CommandText="UPDATE dbo.TestKitCheckpointLock SET Value=Value+1 WHERE Id=1";
                Equal(1,cmd.ExecuteNonQuery(),"private blocker holds row");
                checkpoint=Task.Factory.StartNew(()=>dao.SaveEconomyAsync(owner,items,
                    new ItemInstanceDTO[0]).GetAwaiter().GetResult(),
                    CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
                var wait=Stopwatch.StartNew();
                bool blocked=false;
                while(wait.ElapsedMilliseconds<15000)
                {
                    blocked=Convert.ToInt32(Scalar(@"SELECT COUNT(*) FROM sys.dm_exec_requests
                        WHERE database_id=DB_ID() AND blocking_session_id=@blocker",
                        new SqlParameter("@blocker",spid)))>0;
                    if(blocked) break;
                    Thread.Sleep(50);
                }
                Check(blocked,"checkpoint waits on the private row");
                // The checkpoint already owns its account update lock.
                // Requesting the same lock creates the actual SQL deadlock.
                cmd.CommandText="SELECT AccountId FROM dbo.Account WITH (UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK) WHERE AccountId=@id";
                cmd.Parameters.AddWithValue("@id",owner.AccountId);
                Equal(owner.AccountId,Convert.ToInt64(cmd.ExecuteScalar()),"blocker survives deadlock");
                tx.Commit();
            }
            Check(checkpoint.Wait(60000),"deadlock retry completes");
            Equal(SaveResult.Updated,checkpoint.Result,"deadlock victim retry commits once");
            Equal(originalVersion+1,owner.PersistedWalletRevision.Value,"wallet revision advances once");
            Wallet(0,1001,2000);
            Equal(amount+1,new ItemInstanceDAO().LoadByCharacterId(ids[0]).Sum(i=>(long)i.Amount),"exact quantity after retry");
            Equal(2,Convert.ToInt32(Scalar("SELECT Value FROM dbo.TestKitCheckpointLock WHERE Id=1")),"victim writes rolled back");
        }
        finally
        {
            // Wait for the worker after the blocker transaction is disposed.
            // Do not modify its trigger while it may still be using it.
            if(checkpoint!=null && !checkpoint.IsCompleted)
                Check(checkpoint.Wait(60000),"private deadlock worker drained");
            try { Check(ReportCheckpointDiagnostics()>0,"real SQL deadlock graph captured"); }
            finally
            {
                StopCheckpointDiagnostics();
                Execute("DROP TRIGGER dbo.TestKitCheckpointDeadlock");
                Execute("DROP TABLE dbo.TestKitCheckpointLock");
            }
        }
    }

    private static void ConcurrentCheckpointPerformance()
    {
        const int size=40,iterations=8;
        // Preserve the original four-worker test and extend it with independent
        // real SQL accounts; no mocks and no sharing a DTO between workers.
        StartCheckpointDiagnostics();
        try
        {
            var owners=SeedConcurrentOwners(32,size);
            foreach(int workers in new[] {4,8,16,32})
                RunCheckpointScale(owners,workers,size,iterations);
        }
        finally
        {
            try { ReportCheckpointDiagnostics(); }
            finally { StopCheckpointDiagnostics(); }
        }
    }

    // This gate test uses production admission control, not a test double.
    private static void AdaptiveCheckpointPressure()
    {
        Equal(0L,NosGm.Core.Threading.CheckpointSchedule.DueOffsetMs(0,250,30000,0),"first save due immediately");
        Equal(960L,NosGm.Core.Threading.CheckpointSchedule.DueOffsetMs(8,250,30000,0),"second World wave staggered");
        Equal(30010L,NosGm.Core.Threading.CheckpointSchedule.DueOffsetMs(248,250,30000,250),"last World wave with channel phase");
        var gate=new NosGm.Core.Threading.AdaptiveCheckpointGate(2,4,8,10000);
        var first=Enumerable.Range(0,4).Select(_=>gate.EnterAsync().Result).ToArray();
        var queued=Enumerable.Range(0,40).Select(_=>gate.EnterAsync()).ToArray();
        Equal(4,gate.Read().Active,"initial admission ceiling");
        Equal(40,gate.Read().Waiting,"all queued requests retained");
        first[0].MarkPressure(); first[0].Complete(true); first[0].Dispose();
        Equal(2,gate.Read().Limit,"pressure halves admission limit");
        Check(!queued[0].IsCompleted,"lower limit drains existing leases");
        for(int i=1;i<4;i++) { first[i].Complete(true); first[i].Dispose(); }
        for(int i=0;i<queued.Length;i++)
        {
            Check(queued[i].Wait(10000),"FIFO request admitted");
            var lease=queued[i].Result;
            lease.Complete(true); lease.Dispose();
        }
        var final=gate.Read();
        Equal(44L,final.Completed,"all admitted requests completed");
        Equal(0L,final.Failed,"no gate failures");
        Equal(0,final.Active,"all leases released");
        Equal(0,final.Waiting,"no abandoned waiters");
        Check(final.Increases>0 && final.Decreases>0,"adaptive decrease and recovery exercised");
        Check(final.PeakActive<=8,"hard concurrency ceiling");
    }

    private sealed class PrivateCommandCounter : System.Data.Entity.Infrastructure.Interception.DbCommandInterceptor
    {
        private long reads,scalars,writes;
        public long Total { get { return Interlocked.Read(ref reads)+Interlocked.Read(ref scalars)+Interlocked.Read(ref writes); } }
        public override void ReaderExecuting(System.Data.Common.DbCommand command,
            System.Data.Entity.Infrastructure.Interception.DbCommandInterceptionContext<System.Data.Common.DbDataReader> context)
        { Interlocked.Increment(ref reads); }
        public override void ScalarExecuting(System.Data.Common.DbCommand command,
            System.Data.Entity.Infrastructure.Interception.DbCommandInterceptionContext<object> context)
        { Interlocked.Increment(ref scalars); }
        public override void NonQueryExecuting(System.Data.Common.DbCommand command,
            System.Data.Entity.Infrastructure.Interception.DbCommandInterceptionContext<int> context)
        { Interlocked.Increment(ref writes); }
    }

    private static double Percentile(double[] sorted,double percentile)
    {
        Check(sorted.Length>0,"nonempty latency samples");
        return sorted[Math.Max(0,(int)Math.Ceiling(sorted.Length*percentile)-1)];
    }

    private static void RunSustainedPlayers(IList<long> owners,int count,int rows,int rounds,int periodMs)
    {
        var dao=new CharacterDAO();
        var itemDao=new ItemInstanceDAO();
        var players=new CharacterDTO[count];
        var inventories=new List<ItemInstanceDTO>[count];
        var gold=new long[count]; var bank=new long[count]; var quantity=new long[count];
        var revision=new long[count];
        for(int i=0;i<count;i++)
        {
            var loaded=dao.LoadById(owners[i]);
            // Real fenced session acquisition on the disposable SQL account.
            players[i]=dao.BeginEconomySession(loaded.AccountId,loaded.CharacterId);
            Check(players[i]!=null && players[i].EconomySessionEpoch>0,"sustained fenced session");
            inventories[i]=itemDao.LoadByCharacterId(owners[i]).OrderBy(x=>x.Id).ToList();
            Equal(rows,inventories[i].Count,"sustained inventory size");
            gold[i]=players[i].Gold; bank[i]=players[i].GoldBank;
            quantity[i]=inventories[i].Sum(x=>(long)x.Amount);
            revision[i]=players[i].PersistedWalletRevision.Value;
            Equal(SaveResult.Updated,dao.SaveEconomyAsync(players[i],inventories[i],
                new ItemInstanceDTO[0]).GetAwaiter().GetResult(),"sustained warmup");
        }
        long totalGold=Convert.ToInt64(Scalar("SELECT SUM(CONVERT(bigint,Gold)) FROM dbo.[Character]"));
        long totalItems=Convert.ToInt64(Scalar("SELECT SUM(CONVERT(bigint,Amount)) FROM dbo.ItemInstance"));
        var before=CharacterDAO.ReadCheckpointPressure();
        var counter=new PrivateCommandCounter();
        var completed=new int[count];
        int samples=0,blockedSamples=0,maxBlocked=0,maxSessions=0,maxActive=0,maxQueued=0;
        using(var stop=new CancellationTokenSource())
        using(var stopMonitor=new CancellationTokenSource())
        {
            var monitor=Task.Factory.StartNew(()=>{
                using(var client=Open())
                using(var cmd=client.CreateCommand())
                {
                    cmd.CommandTimeout=5;
                    cmd.CommandText=@"SELECT
                        (SELECT COUNT(*) FROM sys.dm_exec_requests WHERE database_id=DB_ID()
                          AND session_id<>@@SPID AND (blocking_session_id>0 OR wait_type LIKE N'LCK_M_%')),
                        (SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE database_id=DB_ID()
                          AND is_user_process=1 AND session_id<>@@SPID)";
                    while(!stopMonitor.IsCancellationRequested)
                    {
                        using(var reader=cmd.ExecuteReader())
                        {
                            Check(reader.Read(),"SQL pressure sample");
                            int blocked=reader.GetInt32(0),sessions=reader.GetInt32(1);
                            samples++; if(blocked>0) blockedSamples++;
                            maxBlocked=Math.Max(maxBlocked,blocked);
                            maxSessions=Math.Max(maxSessions,sessions);
                        }
                        var snapshot=CharacterDAO.ReadCheckpointPressure();
                        maxActive=Math.Max(maxActive,snapshot.Active);
                        maxQueued=Math.Max(maxQueued,snapshot.Waiting);
                        if(stopMonitor.Token.WaitHandle.WaitOne(150)) break;
                    }
                }
            },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
            System.Data.Entity.Infrastructure.Interception.DbInterception.Add(counter);
            var clock=new Stopwatch();
            var start=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            // One outstanding checkpoint per player. Round zero deliberately
            // bursts; later rounds stagger over the accelerated 15s period.
            // No queued SQL context, no missed scheduled delta, no retries
            // outside the production DAO, and no artificial player threads.
            var workers=Enumerable.Range(0,count).Select(async i=>{
                var local=new CharacterDAO();
                var player=players[i]; var items=inventories[i];
                var submitted=new List<double>(); var scheduled=new List<double>();
                var dispatch=new List<double>(); var queue=new List<double>();
                var transaction=new List<double>(); var service=new List<double>();
                var resume=new List<double>(); var open=new List<double>(); var sql=new List<double>();
                await start.Task.ConfigureAwait(false);
                for(int round=0;round<rounds;round++)
                {
                    long due=round==0 ? 0 : round*(long)periodMs +
                        NosGm.Core.Threading.CheckpointSchedule.DueOffsetMs(i,count,periodMs,0);
                    int delay=(int)Math.Max(0,due-clock.ElapsedMilliseconds);
                    if(delay>0) await Task.Delay(delay,stop.Token).ConfigureAwait(false);
                    stop.Token.ThrowIfCancellationRequested();
                    player.Gold++; items[0].Amount++;
                    dispatch.Add(Math.Max(0,clock.Elapsed.TotalMilliseconds-due));
                    var watch=Stopwatch.StartNew();
                    var timing=new CharacterDAO.CheckpointTiming();
                    Equal(SaveResult.Updated,await local.SaveEconomyAsync(player,items,
                        new ItemInstanceDTO[0],timing).ConfigureAwait(false),"sustained checkpoint player="+i+" round="+round);
                    queue.Add(timing.AdmissionWaitMs); transaction.Add(timing.TransactionAttemptsMs); service.Add(timing.ServiceMs);
                    resume.Add(timing.AdmissionResumeMs); open.Add(timing.ContextOpenMs); sql.Add(timing.SqlTransactionMs);
                    submitted.Add(watch.Elapsed.TotalMilliseconds);
                    scheduled.Add(Math.Max(0,clock.Elapsed.TotalMilliseconds-due));
                    completed[i]++;
                }
                return new[] {submitted,scheduled,dispatch,queue,transaction,service,resume,open,sql};
            }).ToArray();
            try
            {
                clock.Start(); start.SetResult(true);
                Check(Task.WaitAll(workers,180000),"sustained workers completed within bound");
                clock.Stop();
                stopMonitor.Cancel();
                Check(monitor.Wait(10000),"measured SQL monitor stopped");
                var after=CharacterDAO.ReadCheckpointPressure();
                var latency=workers.SelectMany(t=>t.Result[0]).OrderBy(v=>v).ToArray();
                var dueLatency=workers.SelectMany(t=>t.Result[1]).OrderBy(v=>v).ToArray();
                int expected=count*rounds;
                foreach(int metric in new[] {2,3,4,5,6,7,8})
                {
                    var values=workers.SelectMany(task=>task.Result[metric]).OrderBy(v=>v).ToArray();
                    Console.WriteLine("[SQL sustained phase] players={0} phase={1} p50_ms={2:F2} p95_ms={3:F2} p99_ms={4:F2} max_ms={5:F2}",count,
                        new[] {"dispatch","admission","transaction_attempts","service","admission_resume","context_open","sql_transaction"}[metric-2],Percentile(values,0.5),Percentile(values,0.95),Percentile(values,0.99),values.Last());
                }
                Check(counter.Total>0,"real EF commands counted");
                Equal(expected,latency.Length,"all scheduled commits measured");
                Check(completed.All(c=>c==rounds),"every synthetic player saved every round");
                Equal((long)expected,after.Completed-before.Completed,"gate exact completed count");
                Equal(0L,after.Failed-before.Failed,"no gate failures under sustained load");
                Equal(0,after.Active,"no active leases remain");
                Equal(0,after.Waiting,"no queued leases remain");
                Check(after.PeakActive<=8,"SQL admission never exceeded hard ceiling");
                Console.WriteLine("[SQL sustained] players={0} rows={1} rounds={2} samples={3} elapsed_s={4:F2} p50_ms={5:F2} p95_ms={6:F2} p99_ms={7:F2} max_ms={8:F2} tps={9:F2}",
                    count,rows,rounds,expected,clock.Elapsed.TotalSeconds,Percentile(latency,0.5),Percentile(latency,0.95),
                    Percentile(latency,0.99),latency.Last(),expected/clock.Elapsed.TotalSeconds);
                Console.WriteLine("[SQL sustained] players={0} due_p95_ms={1:F2} due_p99_ms={2:F2} commands={3} commands_per_commit={4:F2} mean_gate_wait_ms={5:F2} increases={6} decreases={7} pressure_events={8}",
                    count,Percentile(dueLatency,0.95),Percentile(dueLatency,0.99),counter.Total,counter.Total/(double)expected,
                    (after.TotalWaitMs-before.TotalWaitMs)/expected,after.Increases-before.Increases,
                    after.Decreases-before.Decreases,after.PressureEvents-before.PressureEvents);
                // Unregister before verification queries so the command count
                // is only the measured checkpoints and their safe retries.
                System.Data.Entity.Infrastructure.Interception.DbInterception.Remove(counter);
                for(int i=0;i<count;i++)
                {
                    var durable=dao.LoadById(owners[i]);
                    Equal(gold[i]+rounds,durable.Gold,"sustained wallet exact");
                    Equal(bank[i],durable.GoldBank,"sustained bank unchanged");
                    Equal(revision[i]+rounds,durable.PersistedWalletRevision.Value,"sustained wallet revision exact");
                    var durableItems=itemDao.LoadByCharacterId(owners[i]).ToList();
                    Equal(rows,durableItems.Count,"sustained item identities retained");
                    Check(durableItems.Select(x=>x.Id).OrderBy(x=>x).SequenceEqual(inventories[i].Select(x=>x.Id).OrderBy(x=>x)),
                        "sustained inventory identities exact");
                    Equal(quantity[i]+rounds,durableItems.Sum(x=>(long)x.Amount),"sustained per-owner quantity exact");
                }
                Equal(totalGold+expected,Convert.ToInt64(Scalar("SELECT SUM(CONVERT(bigint,Gold)) FROM dbo.[Character]")),"sustained global gold exact");
                Equal(totalItems+expected,Convert.ToInt64(Scalar("SELECT SUM(CONVERT(bigint,Amount)) FROM dbo.ItemInstance")),"sustained global quantity exact");
            }
            finally
            {
                stop.Cancel();
                try
                {
                    if(workers.Any(t=>!t.IsCompleted))
                        Check(Task.WaitAll(workers,180000),"sustained outstanding transactions drained");
                }
                finally
                {
                    System.Data.Entity.Infrastructure.Interception.DbInterception.Remove(counter);
                    stopMonitor.Cancel();
                    Check(monitor.Wait(10000),"sustained monitor stopped");
                    Console.WriteLine("[SQL sustained diagnostics] players={0} completed={1}/{2} samples={3} blocked_samples={4} max_blocked={5} max_sql_sessions={6} max_active={7} max_queued={8}",
                        count,completed.Sum(),count*rounds,samples,blockedSamples,maxBlocked,maxSessions,maxActive,maxQueued);
                }
            }
        }
    }

    private static void SustainedSyntheticPlayers()
    {
        const int rows=40,rounds=4,periodMs=15000;
        StartCheckpointDiagnostics();
        try
        {
            var owners=SeedConcurrentOwners(250,rows);
            foreach(int count in new[] {64,128,250})
                RunSustainedPlayers(owners,count,rows,rounds,periodMs);
        }
        finally
        {
            try { ReportCheckpointDiagnostics(); }
            finally { StopCheckpointDiagnostics(); }
        }
    }

    private static void RunAdvanced(string token)
    {
        var failures = new List<string>();
        var cases = new KeyValuePair<string,Action>[]
        {
            new KeyValuePair<string,Action>("process death before SQL commit", () => CrashBeforeCommit(token)),
            new KeyValuePair<string,Action>("process death after commit before acknowledgement", () => CrashAfterCommit(token)),
            new KeyValuePair<string,Action>("overlapping inventories with distinct operation IDs", CompetingInventory),
            new KeyValuePair<string,Action>("concurrent character save and trade", () => CheckCharacterSave(true)),
            new KeyValuePair<string,Action>("deterministic stale character save after trade", () => CheckCharacterSave(false)),
            new KeyValuePair<string,Action>("invalid trade snapshots and conservation", InvalidTradeSnapshots),
            new KeyValuePair<string,Action>("legitimate wallet saves and stale writes", LegitimateWalletSaves),
            new KeyValuePair<string,Action>("compatibility fresh legitimate changes before trade", CompatibilityPendingChanges),
            new KeyValuePair<string,Action>("compatibility stale periodic inventory save", PeriodicStaleInventorySave),
            new KeyValuePair<string,Action>("compatibility serialized bazaar service", BazaarCompatibility),
            new KeyValuePair<string,Action>("compatibility independent channel processes", () => CrossProcessTrade(token)),
            new KeyValuePair<string,Action>("atomic wallet inventory checkpoint and rollback", AtomicCheckpointRegression),
            new KeyValuePair<string,Action>("shared warehouse ownership and stale checkpoint", SharedWarehouseCheckpoint),
            new KeyValuePair<string,Action>("SQL rowversion ABA and migration idempotence", SqlRowVersionAba),
            new KeyValuePair<string,Action>("distributed session generation across processes", () => DistributedSessionFence(token)),
            new KeyValuePair<string,Action>("atomic family warehouse and leadership rollback", AtomicFamilyWarehouse),
            new KeyValuePair<string,Action>("checkpoint performance synthetic baseline", CheckpointPerformance),
            new KeyValuePair<string,Action>("monotonic wallet ABA and stale economic plans", WalletRevisionAba),
            new KeyValuePair<string,Action>("differential checkpoint preserves unchanged versions", DifferentialCheckpoint),
            new KeyValuePair<string,Action>("real SQL deadlock victim rollback and safe checkpoint retry", CheckpointDeadlockRetry),
            new KeyValuePair<string,Action>("concurrent checkpoint performance and conservation", ConcurrentCheckpointPerformance),
            new KeyValuePair<string,Action>("adaptive checkpoint admission and pressure recovery", AdaptiveCheckpointPressure),
            new KeyValuePair<string,Action>("sustained 64 128 250 fenced synthetic players", SustainedSyntheticPlayers),
            new KeyValuePair<string,Action>("mixed economy smoke trade purchase recollection", MixedEconomySmoke)
        };
        foreach (var scenario in cases)
        {
            try
            {
                FreshFixture();
                scenario.Value();
                Pass("advanced " + scenario.Key);
            }
            catch (Exception ex)
            {
                failures.Add(scenario.Key);
                Console.Error.WriteLine("[FAIL] SQL advanced " + scenario.Key + ": " + ex);
            }
        }
        Check(failures.Count == 0, "advanced failures: " + string.Join("; ", failures));
    }
}
