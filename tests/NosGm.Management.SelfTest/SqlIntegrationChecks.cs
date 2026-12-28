#if MANAGEMENT_SQL_INTEGRATION
using System;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using NosGm.DAL.DAO;
using NosGm.DAL.Management;
using NosGm.Data.Management;
using NosGm.Domain;

internal static class SqlIntegrationChecks
{
    // No caller-supplied connection string, server name or database is accepted.
    // CI supplies only the loopback port and the disposable container's generated password.
    public static void Run(Action<string, string, string> integratedHost = null)
    {
        if (Environment.GetEnvironmentVariable("NOSGM_MANAGEMENT_SQL_ISOLATED") != "1" ||
            !int.TryParse(Environment.GetEnvironmentVariable("NOSGM_MANAGEMENT_SQL_PORT"), out int port) ||
            port < 1024 || port > 65535)
            throw new InvalidOperationException("Explicit isolated loopback SQL Server test configuration required.");
        string adminCredential = Environment.GetEnvironmentVariable("NOSGM_MANAGEMENT_SQL_ADMIN_PASSWORD");
        if (string.IsNullOrWhiteSpace(adminCredential))
            throw new InvalidOperationException("Ephemeral test server credential is missing.");

        string suffix = Guid.NewGuid().ToString("N");
        string database = "NosGmManagementTest_" + suffix;
        string readerLogin = "mgmt_reader_" + suffix, writerLogin = "mgmt_writer_" + suffix;
        string readerCredential = NewCredential(), writerCredential = NewCredential();
        var master = ConnectionString(port, "master", "sa", adminCredential, false);
        var admin = ConnectionString(port, database, "sa", adminCredential, false);
        var reader = ConnectionString(port, database, readerLogin, readerCredential, true);
        var writer = ConnectionString(port, database, writerLogin, writerCredential, true);
        bool databaseCreated = false, readerCreated = false, writerCreated = false;
        int passed = 0;
        string current = "SQL Server startup";

        try
        {
            WaitUntilReady(master);
            // Generated identifiers/passwords contain only safe ASCII, never external input.
            current = "isolated database setup";
            Execute(master, $"CREATE DATABASE [{database}];");
            databaseCreated = true;
            Execute(master, $"CREATE LOGIN [{readerLogin}] WITH PASSWORD = '{readerCredential}';");
            readerCreated = true;
            Execute(master, $"CREATE LOGIN [{writerLogin}] WITH PASSWORD = '{writerCredential}';");
            writerCreated = true;

            Execute(admin, FixtureSchema);
            foreach (string migration in new[] {
                "20260720_StaffPermissionProfile.sql", "20260720_GmCommandAudit.sql", "20261227_ManagementReadAudit.sql",
                "20261227_ManagementReadAuditSessionEligibility.sql", "20261228_ManagementReadAuditPermissionReview.sql",
                "20260720_TradeOperation.sql", "20260720_BazaarListingOperation.sql", "20260720_BazaarPurchaseOperation.sql", "20260720_BazaarPriceChangeOperation.sql", "20260720_BazaarRecollectOperation.sql", "20261229_ManagementReadAuditEconomy.sql" })
            {
                string sql = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "SqlMigrations", migration));
                Execute(admin, sql);
                Execute(admin, sql); // Existing/new migrations must be idempotent.
            }
            Execute(admin, Seed);
            Execute(admin, $"CREATE USER [mgmt_reader] FOR LOGIN [{readerLogin}]; CREATE USER [mgmt_writer] FOR LOGIN [{writerLogin}];");
            Execute(admin, Grants);

            var gate = new ManagementReadConcurrencyGate(16, 4);
            var factory = new ManagementReadFactory(() => new SqlConnection(reader), () => new SqlConnection(writer), gate);
            ManagementReadService Service(long actor) => factory.Create(new Actor(actor));

            void Verify(string name, Action action)
            {
                current = name;
                action();
                passed++;
                Console.WriteLine("PASS SQL " + name);
            }

