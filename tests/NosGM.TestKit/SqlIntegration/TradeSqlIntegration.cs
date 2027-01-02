using System;
using System.Collections.Generic;
#if NET11_0_OR_GREATER
using Microsoft.Data.SqlClient;
using NosGm.DAL;
using System.Reflection;
using System.Runtime.Versioning;
#else
using System.Configuration;
using System.Data.SqlClient;
using NosGm.DAL.EF.Helpers;
#endif
using System.Data;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NosGm.DAL.DAO;
using NosGm.DAL.EF;
using NosGm.Data;
using NosGm.Domain;
using NosGm.Mapper.Mappers;

internal static partial class TradeSqlIntegration
{
    private static string connection;
    private static string database;
    private static readonly string[] Names = { "TestKitA", "TestKitB", "TestKitC", "TestKitD" };
    private static long[] ids;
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
#if NET11_0_OR_GREATER
            // No external connection string, secret, machine trust change, or production config.
            // TrustServerCertificate applies ONLY to this newly created private LocalDB instance.
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
                Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
                throw new InvalidOperationException("SQL integration requires a hosted ephemeral runner.");
            AssertModernAssemblies();
            var builder = new SqlConnectionStringBuilder(
                @"Data Source=(localdb)\NosGMTestKit_" + suffix + ";Initial Catalog=" + database +
                ";Integrated Security=True;Pooling=False;Connect Timeout=30;Encrypt=True;TrustServerCertificate=True");
#else
            var entry = ConfigurationManager.ConnectionStrings["NosGmContext"];
            if (entry == null || entry.ProviderName != "System.Data.SqlClient")
                throw new InvalidOperationException("Missing isolated SQL configuration.");
            var builder = new SqlConnectionStringBuilder(entry.ConnectionString);
#endif
            if (builder.DataSource != @"(localdb)\NosGMTestKit_" + suffix ||
                builder.InitialCatalog != database || !builder.IntegratedSecurity ||
                builder.UserID.Length != 0 || builder.Password.Length != 0 ||
                builder.AttachDBFilename.Length != 0 || builder.FailoverPartner.Length != 0 ||
                builder.Pooling)
                throw new InvalidOperationException("Refusing non-isolated SQL configuration.");
            connection = builder.ConnectionString;

