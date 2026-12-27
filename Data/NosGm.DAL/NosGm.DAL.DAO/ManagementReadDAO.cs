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
    public sealed class ManagementReadDAO : IManagementReadStore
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