            Verify("real account and nullable character projections", () =>
            {
                var account = Service(1).GetAccount(101);
                Require(account.Status == ManagementReadStatus.Ok && account.Value.Name == "synthetic-target");
                var character = Service(1).GetCharacter(1002);
                Require(character.Status == ManagementReadStatus.Ok && character.Value.Name == null &&
                    character.Value.AccountId == 101 && character.Value.Level == 11 && character.Value.HeroLevel == 1);
            });
            Verify("scoped deterministic character and item pages", () =>
            {
                var svc = Service(1);
                var first = svc.GetCharacters(101, 0, 1).Value;
                var second = svc.GetCharacters(101, 1, 1).Value;
                Require(first.HasMore && first.Items.Single().CharacterId == 1001 &&
                    !second.HasMore && second.Items.Single().CharacterId == 1002);
                var items = svc.GetInventory(1001, InventoryType.Main, 0, 1).Value;
                var rest = svc.GetInventory(1001, InventoryType.Main, 1, 1).Value;
                Require(items.HasMore && items.Items.Single().Slot == 1 && items.Items.Single().Amount == 2 &&
                    !rest.HasMore && rest.Items.Single().Slot == 3 && rest.Items.Single().CharacterId == 1001 &&
                    rest.Items.Single().Type == InventoryType.Main);
            });
            Verify("audit projection ordering and account scope", () =>
            {
                var page = Service(6).GetAudit(1, 0, 1).Value;
                var next = Service(6).GetAudit(1, 1, 1).Value;
                Require(page.HasMore && page.Items.Single().Outcome == GmCommandAuditOutcome.Denied &&
                    page.Items.Single().AccountId == 1 && page.Items.Single().OccurredAtUtc.Kind == DateTimeKind.Utc &&
                    !next.HasMore && next.Items.Single().Outcome == GmCommandAuditOutcome.Executed);
            });
            Verify("explicit profiles and permission separation against SQL", () =>
            {
                foreach (long actor in new[] { 3L, 4L, 5L, 999L })
                    Failure(Service(actor).GetAccount(101), ManagementReadStatus.Forbidden);
                Failure(Service(2).GetInventory(1001, InventoryType.Main, 0, 1), ManagementReadStatus.Forbidden);
                Failure(Service(2).GetAudit(1, 0, 1), ManagementReadStatus.Forbidden);
                Failure(Service(6).GetAccount(101), ManagementReadStatus.Forbidden);
                Failure(Service(1).GetAccount(9999), ManagementReadStatus.NotFound);
            });
            Verify("external scope enforces self or strictly lower persisted authority", () =>
            {
                var strict = new ManagementReadFactory(() => new SqlConnection(reader), () => new SqlConnection(writer),
                    gate, ManagementReadTargetScope.LowerAuthorityOrSelf);
                var gm = strict.Create(new Actor(1));
                var administrator = strict.Create(new Actor(7));
                Require(gm.GetAccount(1).Status == ManagementReadStatus.Ok &&
                    gm.GetAccount(101).Status == ManagementReadStatus.Ok &&
                    administrator.GetAccount(1).Status == ManagementReadStatus.Ok);
                Require(gm.Sheet(1001).Value.Fields["Gold"] == "9007199254740993");
                var rows = gm.Equipment(1001, InventoryType.Main, 0, 2).Value.Items;
                Require(rows.Count == 2 && rows[0].Fields["ItemName"] == "Synthetic item" &&
                    rows[0].Fields["Rare"] == "-1" && rows[0].Fields["Upgrade"] == "7" && rows[1].Fields["ItemName"] == null);
                Failure(gm.Sheet(7001), ManagementReadStatus.Forbidden);
                Failure(strict.Create(new Actor(2)).Sheet(1001), ManagementReadStatus.Forbidden);
                Require(gm.AccountByName("synthetic-target").Value.AccountId == 101);
                Require(gm.CharacterByName("synthetic-char").Value.CharacterId == 1001);
                Failure(gm.CharacterByName("staff-char"), ManagementReadStatus.Forbidden);
                Failure(gm.AccountByName("%"), ManagementReadStatus.NotFound);
                Failure(gm.GetAccount(2), ManagementReadStatus.Forbidden);
                Failure(gm.GetCharacters(7, 0, 5), ManagementReadStatus.Forbidden);
                Failure(gm.GetCharacter(7001), ManagementReadStatus.Forbidden);
                Failure(gm.GetInventory(7001, InventoryType.Main, 0, 5), ManagementReadStatus.Forbidden);
                Failure(gm.GetAudit(2, 0, 5), ManagementReadStatus.Forbidden);
                Failure(administrator.GetAccount(3), ManagementReadStatus.Forbidden);
                Failure(gm.GetAudit(999, 0, 5), ManagementReadStatus.NotFound);
            });
            Verify("session eligibility is persisted, audited and fails closed", () =>
            {
                var strict = new ManagementReadFactory(() => new SqlConnection(reader), () => new SqlConnection(writer),
                    gate, ManagementReadTargetScope.LowerAuthorityOrSelf);
                Require(strict.Create(new Actor(1)).CheckSessionEligibility().Status == ManagementReadStatus.Ok);
                Failure(strict.Create(new Actor(4)).CheckSessionEligibility(), ManagementReadStatus.Forbidden);
                Failure(strict.Create(new Actor(5)).CheckSessionEligibility(), ManagementReadStatus.Forbidden);
                Require(Count(admin, "SELECT COUNT(*) FROM dbo.ManagementReadAudit WHERE Stage=2 AND Operation=6;") == 3);
            });
            Verify("SQL revocation and recovery on the same service", () =>
            {
                var svc = Service(2);
                Require(svc.GetAccount(101).Status == ManagementReadStatus.Ok);
                Execute(admin, "UPDATE dbo.StaffPermissionProfile SET IsEnabled=0 WHERE AccountId=2;");
                Failure(svc.GetAccount(101), ManagementReadStatus.Forbidden);
                Execute(admin, "UPDATE dbo.StaffPermissionProfile SET IsEnabled=1 WHERE AccountId=2;");
                Require(svc.GetAccount(101).Status == ManagementReadStatus.Ok);
            });
            Verify("actual least-privilege reader and audit writer", () =>
            {
                ExpectDenied(() => Scalar(reader, "SELECT [Password] FROM dbo.Account WHERE AccountId=101;"));
                ExpectDenied(() => Execute(reader, "UPDATE dbo.Account SET [Name]='must-not-change' WHERE AccountId=101;"));
                ExpectDenied(() => Execute(reader, "DELETE FROM dbo.ManagementReadAudit;"));
                ExpectDenied(() => Execute(writer, "UPDATE dbo.ManagementReadAudit SET Outcome=0;"));
                ExpectDenied(() => Scalar(writer, "SELECT COUNT(*) FROM dbo.ManagementReadAudit;"));
                ExpectDenied(() => Scalar(writer, "SELECT [Name] FROM dbo.Account WHERE AccountId=101;"));
                Require(Service(1).GetAccount(101).Value.Name == "synthetic-target");
            });
            Verify("unavailable persisted authorization is not an empty success", () =>
            {
                Execute(admin, "REVOKE SELECT ON OBJECT::dbo.StaffPermissionProfile (AccountId, IsEnabled, PermissionMask) FROM [mgmt_reader];");
                try { Failure(Service(1).GetAccount(101), ManagementReadStatus.Unavailable); }
                finally { Execute(admin, "GRANT SELECT ON OBJECT::dbo.StaffPermissionProfile (AccountId, IsEnabled, PermissionMask) TO [mgmt_reader];"); }
                Require(Service(1).GetAccount(101).Status == ManagementReadStatus.Ok);
            });
            Verify("missing audit table blocks reads", () =>
            {
                int reads = 0;
                var auditedFactory = new ManagementReadFactory(
                    () => { Interlocked.Increment(ref reads); return new SqlConnection(reader); },
                    () => new SqlConnection(writer), gate);
                Execute(admin, "EXEC sp_rename N'dbo.ManagementReadAudit', N'ManagementReadAuditUnavailable';");
                try
                {
                    Failure(auditedFactory.Create(new Actor(1)).GetAccount(101), ManagementReadStatus.Unavailable);
                    Require(reads == 0);
                }
                finally { Execute(admin, "EXEC sp_rename N'dbo.ManagementReadAuditUnavailable', N'ManagementReadAudit';"); }
                Require(Service(1).GetAccount(101).Status == ManagementReadStatus.Ok);
            });
            Verify("delayed durability prevents any game-data read", () =>
            {
                int reads = 0;
                var auditedFactory = new ManagementReadFactory(
                    () => { Interlocked.Increment(ref reads); return new SqlConnection(reader); },
                    () => new SqlConnection(writer), gate);
                Execute(master, $"ALTER DATABASE [{database}] SET DELAYED_DURABILITY = FORCED;");
                try
                {
                    Failure(auditedFactory.Create(new Actor(1)).GetAccount(101), ManagementReadStatus.Unavailable);
                    Require(reads == 0);
                }
                finally { Execute(master, $"ALTER DATABASE [{database}] SET DELAYED_DURABILITY = DISABLED;"); }
                Require(Service(1).GetAccount(101).Status == ManagementReadStatus.Ok);
            });
            Verify("completion failure withholds data and preserves durable start", () =>
            {
                int calls = 0;
                int startsBefore = Count(admin, "SELECT COUNT(*) FROM dbo.ManagementReadAudit WHERE Stage=1;");
                int completionsBefore = Count(admin, "SELECT COUNT(*) FROM dbo.ManagementReadAudit WHERE Stage=2;");
                // The second connection uses the actual read-only principal, which cannot append.
                var failingFactory = new ManagementReadFactory(() => new SqlConnection(reader),
                    () => new SqlConnection(Interlocked.Increment(ref calls) == 1 ? writer : reader), gate);
                Failure(failingFactory.Create(new Actor(1)).GetAccount(101), ManagementReadStatus.Unavailable);
                Require(calls == 2 && Count(admin, "SELECT COUNT(*) FROM dbo.ManagementReadAudit WHERE Stage=1;") == startsBefore + 1 &&
                    Count(admin, "SELECT COUNT(*) FROM dbo.ManagementReadAudit WHERE Stage=2;") == completionsBefore);
            });
            Verify("concurrent independent SQL sessions and correlated audit pairs", () =>
            {
                int starts = Count(admin, "SELECT COUNT(*) FROM dbo.ManagementReadAudit WHERE Stage=1;");
                int completions = Count(admin, "SELECT COUNT(*) FROM dbo.ManagementReadAudit WHERE Stage=2;");
                Parallel.For(0, 16, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
                {
                    long actor = i % 2 == 0 ? 1 : 2;
                    long target = actor == 1 ? 101 : 102;
                    var result = Service(actor).GetAccount(target);
                    Require(result.Status == ManagementReadStatus.Ok && result.Value.AccountId == target);
                });
                Require(Count(admin, "SELECT COUNT(*) FROM dbo.ManagementReadAudit WHERE Stage=1;") == starts + 16 &&
                    Count(admin, "SELECT COUNT(*) FROM dbo.ManagementReadAudit WHERE Stage=2;") == completions + 16);
                Require(Count(admin, @"SELECT COUNT(*) FROM dbo.ManagementReadAudit c
LEFT JOIN dbo.ManagementReadAudit s ON s.RequestId=c.RequestId AND s.Stage=1
WHERE c.Stage=2 AND (s.RequestId IS NULL OR s.Operation<>c.Operation OR
ISNULL(s.ActorAccountId,0)<>ISNULL(c.ActorAccountId,0) OR ISNULL(s.TargetId,0)<>ISNULL(c.TargetId,0));") == 0);
            });
            Verify("database constraints reject duplicate correlation-stage and invalid outcomes", () =>
            {
                var sink = new ManagementReadAuditDAO(() => new SqlConnection(writer));
                var start = new ManagementReadAuditEvent(Guid.NewGuid(), ManagementReadAuditStage.Started,
                    DateTime.UtcNow, 1, 101, ManagementReadOperation.Account, null);
                sink.Append(start);
                ExpectSqlError(() => sink.Append(start), 2601, 2627);
                ExpectSqlError(() => Execute(admin,
                    "INSERT dbo.ManagementReadAudit VALUES (NEWID(),2,SYSUTCDATETIME(),1,101,1,NULL);"), 547);
            });
            Verify("untrusted identity and invalid target metadata are minimized in SQL", () =>
            {
                var svc = factory.Create(new Actor(0));
                int before = Count(admin, "SELECT COUNT(*) FROM dbo.ManagementReadAudit WHERE ActorAccountId IS NULL AND TargetId IS NULL;");
                Failure(svc.GetAccount(101), ManagementReadStatus.Unauthorized);
                Require(Count(admin, "SELECT COUNT(*) FROM dbo.ManagementReadAudit WHERE ActorAccountId IS NULL AND TargetId IS NULL;") == before + 2);
                Failure(Service(1).GetAccount(-1), ManagementReadStatus.InvalidRequest);
            });

            Console.WriteLine($"PASS: {passed} isolated SQL Server management integration scenarios.");
            if (integratedHost != null)
            {
                current = "integrated HTTPS host and SQL Server";
                // Only the generated fixture credentials are available to the test-only callback.
                integratedHost(reader, writer, admin);
            }
        }
        catch (SqlException ex)
        {
            // No connection strings, login names, or private SQL diagnostics in CI logs.
            throw new InvalidOperationException($"SQL integration failed in {current}; SQL error number {ex.Number}.");
        }
        catch (Exception ex) when (ex is not SqlException)
        {
            throw new InvalidOperationException($"SQL integration failed in {current}; {ex.GetType().Name}.");
        }
        finally
        {
            SqlConnection.ClearAllPools(); // Dedicated test process, never the real host.
            if (databaseCreated)
                Execute(master, $"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}];");
            if (readerCreated) Execute(master, $"DROP LOGIN [{readerLogin}];");
            if (writerCreated) Execute(master, $"DROP LOGIN [{writerLogin}];");
        }
    }