            if (args[0] == "cleanup") { Cleanup(); return 0; }
#if !NET11_0_OR_GREATER
            Database.SetInitializer<NosGmContext>(null);
#endif
            if (args[0] == "run") Run();
            else if (args[0] == "verify") VerifyRecovery();
#if NET11_0_OR_GREATER
            else if (args[0] == "live-world")
            {
                RunFoundation25LiveWorldScenarios();
                CheckHost40Async(suffix).GetAwaiter().GetResult();
                FinalState();
            }
            else if (args[0] == "host40") Host40Async().GetAwaiter().GetResult();
#endif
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
#if NET11_0_OR_GREATER
        try { DropTestDatabase(DefinitionDatabase); }
        finally { DropTestDatabase(database); }
#else
        DropTestDatabase(database);
#endif
    }

    private static void DropTestDatabase(string name)
    {
        // Database and instance names are constructed from the validated run token.
        if (name != database
#if NET11_0_OR_GREATER
            && name != DefinitionDatabase
#endif
            ) throw new InvalidOperationException("Refusing to drop an unrelated database.");
        var master = new SqlConnectionStringBuilder(connection) { InitialCatalog = "master" };
        using (var c = new SqlConnection(master.ConnectionString))
        using (var cmd = c.CreateCommand())
        {
            c.Open();
            cmd.CommandTimeout = 30;
            cmd.CommandText = "IF DB_ID(@name) IS NOT NULL BEGIN ALTER DATABASE [" + name +
                "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [" + name + "]; END";
            cmd.Parameters.AddWithValue("@name", name);
            cmd.ExecuteNonQuery();
        }
    }

    private static void Seed()
    {
        using (var ctx = CreateContext())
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
        return Request(2,0,1,850,1150,1920,2080,50,20,
            new[] {Row(1,0,0,70),Row(2,1,0,50),Row(7,1,2,10)},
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

    private static NosGmContext CreateContext()
    {
#if NET11_0_OR_GREATER
        return new NosGmContext(new SqlConnection(connection));
#else
        return DataAccessHelper.CreateContext();
#endif
    }

#if NET11_0_OR_GREATER
    private static void AssertModernAssemblies()
    {
        foreach (var type in new[] { typeof(NosGmContext), typeof(TradeCommitDAO),
            typeof(ItemInstanceMapper), typeof(NosGm.DAL.Interface.IAccountDAO), typeof(ItemInstanceDTO),
            typeof(RuntimePersistenceScope) })
        {
            var assembly = type.Assembly;
            Check(assembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName == ".NETCoreApp,Version=v11.0",
                "actual modern assembly " + assembly.GetName().Name);
            Check(!assembly.GetReferencedAssemblies().Any(a => a.Name == "NosGm.LogServer" ||
                a.Name == "System.Data.SqlClient" || a.Name == "Microsoft.EntityFrameworkCore"),
                "no legacy persistence references " + assembly.GetName().Name);
        }
        Check(typeof(SqlConnection).Assembly.GetName().Name == "Microsoft.Data.SqlClient", "modern SQL provider");
        Console.WriteLine("[PASS] Actual .NET 11 DAL/EF/mapper/DAO/DTO assemblies and Microsoft.Data.SqlClient.");
    }
#endif

    private static TradeCommitResult Commit(TradeCommitDTO r)
    {
#if NET11_0_OR_GREATER
        using var runtime = new RuntimePersistenceScope(CreateContext);
        return runtime.Trade.Commit(r);
#else
        return new TradeCommitDAO().Commit(r);
#endif
    }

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

    private static T[] Race<T>(params Func<T>[] actions)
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
#if NET11_0_OR_GREATER
        RunFoundation5DaoScenarios();
        FinalState();
        RunFoundation6DefinitionScenarios();
        FinalState();
        RunFoundation7WorldScenarios();
        FinalState();
        RunFoundation8PlayerScenarios();
        FinalState();
        RunFoundation9CommerceScenarios();
        FinalState();
        RunFoundation10SocialEquipmentScenarios();
        FinalState();
        RunFoundation11ActivityScenarios();
        FinalState();
        RunFoundation12ProgressScenarios();
        FinalState();
        RunFoundation13BazaarScenarios();
        FinalState();
        RunFoundation14StaffScenarios();
        FinalState();
        RunFoundation15ServiceScenarios();
        FinalState();
        RunFoundation22IdentityScenarios();
        FinalState();
        RunFoundation26BootstrapScenarios();
        FinalState();
        RunFoundation23SessionScenarios();
        FinalState();
        RunFoundation24IngressScenarios();
        RunFoundation35EntityScenarios();
        RunFoundation27CreationScenarios();
        FinalState();
#endif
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
#if NET11_0_OR_GREATER
        VerifyFoundation5DaoScenarios();
        FinalState();
        Pass("Foundation 5 recovery after LocalDB stop/start with trade conservation intact");
        VerifyFoundation6DefinitionScenarios();
        FinalState();
        Pass("Foundation 6 definition recovery after LocalDB stop/start with trade conservation intact");
        VerifyFoundation7WorldScenarios();
        FinalState();
        Pass("Foundation 7 world recovery after LocalDB stop/start with trade conservation intact");
        VerifyFoundation8PlayerScenarios();
        FinalState();
        Pass("Foundation 8 player recovery after LocalDB stop/start with trade conservation intact");
        VerifyFoundation9CommerceScenarios();
        FinalState();
        Pass("Foundation 9 commerce definition recovery after LocalDB stop/start with trade conservation intact");
        VerifyFoundation10SocialEquipmentScenarios();
        FinalState();
        Pass("Foundation 10 social/equipment recovery after LocalDB stop/start with trade conservation intact");
        VerifyFoundation11ActivityScenarios();
        FinalState();
        Pass("Foundation 11 activity recovery after LocalDB stop/start with trade conservation intact");
        VerifyFoundation12ProgressScenarios();
        FinalState();
        Pass("Foundation 12 progress recovery after LocalDB stop/start with trade conservation intact");
        VerifyFoundation13BazaarScenarios();
        FinalState();
        Pass("Foundation 13 bazaar recovery after LocalDB stop/start with primary trade conservation intact");
        VerifyFoundation14StaffScenarios();
        VerifyFoundation13BazaarScenarios();
        FinalState();
        Pass("Foundation 14 staff persistence recovery after LocalDB stop/start with trade and bazaar conservation intact");
        VerifyFoundation15ServiceScenarios();
        FinalState();
        Pass("Foundation 15 service composition recovery after LocalDB stop/start with trade and bazaar conservation intact");
        VerifyFoundation22IdentityScenarios();
        FinalState();
        Pass("Foundation 22 identity eligibility and ownership after LocalDB stop/start");
        VerifyFoundation26BootstrapScenarios();
        VerifyFoundation27CreationScenarios();
        FinalState();
        Pass("Foundation 26 prepared character manifest recovery after LocalDB stop/start with trade conservation intact");
#endif
        // The live-world phase reuses this catalog after recovery.
        RaceStackOwnership();
        RaceStackAmounts();
        VerifyFirstTradeBeforeSave();
    }

    private static void VerifyFirstTradeBeforeSave()
    {
        // World can offer a newly acquired instance before the next character save.
        // The before image exists only in memory. Use fresh DTOs for every retry.
        Func<int, TradeCommitDTO> offer = operation => Request(operation, 2, 3, 900, 1100, 1950, 2050, 0, 0,
            new[] { Row(9,2,1,2) }, new[] { Row(9,3,1,2) });
        Equal(0, Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.ItemInstance WHERE Id=@id",
            new SqlParameter("@id", Id(9)))), "new pickup not yet saved");
        Equal(TradeCommitResult.Success, Commit(offer(86)), "trade before first save");
        Equal(TradeCommitResult.AlreadyCommitted, Commit(offer(86)), "first save replay");
        Equal(TradeCommitResult.Conflict, Commit(offer(87)), "previous owner cannot trade again");
        Equal(1, CountLedger(86), "one new pickup ledger");
        Equal(0, CountLedger(87), "no stale pickup ledger");
        Wallet(2,900,1950); Wallet(3,1100,2050);
        Equal(1, Convert.ToInt32(Scalar(@"SELECT COUNT(*) FROM dbo.ItemInstance
WHERE Id=@id AND CharacterId=@owner AND ItemVNum=30000 AND Slot=1 AND Amount=2 AND EquipmentSerialId=@serial",
            new SqlParameter("@id", Id(9)), new SqlParameter("@owner", ids[3]),
            new SqlParameter("@serial", Id(109)))), "recipient owns original pickup");

        Scalar(@"SET XACT_ABORT ON;
BEGIN TRANSACTION;
DELETE FROM dbo.ItemInstance WHERE Id=@id AND CharacterId=@owner AND EquipmentSerialId=@serial;
IF @@ROWCOUNT <> 1 THROW 51007, 'Unexpected pickup', 1;
DELETE FROM dbo.TradeOperation WHERE OperationId=@operation AND SecondCharacterId=@owner;
IF @@ROWCOUNT <> 1 THROW 51008, 'Unexpected pickup operation', 1;
COMMIT TRANSACTION;",
            new SqlParameter("@id", Id(9)), new SqlParameter("@owner", ids[3]),
            new SqlParameter("@serial", Id(109)), new SqlParameter("@operation", Op(86)));
        FinalState();
        Pass("trade before first save, recipient identity and stale owner rejection");
    }

    private static TradeCommitDTO MoveQuantity(int operation, short amount)
    {
        return Request(operation, 2, 3, 900, 1100, 1950, 2050, 0, 0,
            new[] { Row(5,2,0,40), Row(6,3,0,60) },
            new[] { Row(5,2,0,(short)(40 - amount)), Row(6,3,0,(short)(60 + amount)) });
    }

    private static void RaceStackAmounts()
    {
        // Both plans have unchanged owners, slots, item identities and wallets.
        // Only the before amounts distinguish a stale plan from a fresh one.
        var staleTarget = MoveQuantity(84,4);
        staleTarget.BeforeItems.Single(i => i.Id == Id(6)).Amount = 59;
        Equal(TradeCommitResult.Conflict, Commit(staleTarget), "only destination amount stale");
        var staleOwner = MoveQuantity(85,4);
        staleOwner.BeforeItems.Single(i => i.Id == Id(5)).CharacterId = ids[3];
        Equal(TradeCommitResult.Conflict, Commit(staleOwner), "wrong owner within participant pair");
        FinalState();

        var originalSource = Serial(5);
        var originalTarget = Serial(6);
        var results = Race(() => Retry(() => MoveQuantity(82,4)),
                           () => Retry(() => MoveQuantity(83,9)));
        Equal(1, results.Count(r => r == TradeCommitResult.Success), "one quantity update");
        Equal(1, results.Count(r => r == TradeCommitResult.Conflict), "stale amount rejected");
        bool first = results[0] == TradeCommitResult.Success;
        int winner = first ? 82 : 83;
        int loser = first ? 83 : 82;
        short moved = (short)(first ? 4 : 9);
        Equal(TradeCommitResult.AlreadyCommitted, Commit(MoveQuantity(winner,moved)), "quantity replay");
        Equal(TradeCommitResult.Conflict, Commit(MoveQuantity(loser,(short)(first ? 9 : 4))), "stale retry");
        Equal(1, CountLedger(winner), "one quantity ledger");
        Equal(0, CountLedger(loser), "no stale quantity ledger");
        Equal(originalSource, Serial(5), "source serial preserved");
        Equal(originalTarget, Serial(6), "destination serial preserved");
        Wallet(2,900,1950); Wallet(3,1100,2050);
        Items(Row(1,0,0,55),Row(2,1,0,65),Row(3,1,1,5),Row(8,0,2,10),
              Row(5,2,0,(short)(40-moved)),Row(6,3,0,(short)(60+moved)));

        // Restore the verified fixture before the next process opens this catalog.
        Scalar(@"SET XACT_ABORT ON;
BEGIN TRANSACTION;
UPDATE dbo.ItemInstance SET Amount=40
WHERE Id=@source AND CharacterId=@a AND Amount=40-@moved AND EquipmentSerialId=@s1;
IF @@ROWCOUNT <> 1 THROW 51004, 'Unexpected source amount', 1;
UPDATE dbo.ItemInstance SET Amount=60
WHERE Id=@target AND CharacterId=@b AND Amount=60+@moved AND EquipmentSerialId=@s2;
IF @@ROWCOUNT <> 1 THROW 51005, 'Unexpected destination amount', 1;
DELETE FROM dbo.TradeOperation
WHERE OperationId=@operation AND FirstCharacterId=@a AND SecondCharacterId=@b;
IF @@ROWCOUNT <> 1 THROW 51006, 'Unexpected quantity ledger', 1;
COMMIT TRANSACTION;",
            new SqlParameter("@source", Id(5)), new SqlParameter("@target", Id(6)),
            new SqlParameter("@a", ids[2]), new SqlParameter("@b", ids[3]),
            new SqlParameter("@s1", originalSource), new SqlParameter("@s2", originalTarget),
            new SqlParameter("@moved", moved), new SqlParameter("@operation", Op(winner)));
        FinalState();
        Pass("same owners and stacks, one quantity commit, stale amount rejected");
    }

    private static TradeCommitDTO TransferStack(int recipient)
    {
        return Request(80 + recipient, 2, recipient, 900, recipient == 0 ? 790 : 1210,
            1950, recipient == 0 ? 1890 : 2110, 0, 0,
            new[] { Row(5,2,0,40) }, new[] { Row(5,recipient,3,40) });
    }

    private static void RaceStackOwnership()
    {
        var serial = Serial(5);
        // Distinct operation IDs, distinct recipients, same source stack.
        // Each Commit opens a new context. Use the existing bounded retry for DAO errors.
        var results = Race(() => Retry(() => TransferStack(0)),
                           () => Retry(() => TransferStack(1)));
        Equal(1, results.Count(r => r == TradeCommitResult.Success), "one ownership transfer");
        Equal(1, results.Count(r => r == TradeCommitResult.Conflict), "lost ownership rejected");
        int winner = results[0] == TradeCommitResult.Success ? 0 : 1;
        int loser = 1 - winner;
        Equal(TradeCommitResult.AlreadyCommitted, Commit(TransferStack(winner)), "winner replay");
        Equal(TradeCommitResult.Conflict, Commit(TransferStack(loser)), "stale owner replay");
        Equal(1, CountLedger(80 + winner), "winner recorded once");
        Equal(0, CountLedger(80 + loser), "loser rolled back");
        Equal(serial, Serial(5), "stack serial unchanged");
        Wallet(0,790,1890); Wallet(1,1210,2110); Wallet(2,900,1950); Wallet(3,1100,2050);
        Items(Row(1,0,0,55),Row(2,1,0,65),Row(3,1,1,5),Row(8,0,2,10),
              Row(5,winner,3,40),Row(6,3,0,60));
        // Restore only this verified fixture transfer, including its operation row.
        // A mismatch must abort the batch rather than alter any other state.
        Scalar(@"SET XACT_ABORT ON;
BEGIN TRANSACTION;
UPDATE dbo.ItemInstance SET CharacterId=@source, Slot=0
WHERE Id=@item AND CharacterId=@winner AND Slot=3 AND Amount=40 AND EquipmentSerialId=@serial;
IF @@ROWCOUNT <> 1 THROW 51002, 'Unexpected fixture stack', 1;
DELETE FROM dbo.TradeOperation
WHERE OperationId=@operation AND FirstCharacterId=@source AND SecondCharacterId=@winner;
IF @@ROWCOUNT <> 1 THROW 51003, 'Unexpected fixture ledger', 1;
COMMIT TRANSACTION;",
            new SqlParameter("@source", ids[2]), new SqlParameter("@winner", ids[winner]),
            new SqlParameter("@item", Id(5)), new SqlParameter("@serial", serial),
            new SqlParameter("@operation", Op(80 + winner)));
        FinalState();
        Pass("independent trade contexts, one stack, two recipients, one durable owner");
    }
}
