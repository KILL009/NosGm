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
using NosGm.DAL.EF;
using NosGm.DAL.EF.Helpers;
using NosGm.Data;
using NosGm.Data.Enums;
using NosGm.Domain;
using NosGm.Mapper.Mappers;

internal static class TradeSqlIntegration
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
            if (builder.DataSource != @"(localdb)\NosGMTestKit_" + suffix ||
                builder.InitialCatalog != database || !builder.IntegratedSecurity ||
                builder.UserID.Length != 0 || builder.Password.Length != 0 ||
                builder.AttachDBFilename.Length != 0 || builder.FailoverPartner.Length != 0 ||
                builder.Pooling)
                throw new InvalidOperationException("Refusing non-isolated SQL configuration.");
            connection = builder.ConnectionString;

            if (args[0] == "cleanup") { Cleanup(); return 0; }
            Database.SetInitializer<NosGmContext>(null);
            if (args[0] == "run") Run();
            else if (args[0] == "verify") VerifyRecovery();
            else if (args[0] == "advanced") RunAdvanced(args[1]);
            else if (args[0] == "crash-before" || args[0] == "crash-after") CrashWorker(args[0]);
            else throw new InvalidOperationException("Unknown test mode.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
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
        var master = new SqlConnectionStringBuilder(connection) { InitialCatalog = "master" };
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

    private static void Seed()
    {
        using (var ctx = DataAccessHelper.CreateContext())
        {
            // Uses the real EF model, not a hand-built approximation of the item table.
            Check(!ctx.Database.Exists(), "fresh database must not exist");
            // ObjectContext creates the current production EF store model directly.
            // DbContext.Database.Create instead discovers production migrations,
            // which deliberately forbid automatic migration. Never change that policy.
            var actual = new SqlConnectionStringBuilder(ctx.Database.Connection.ConnectionString);
            var expected = new SqlConnectionStringBuilder(connection);
            Check(actual.EquivalentTo(expected), "EF connection matches validated private database");
            ((IObjectContextAdapter)ctx).ObjectContext.CreateDatabase();
            Check(ctx.Database.Exists(), "isolated EF schema created");
            Equal(0, Convert.ToInt32(Scalar("SELECT CASE WHEN OBJECT_ID(N'dbo.TradeOperation', N'U') IS NULL THEN 0 ELSE 1 END")),
                "ledger absent before explicit SQL migration");
            ctx.Map.Add(new Map { MapId = 1, GridMapId = 1, Name = "TestKit", Data = new byte[0] });
            ctx.Item.Add(new Item { VNum = 30000, Name = "TestKit stack",
                Type = (byte)InventoryType.Main, ItemType = (byte)ItemType.Main, IsTradable = true });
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
            new KeyValuePair<string,Action>("legitimate wallet saves and stale writes", LegitimateWalletSaves)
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
