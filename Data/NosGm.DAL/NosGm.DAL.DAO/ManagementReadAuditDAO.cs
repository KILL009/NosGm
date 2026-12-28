using System;
using System.Data;
using System.Data.Common;
using System.Transactions;
using NosGm.Data.Management;

namespace NosGm.DAL.DAO
{
    /// <summary>Append-only SQL audit adapter, supplied a separate insert-only connection.</summary>
    public sealed class ManagementReadAuditDAO : IManagementReadAuditSink
    {
        private readonly Func<DbConnection> _connectionFactory;

        public ManagementReadAuditDAO(Func<DbConnection> connectionFactory) =>
            _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));

        public void Append(ManagementReadAuditEvent entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            // An ambient transaction could roll back an apparently acknowledged insert later.
            if (Transaction.Current != null)
                throw new InvalidOperationException("Management audit requires an independent autocommit connection.");

            using (DbConnection connection = _connectionFactory())
            {
                if (connection == null || connection.State != ConnectionState.Closed)
                    throw new InvalidOperationException("A new unopened audit connection is required.");
                connection.Open();
                using (DbCommand command = connection.CreateCommand())
                {
                    command.CommandType = CommandType.Text;
                    command.CommandTimeout = 15;
                    command.CommandText = @"
SET IMPLICIT_TRANSACTIONS OFF;
IF @@TRANCOUNT <> 0 THROW 51000, 'Unexpected management audit transaction.', 1;
IF NOT EXISTS (SELECT 1 FROM sys.databases WHERE database_id = DB_ID() AND delayed_durability = 0)
    THROW 51001, 'Management audit requires fully durable commits.', 1;
INSERT INTO [dbo].[ManagementReadAudit]
    (RequestId, Stage, OccurredAtUtc, ActorAccountId, TargetId, Operation, Outcome)
VALUES (@RequestId, @Stage, @OccurredAtUtc, @ActorAccountId, @TargetId, @Operation, @Outcome);
SELECT CAST(@@ROWCOUNT AS int);";
                    Add(command, "@RequestId", DbType.Guid, entry.RequestId);
                    Add(command, "@Stage", DbType.Byte, (byte)entry.Stage);
                    Add(command, "@OccurredAtUtc", DbType.DateTime2, entry.OccurredAtUtc);
                    Add(command, "@ActorAccountId", DbType.Int64, entry.ActorAccountId);
                    Add(command, "@TargetId", DbType.Int64, entry.TargetId);
                    Add(command, "@Operation", DbType.Byte, (byte)entry.Operation);
                    Add(command, "@Outcome", DbType.Byte, entry.Outcome.HasValue ? (object)(byte)entry.Outcome.Value : null);
                    if (!(command.ExecuteScalar() is int inserted) || inserted != 1)
                        throw new InvalidOperationException("Management audit insert was not acknowledged.");
                }
            }
        }

        private static void Add(DbCommand command, string name, DbType type, object value)
        {
            DbParameter parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.DbType = type;
            parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }
    }
}