    private static string NewCredential() => "Aa1!" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24));

    private static string ConnectionString(int port, string database, string login, string credential, bool pooling) =>
        new SqlConnectionStringBuilder
        {
            DataSource = "tcp:127.0.0.1," + port, InitialCatalog = database, UserID = login,
            Password = credential, Encrypt = true, TrustServerCertificate = true, // ephemeral loopback only
            Pooling = pooling, ConnectTimeout = 3, ConnectRetryCount = 0, ApplicationName = "NosGM isolated management tests"
        }.ConnectionString;

    private static void WaitUntilReady(string connectionString)
    {
        for (int attempt = 0; attempt < 45; attempt++)
        {
            try { Scalar(connectionString, "SELECT 1;"); return; }
            catch (SqlException) { Thread.Sleep(TimeSpan.FromSeconds(2)); }
        }
        throw new InvalidOperationException("Isolated SQL Server did not become ready.");
    }

    private static void Execute(string connectionString, string sql)
    {
        using var connection = new SqlConnection(connectionString);
        connection.Open();
        using var command = new SqlCommand(sql, connection) { CommandTimeout = 60 };
        command.ExecuteNonQuery();
    }

    private static object Scalar(string connectionString, string sql)
    {
        using var connection = new SqlConnection(connectionString);
        connection.Open();
        using var command = new SqlCommand(sql, connection) { CommandTimeout = 30 };
        return command.ExecuteScalar();
    }

    private static int Count(string connectionString, string sql) => Convert.ToInt32(Scalar(connectionString, sql));

    private static void ExpectDenied(Action action) => ExpectSqlError(action, 229, 230);
    private static void ExpectSqlError(Action action, params int[] numbers)
    {
        try { action(); }
        catch (SqlException ex) when (numbers.Contains(ex.Number)) { return; }
        throw new InvalidOperationException("Expected SQL refusal.");
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidOperationException("SQL integration assertion failed.");
    }

    private static void Failure<T>(ManagementReadResult<T> result, ManagementReadStatus expected) where T : class =>
        Require(result.Status == expected && result.Value == null);

    private sealed class Actor : IManagementActorContext
    {
        private readonly long _id;
        public Actor(long id) => _id = id;
        public bool TryGetAuthenticatedAccountId(out long accountId) { accountId = _id; return _id > 0; }
    }

    // Minimal relevant columns/SQL types from the existing NosGM EF migration;
    // intentionally not a reconstructed full game database.
    private const string FixtureSchema = @"
