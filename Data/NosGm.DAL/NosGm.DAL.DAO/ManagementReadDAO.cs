using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using NosGm.Data.Management;
using NosGm.Domain;

namespace NosGm.DAL.DAO
{
    /// <summary>
    /// SQL Server read adapter for the existing schema. Explicitly supplied, fresh
    /// connections avoid EF database initialization and implicit schema creation.
    /// </summary>
    public sealed class ManagementReadDAO : IManagementReadStore, IEconomyHistoryStore, IManagementNameLookup, IManagementDetails
    {
        private readonly Func<DbConnection> _connectionFactory;

        // Factory must supply a new, unopened SQL Server connection for each query.
        // The trusted host owns configuration/credentials, ideally read-only.
        public ManagementReadDAO(Func<DbConnection> connectionFactory) =>
            _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));

        public ManagementStaffAccess LoadStaffAccess(long actorId) =>
            Query(@"
SELECT a.Authority, p.IsEnabled, p.PermissionMask
FROM [dbo].[Account] AS a
INNER JOIN [dbo].[StaffPermissionProfile] AS p ON p.AccountId = a.AccountId
WHERE a.AccountId = @AccountId;",
                r => new ManagementStaffAccess((AuthorityType)r.GetInt16(0), r.GetBoolean(1),
                    (StaffPermission)r.GetInt64(2)),
                ("@AccountId", DbType.Int64, actorId)).SingleOrDefault();

        public long ResolveName(string name, bool character)
        {
            var ids = Query(character
                ? "SELECT TOP (2) CharacterId FROM dbo.[Character] WHERE [Name] = @Name"
                : "SELECT TOP (2) AccountId FROM dbo.Account WHERE [Name] = @Name",
                r => r.GetInt64(0), ("@Name", DbType.String, name)).ToArray();
            return ids.Length == 1 ? ids[0] : 0;
        }

        public ManagementAccount FindAccount(long accountId) =>
            Query(@"
SELECT AccountId, [Name], Authority
FROM [dbo].[Account] WHERE AccountId = @AccountId;",
                r => new ManagementAccount(r.GetInt64(0), ReadName(r, 1), (AuthorityType)r.GetInt16(2)),
                ("@AccountId", DbType.Int64, accountId)).SingleOrDefault();

        public ManagementCharacter FindCharacter(long characterId) =>
            Query(@"
SELECT CharacterId, AccountId, [Name], [Level], JobLevel, HeroLevel
FROM [dbo].[Character] WHERE CharacterId = @CharacterId;",
                ReadCharacter, ("@CharacterId", DbType.Int64, characterId)).SingleOrDefault();

        public IReadOnlyList<ManagementCharacter> ListCharacters(long accountId, int offset, int take)
        {
            ValidateBounds(offset, take);
            return Query(@"
SELECT CharacterId, AccountId, [Name], [Level], JobLevel, HeroLevel
FROM [dbo].[Character] WHERE AccountId = @AccountId
ORDER BY CharacterId
OFFSET @Offset ROWS FETCH NEXT @Take ROWS ONLY;",
                ReadCharacter, ("@AccountId", DbType.Int64, accountId),
                ("@Offset", DbType.Int32, offset), ("@Take", DbType.Int32, take));
        }

        public IReadOnlyList<ManagementInventoryItem> ListInventory(long characterId, InventoryType type, int offset, int take)
        {
            ValidateBounds(offset, take);
            if (!Enum.IsDefined(typeof(InventoryType), type)) throw new ArgumentOutOfRangeException(nameof(type));
            return Query(@"
SELECT Id, CharacterId, [Type], [Slot], ItemVNum, Amount
FROM [dbo].[ItemInstance]
WHERE CharacterId = @CharacterId AND [Type] = @Type
ORDER BY [Slot], Id
OFFSET @Offset ROWS FETCH NEXT @Take ROWS ONLY;",
                r => new ManagementInventoryItem(r.GetGuid(0), r.GetInt64(1), (InventoryType)r.GetByte(2),
                    r.GetInt16(3), r.GetInt16(4), r.GetInt32(5)),
                ("@CharacterId", DbType.Int64, characterId), ("@Type", DbType.Byte, (byte)type),
                ("@Offset", DbType.Int32, offset), ("@Take", DbType.Int32, take));
        }

        // Only fixed SELECT lists reach this projection. Numeric strings preserve bigint precision.
        private static IReadOnlyDictionary<string, string> Fields(DbDataReader reader, int first)
        {
            var result = new Dictionary<string, string>();
            for (int i = first; i < reader.FieldCount; i++)
                result.Add(reader.GetName(i), reader.IsDBNull(i) ? null :
                    Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture));
            return result;
        }

        public CharacterSheet Sheet(long id) => Query(@"
SELECT CharacterId, AccountId, [Class], [Gender], [Faction], [Gold], [GoldBank], [Hp], [Mp], [MapId], [MapX], [MapY], [Reputation], [Dignity], [LevelXp], [JobLevelXp], [HeroXp]
FROM dbo.[Character] WHERE CharacterId = @Id;",
            r => new CharacterSheet { CharacterId = r.GetInt64(0), AccountId = r.GetInt64(1), Fields = Fields(r, 2) },
            ("@Id", DbType.Int64, id)).SingleOrDefault();

        public IReadOnlyList<EquipmentRow> Equipment(long id, InventoryType type, int offset, int take)
        {
            ValidateBounds(offset, take);
            if (!Enum.IsDefined(typeof(InventoryType), type)) throw new ArgumentOutOfRangeException(nameof(type));
            return Query(@"
SELECT i.Id, i.CharacterId, i.[Type], i.[Slot], i.ItemVNum, i.Amount, LEFT(t.[Name], 120) AS ItemName,
       i.[Rare], i.[Upgrade], i.[ShellRarity], i.[RuneAmount], i.[DurabilityPoint], i.[SpLevel], i.[SpStoneUpgrade], i.[FairyLevel], i.[FireResistance], i.[WaterResistance], i.[LightResistance], i.[DarkResistance], i.[DamageMinimum], i.[DamageMaximum]
FROM dbo.ItemInstance i LEFT JOIN dbo.Item t ON t.VNum = i.ItemVNum
WHERE i.CharacterId = @Id AND i.[Type] = @Type
ORDER BY i.[Slot], i.Id OFFSET @Offset ROWS FETCH NEXT @Take ROWS ONLY;",
                r => new EquipmentRow { Id = r.GetGuid(0), CharacterId = r.GetInt64(1), Type = (InventoryType)r.GetByte(2),
                    Slot = r.GetInt16(3), ItemVNum = r.GetInt16(4), Amount = r.GetInt32(5), Fields = Fields(r, 6) },
                ("@Id", DbType.Int64, id), ("@Type", DbType.Byte, (byte)type),
                ("@Offset", DbType.Int32, offset), ("@Take", DbType.Int32, take));
        }

        public IReadOnlyList<ManagementAuditEntry> ListAudit(long accountId, int offset, int take)
        {
            ValidateBounds(offset, take);
            // Never fetch raw command text, IP, session ID, or failure details.
            return Query(@"
SELECT AuditId, AccountId, OccurredAtUtc, Outcome
FROM [dbo].[GmCommandAudit]
WHERE AccountId = @AccountId
ORDER BY OccurredAtUtc DESC, AuditId DESC
OFFSET @Offset ROWS FETCH NEXT @Take ROWS ONLY;",
                r => new ManagementAuditEntry(r.GetInt64(0), r.GetInt64(1),
                    DateTime.SpecifyKind(r.GetDateTime(2), DateTimeKind.Utc), (GmCommandAuditOutcome)r.GetByte(3)),
                ("@AccountId", DbType.Int64, accountId), ("@Offset", DbType.Int32, offset),
                ("@Take", DbType.Int32, take));
        }

        public IReadOnlyList<EconomyEntry> EconomyHistory(long characterId, int offset, int take)
        {
            ValidateBounds(offset, take);
            return Query(@"
WITH history AS (
 SELECT OperationId, CompletedAtUtc, 'Trade' AS Kind,
   CAST(CASE WHEN FirstCharacterId=@id THEN FirstGoldAfter ELSE SecondGoldAfter END AS decimal(24,0))
     - CASE WHEN FirstCharacterId=@id THEN FirstGoldBefore ELSE SecondGoldBefore END AS GoldDelta,
   CAST(CASE WHEN FirstCharacterId=@id THEN FirstGoldBankAfter ELSE SecondGoldBankAfter END AS decimal(24,0))
     - CASE WHEN FirstCharacterId=@id THEN FirstGoldBankBefore ELSE SecondGoldBankBefore END AS BankDelta,
   CAST(NULL AS bigint) AS ListingId, CAST(NULL AS smallint) AS ItemVNum, AffectedItemCount AS Amount,
   CASE WHEN FirstCharacterId=SecondCharacterId OR AffectedItemCount<0 THEN 'InvalidTrade'
     WHEN CAST(FirstGoldAfter AS decimal(24,0))-FirstGoldBefore+FirstGoldBankAfter-FirstGoldBankBefore
       +SecondGoldAfter-SecondGoldBefore+SecondGoldBankAfter-SecondGoldBankBefore<>0 THEN 'GoldMismatch' END AS Signal
 FROM dbo.TradeOperation WHERE FirstCharacterId=@id OR SecondCharacterId=@id
 UNION ALL
 SELECT OperationId,CompletedAtUtc,'Listing',CAST(GoldAfter AS decimal(24,0))-GoldBefore,NULL,BazaarItemId,ItemVNum,ListedAmount,
   CASE WHEN ListedAmount<=0 OR AmountBefore-ListedAmount<>AmountAfter THEN 'StockMismatch'
        WHEN CAST(GoldBefore AS decimal(24,0))-GoldAfter<>Tax THEN 'GoldMismatch' END
 FROM dbo.BazaarListingOperation WHERE SellerCharacterId=@id
 UNION ALL
 SELECT OperationId,CompletedAtUtc,'Purchase',CAST(GoldAfter AS decimal(24,0))-GoldBefore,
   CAST(GoldBankAfter AS decimal(24,0))-GoldBankBefore,BazaarItemId,ItemVNum,Amount,
   CASE WHEN Amount<=0 OR BazaarAmountBefore-Amount<>BazaarAmountAfter THEN 'StockMismatch'
        WHEN CAST(GoldBefore AS decimal(24,0))-GoldAfter+GoldBankBefore-GoldBankAfter<>CAST(UnitPrice AS decimal(24,0))*Amount THEN 'GoldMismatch' END
 FROM dbo.BazaarPurchaseOperation WHERE BuyerCharacterId=@id
 UNION ALL
 SELECT OperationId,CompletedAtUtc,'PriceChange',NULL,NULL,BazaarItemId,ItemVNum,Amount,
   CASE WHEN NewUnitPrice<0 THEN 'InvalidPrice' END
 FROM dbo.BazaarPriceChangeOperation WHERE SellerCharacterId=@id
 UNION ALL
 SELECT OperationId,CompletedAtUtc,'Recollect',CAST(GoldAfter AS decimal(24,0))-GoldBefore,NULL,BazaarItemId,ItemVNum,SoldAmount,
   CASE WHEN ListingAmount-RemainingAmount<>SoldAmount THEN 'StockMismatch'
        WHEN CAST(GoldAfter AS decimal(24,0))-GoldBefore<>Proceeds OR
             CAST(UnitPrice AS decimal(24,0))*SoldAmount-Tax<>Proceeds THEN 'GoldMismatch' END
 FROM dbo.BazaarRecollectOperation WHERE SellerCharacterId=@id
)
SELECT OperationId,CompletedAtUtc,Kind,GoldDelta,BankDelta,ListingId,ItemVNum,Amount,Signal
FROM history ORDER BY CompletedAtUtc DESC, OperationId, Kind
OFFSET @offset ROWS FETCH NEXT @take ROWS ONLY;",
                r => new EconomyEntry {
                    OperationId = r.GetGuid(0), CompletedAtUtc = DateTime.SpecifyKind(r.GetDateTime(1), DateTimeKind.Utc),
                    Kind = r.GetString(2), GoldDelta = r.IsDBNull(3) ? (decimal?)null : r.GetDecimal(3),
                    BankDelta = r.IsDBNull(4) ? (decimal?)null : r.GetDecimal(4),
                    ListingId = r.IsDBNull(5) ? (long?)null : r.GetInt64(5),
                    ItemVNum = r.IsDBNull(6) ? (short?)null : r.GetInt16(6), Amount = r.GetInt32(7),
                    Signal = r.IsDBNull(8) ? null : r.GetString(8)
                }, ("@id", DbType.Int64, characterId), ("@offset", DbType.Int32, offset), ("@take", DbType.Int32, take));
        }

        private List<T> Query<T>(string sql, Func<DbDataReader, T> project,
            params (string Name, DbType Type, object Value)[] parameters)
        {
            using (DbConnection connection = _connectionFactory())
            {
                if (connection == null || connection.State != ConnectionState.Closed)
                    throw new InvalidOperationException("A new unopened management connection is required.");
                connection.Open();
                using (DbCommand command = connection.CreateCommand())
                {
                    command.CommandType = CommandType.Text;
                    command.CommandText = sql;
                    command.CommandTimeout = 15;
                    foreach (var parameter in parameters)
                    {
                        DbParameter dbParameter = command.CreateParameter();
                        dbParameter.ParameterName = parameter.Name;
                        dbParameter.DbType = parameter.Type;
                        dbParameter.Value = parameter.Value;
                        command.Parameters.Add(dbParameter);
                    }

                    using (DbDataReader reader = command.ExecuteReader(CommandBehavior.SingleResult))
                    {
                        var rows = new List<T>();
                        while (reader.Read()) rows.Add(project(reader));
                        return rows;
                    }
                }
            }
        }

        private static ManagementCharacter ReadCharacter(DbDataReader r) =>
            new ManagementCharacter(r.GetInt64(0), r.GetInt64(1), ReadName(r, 2),
                r.GetByte(3), r.GetByte(4), r.GetByte(5));

        private static string ReadName(DbDataReader r, int column) =>
            r.IsDBNull(column) ? null : r.GetString(column);

        private static void ValidateBounds(int offset, int take)
        {
            // Service fetches one extra row to determine HasMore.
            if (offset < 0 || offset > 10000 || take < 1 || take > 101)
                throw new ArgumentOutOfRangeException("page");
        }
    }
}