CREATE TABLE dbo.Account
(AccountId bigint NOT NULL PRIMARY KEY, [Name] nvarchar(255) NULL, Authority smallint NOT NULL,
 [Password] varchar(255) NULL, Email nvarchar(255) NULL, RegistrationIP nvarchar(45) NULL, VerificationToken nvarchar(32) NULL);
CREATE TABLE dbo.Item (VNum smallint PRIMARY KEY, [Name] nvarchar(255));
CREATE TABLE dbo.[Character]
(CharacterId bigint NOT NULL PRIMARY KEY, AccountId bigint NOT NULL, [Name] nvarchar(255) NULL,
 [Level] tinyint NOT NULL, JobLevel tinyint NOT NULL, HeroLevel tinyint NOT NULL,
 [Class] tinyint NULL, [Gender] tinyint NULL, [Faction] tinyint NULL, [Gold] bigint NULL, [GoldBank] bigint NULL, [Hp] int NULL, [Mp] int NULL, [MapId] smallint NULL, [MapX] smallint NULL, [MapY] smallint NULL, [Reputation] bigint NULL, [Dignity] real NULL, [LevelXp] bigint NULL, [JobLevelXp] bigint NULL, [HeroXp] bigint NULL,
 CONSTRAINT FK_TestCharacterAccount FOREIGN KEY (AccountId) REFERENCES dbo.Account(AccountId));
CREATE TABLE dbo.ItemInstance
(Id uniqueidentifier NOT NULL PRIMARY KEY, CharacterId bigint NOT NULL, [Type] tinyint NOT NULL,
 [Slot] smallint NOT NULL, ItemVNum smallint NOT NULL, Amount int NOT NULL,
 [Rare] smallint NULL, [Upgrade] tinyint NULL, [ShellRarity] smallint NULL, [RuneAmount] tinyint NULL, [DurabilityPoint] int NULL, [SpLevel] tinyint NULL, [SpStoneUpgrade] tinyint NULL, [FairyLevel] smallint NULL, [FireResistance] smallint NULL, [WaterResistance] smallint NULL, [LightResistance] smallint NULL, [DarkResistance] smallint NULL, [DamageMinimum] smallint NULL, [DamageMaximum] smallint NULL,
 CONSTRAINT FK_TestItemCharacter FOREIGN KEY (CharacterId) REFERENCES dbo.[Character](CharacterId));";

    private const string Seed = @"
INSERT dbo.Account (AccountId,[Name],Authority,[Password]) VALUES
(1,'staff-all',2,NULL),(2,'staff-investigation',2,NULL),(3,'staff-no-profile',4,NULL),
(4,'non-staff',0,NULL),(5,'staff-disabled',3,NULL),(6,'staff-security',2,NULL),(7,'staff-admin',3,NULL),
(101,'synthetic-target',0,'synthetic-not-a-real-secret'),(102,'synthetic-other',0,NULL);
INSERT dbo.StaffPermissionProfile (AccountId,PermissionMask,IsEnabled) VALUES
(1,127,1),(2,1,1),(4,127,1),(5,127,0),(6,64,1),(7,127,1);
INSERT dbo.[Character] (CharacterId,AccountId,Name,[Level],JobLevel,HeroLevel) VALUES (1001,101,'synthetic-char',10,5,0),(1002,101,NULL,11,6,1),(2001,102,'other-char',12,7,0),(7001,7,'staff-char',12,7,0);
UPDATE dbo.[Character] SET Gold=9007199254740993 WHERE CharacterId=1001;
INSERT dbo.Item VALUES (13,N'Synthetic item');
INSERT dbo.ItemInstance (Id,CharacterId,[Type],[Slot],ItemVNum,Amount) VALUES
(NEWID(),1001,1,3,12,4),(NEWID(),1001,1,1,13,2),(NEWID(),1001,2,0,14,1),(NEWID(),2001,1,0,15,1);
UPDATE dbo.ItemInstance SET Rare=-1, [Upgrade]=7 WHERE ItemVNum=13;
INSERT dbo.GmCommandAudit (CorrelationId, OccurredAtUtc, AccountId, Authority, CommandHeader, CommandText, RequiredAuthority, Outcome, ChannelId)
VALUES (NEWID(),'2026-01-01T00:00:00',1,2,'synthetic','not-returned',2,1,1),
(NEWID(),'2026-01-02T00:00:00',1,2,'synthetic','not-returned',2,3,1),
(NEWID(),'2026-01-03T00:00:00',2,2,'synthetic','not-returned',2,1,1);";

    private const string Grants = @"
GRANT SELECT ON OBJECT::dbo.[Character] ([Class], [Gender], [Faction], [Gold], [GoldBank], [Hp], [Mp], [MapId], [MapX], [MapY], [Reputation], [Dignity], [LevelXp], [JobLevelXp], [HeroXp]) TO [mgmt_reader];
GRANT SELECT ON OBJECT::dbo.ItemInstance ([Rare], [Upgrade], [ShellRarity], [RuneAmount], [DurabilityPoint], [SpLevel], [SpStoneUpgrade], [FairyLevel], [FireResistance], [WaterResistance], [LightResistance], [DarkResistance], [DamageMinimum], [DamageMaximum]) TO [mgmt_reader];
GRANT SELECT ON OBJECT::dbo.Item (VNum, [Name]) TO [mgmt_reader];
GRANT SELECT ON OBJECT::dbo.BazaarListingOperation (OperationId,BazaarItemId,SellerCharacterId,ItemVNum,AmountBefore,ListedAmount,AmountAfter,Tax,GoldBefore,GoldAfter,CompletedAtUtc) TO [mgmt_reader];
GRANT SELECT ON OBJECT::dbo.BazaarPriceChangeOperation (OperationId,BazaarItemId,SellerCharacterId,ItemVNum,Amount,NewUnitPrice,CompletedAtUtc) TO [mgmt_reader];
GRANT SELECT ON OBJECT::dbo.BazaarPurchaseOperation (OperationId,BazaarItemId,BuyerCharacterId,ItemVNum,UnitPrice,Amount,GoldBefore,GoldAfter,GoldBankBefore,GoldBankAfter,BazaarAmountBefore,BazaarAmountAfter,CompletedAtUtc) TO [mgmt_reader];
GRANT SELECT ON OBJECT::dbo.BazaarRecollectOperation (OperationId,BazaarItemId,SellerCharacterId,ItemVNum,UnitPrice,ListingAmount,RemainingAmount,SoldAmount,Tax,Proceeds,GoldBefore,GoldAfter,CompletedAtUtc) TO [mgmt_reader];
GRANT SELECT ON OBJECT::dbo.TradeOperation (OperationId,FirstCharacterId,SecondCharacterId,FirstGoldBefore,FirstGoldAfter,FirstGoldBankBefore,FirstGoldBankAfter,SecondGoldBefore,SecondGoldAfter,SecondGoldBankBefore,SecondGoldBankAfter,AffectedItemCount,CompletedAtUtc) TO [mgmt_reader];
GRANT SELECT ON OBJECT::dbo.Account (AccountId,[Name],Authority) TO [mgmt_reader];
GRANT SELECT ON OBJECT::dbo.[Character] (CharacterId,AccountId,[Name],[Level],JobLevel,HeroLevel) TO [mgmt_reader];
GRANT SELECT ON OBJECT::dbo.ItemInstance (Id,CharacterId,[Type],[Slot],ItemVNum,Amount) TO [mgmt_reader];
GRANT SELECT ON OBJECT::dbo.StaffPermissionProfile (AccountId,IsEnabled,PermissionMask) TO [mgmt_reader];
GRANT SELECT ON OBJECT::dbo.GmCommandAudit (AuditId,AccountId,OccurredAtUtc,Outcome) TO [mgmt_reader];
GRANT INSERT ON OBJECT::dbo.ManagementReadAudit TO [mgmt_writer];";
}
#endif
