using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Transactions;
using NosGm.DAL.DAO;
using NosGm.Data.Management;
using NosGm.Domain;

internal static class AdapterChecks
{
    public static void StaffProfile()
    {
        using var fixture = new Probe(Table(
            new[] { typeof(short), typeof(bool), typeof(long) }, (short)AuthorityType.ADMIN, true, (long)StaffPermission.Security));
        var result = fixture.Dao.LoadStaffAccess(42);
        Require(result.Authority == AuthorityType.ADMIN && result.ProfileEnabled && result.Permissions == StaffPermission.Security);
        fixture.Verify("INNER JOIN [dbo].[StaffPermissionProfile]", ("@AccountId", DbType.Int64, 42L));
        Require(fixture.Sql.Contains("SELECT a.Authority, p.IsEnabled, p.PermissionMask"));
    }

    public static void AccountProjection()
    {
        using var fixture = new Probe(Table(new[] { typeof(long), typeof(string), typeof(short) }, 12L, "synthetic", (short)0));
        var result = fixture.Dao.FindAccount(12);
        Require(result.AccountId == 12 && result.Name == "synthetic");
        fixture.Verify("SELECT AccountId, [Name], Authority", ("@AccountId", DbType.Int64, 12L));
    }

    public static void CharacterProjection()
    {
        using var fixture = new Probe(Table(
            new[] { typeof(long), typeof(long), typeof(string), typeof(byte), typeof(byte), typeof(byte) },
            7L, 12L, DBNull.Value, (byte)10, (byte)4, (byte)1));
        var result = fixture.Dao.FindCharacter(7);
        Require(result.CharacterId == 7 && result.AccountId == 12 && result.Name == null && result.HeroLevel == 1);
        fixture.Verify("WHERE CharacterId = @CharacterId", ("@CharacterId", DbType.Int64, 7L));
    }

    public static void CharacterPaging()
    {
        using var fixture = new Probe(Table(
            new[] { typeof(long), typeof(long), typeof(string), typeof(byte), typeof(byte), typeof(byte) },
            7L, 12L, "synthetic", (byte)10, (byte)4, (byte)1));
        var result = fixture.Dao.ListCharacters(12, 3, 11);
        Require(result.Count == 1 && result[0].AccountId == 12);
        fixture.Verify("WHERE AccountId = @AccountId", ("@AccountId", DbType.Int64, 12L),
            ("@Offset", DbType.Int32, 3), ("@Take", DbType.Int32, 11));
        Require(fixture.Sql.Contains("ORDER BY CharacterId"));
    }

    public static void InventoryProjection()
    {
        var itemId = Guid.NewGuid();
        using var fixture = new Probe(Table(
            new[] { typeof(Guid), typeof(long), typeof(byte), typeof(short), typeof(short), typeof(int) },
            itemId, 7L, (byte)InventoryType.Main, (short)3, (short)12, 4));
        var result = fixture.Dao.ListInventory(7, InventoryType.Main, 0, 101);
        Require(result.Count == 1 && result[0].Id == itemId && result[0].Amount == 4 && result[0].Type == InventoryType.Main);
        fixture.Verify("WHERE CharacterId = @CharacterId AND [Type] = @Type",
            ("@CharacterId", DbType.Int64, 7L), ("@Type", DbType.Byte, (byte)InventoryType.Main),
            ("@Offset", DbType.Int32, 0), ("@Take", DbType.Int32, 101));
        Require(fixture.Sql.Contains("ORDER BY [Slot], Id"));
    }

    public static void AuditProjection()
    {
        using var fixture = new Probe(Table(new[] { typeof(long), typeof(long), typeof(DateTime), typeof(byte) },
            1L, 12L, new DateTime(2026, 1, 1), (byte)GmCommandAuditOutcome.Denied));
        var result = fixture.Dao.ListAudit(12, 2, 20);
        Require(result.Count == 1 && result[0].Outcome == GmCommandAuditOutcome.Denied &&
            result[0].OccurredAtUtc.Kind == DateTimeKind.Utc);
        fixture.Verify("SELECT AuditId, AccountId, OccurredAtUtc, Outcome", ("@AccountId", DbType.Int64, 12L),
            ("@Offset", DbType.Int32, 2), ("@Take", DbType.Int32, 20));
        Require(fixture.Sql.Contains("ORDER BY OccurredAtUtc DESC, AuditId DESC"));
    }

    public static void BoundsAndFailures()
    {
        using var fixture = new Probe(Table(new[] { typeof(long) }, 1L));
        Expect<ArgumentOutOfRangeException>(() => fixture.Dao.ListCharacters(1, -1, 1));
        Expect<ArgumentOutOfRangeException>(() => fixture.Dao.ListAudit(1, 0, 102));
        Expect<ArgumentOutOfRangeException>(() => fixture.Dao.ListInventory(1, (InventoryType)255, 0, 1));
        Require(fixture.OpenCount == 0);
        fixture.ThrowRead = true;
        Expect<InvalidOperationException>(() => fixture.Dao.FindAccount(12));
        Require(fixture.ConnectionDisposed && fixture.CommandDisposed);
    }

    public static void AuditWriter()
    {
        using var probe = new Probe(Table(new[] { typeof(long) }, 1L));
        var sink = new ManagementReadAuditDAO(() => new Connection(probe));
        var entry = new ManagementReadAuditEvent(Guid.NewGuid(), ManagementReadAuditStage.Started,
            DateTime.UtcNow, null, null, ManagementReadOperation.Account, null);
        sink.Append(entry);
        Require(probe.OpenCount == 1 && probe.ConnectionDisposed && probe.CommandDisposed &&
            probe.ScalarCalls == 1 && probe.Sql.Contains("INSERT INTO [dbo].[ManagementReadAudit]") &&
            probe.Sql.Contains("SET IMPLICIT_TRANSACTIONS OFF") && probe.Sql.Contains("@@TRANCOUNT") && probe.Sql.Contains("delayed_durability = 0"));
        var expected = new (string Name, DbType Type, object Value)[]
        {
            ("@RequestId", DbType.Guid, entry.RequestId), ("@Stage", DbType.Byte, (byte)1),
            ("@OccurredAtUtc", DbType.DateTime2, entry.OccurredAtUtc), ("@ActorAccountId", DbType.Int64, DBNull.Value),
            ("@TargetId", DbType.Int64, DBNull.Value), ("@Operation", DbType.Byte, (byte)1),
            ("@Outcome", DbType.Byte, DBNull.Value)
        };
        Require(probe.Parameters.Count == expected.Length);
        for (int i = 0; i < expected.Length; i++)
            Require(probe.Parameters[i].ParameterName == expected[i].Name &&
                probe.Parameters[i].DbType == expected[i].Type && Equals(probe.Parameters[i].Value, expected[i].Value));
    }

    public static void AuditWriterFailsClosed()
    {
        using var probe = new Probe(Table(new[] { typeof(long) }, 1L));
        var sink = new ManagementReadAuditDAO(() => new Connection(probe));
        var entry = new ManagementReadAuditEvent(Guid.NewGuid(), ManagementReadAuditStage.Completed,
            DateTime.UtcNow, 42, 101, ManagementReadOperation.Account, ManagementReadStatus.Forbidden);
        using (var scope = new TransactionScope())
        {
            Expect<InvalidOperationException>(() => sink.Append(entry));
            Require(probe.OpenCount == 0);
        }
        probe.ScalarResult = 0;
        Expect<InvalidOperationException>(() => sink.Append(entry));
        Require(probe.ConnectionDisposed && probe.CommandDisposed);
        probe.ThrowScalar = true;
        Expect<InvalidOperationException>(() => sink.Append(entry));
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private static DataTable Table(Type[] types, params object[] values)
    {
        var table = new DataTable();
        for (int i = 0; i < types.Length; i++) table.Columns.Add("c" + i, types[i]);
        table.Rows.Add(values);
        return table;
    }

    private static void Require(bool valid)
    {
        if (!valid) throw new InvalidOperationException("SQL adapter contract assertion failed.");
    }

    private sealed class Probe : IDisposable
    {
        public readonly ManagementReadDAO Dao;
        public readonly DataTable Data;
        public string Sql;
        public List<DbParameter> Parameters;
        public int OpenCount, ScalarCalls;
        public object ScalarResult = 1;
        public bool ThrowScalar;
        public bool ConnectionDisposed, CommandDisposed, ThrowRead;
        public Probe(DataTable data)
        {
            Data = data; Dao = new ManagementReadDAO(() => new Connection(this));
        }

        public void Verify(string expected, params (string Name, DbType Type, object Value)[] parameters)
        {
            Require(OpenCount == 1 && ConnectionDisposed && CommandDisposed);
            Require(Sql.TrimStart().StartsWith("SELECT ", StringComparison.Ordinal) && Sql.Contains(expected));
            Require(!Sql.Contains("SELECT *") && !Sql.Contains("Password") && !Sql.Contains("CommandText") &&
                !Sql.Contains("IpAddress") && !Sql.Contains("VerificationToken"));
            Require(Parameters.Count == parameters.Length);
            for (int i = 0; i < parameters.Length; i++)
                Require(Parameters[i].ParameterName == parameters[i].Name && Parameters[i].DbType == parameters[i].Type &&
                    Equals(Parameters[i].Value, parameters[i].Value));
        }

        public void Dispose() => Data.Dispose();
    }

    private sealed class Connection : DbConnection
    {
        private readonly Probe _probe;
        private ConnectionState _state;
        public Connection(Probe probe) => _probe = probe;
        public override string ConnectionString { get; set; }
        public override string Database => "synthetic";
        public override string DataSource => "synthetic";
        public override string ServerVersion => "synthetic";
        public override ConnectionState State => _state;
        public override void Open() { _probe.OpenCount++; _state = ConnectionState.Open; }
        public override void Close() => _state = ConnectionState.Closed;
        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        protected override DbTransaction BeginDbTransaction(System.Data.IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => new Command(_probe, this);
        protected override void Dispose(bool disposing) { if (disposing) { Close(); _probe.ConnectionDisposed = true; } base.Dispose(disposing); }
    }

    private sealed class Command : DbCommand
    {
        private readonly Probe _probe;
        private readonly ParameterCollection _parameters = new ParameterCollection();
        public Command(Probe probe, DbConnection connection) { _probe = probe; DbConnection = connection; }
        public override string CommandText { get; set; }
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection DbConnection { get; set; }
        protected override DbTransaction DbTransaction { get; set; }
        protected override DbParameterCollection DbParameterCollection => _parameters;
        public override void Cancel() => throw new NotSupportedException();
        public override int ExecuteNonQuery() => throw new InvalidOperationException("Mutations not permitted.");
        public override object ExecuteScalar()
        {
            Require(CommandType == CommandType.Text && CommandTimeout == 15);
            _probe.Sql = CommandText; _probe.Parameters = _parameters.Cast<DbParameter>().ToList();
            _probe.ScalarCalls++;
            if (_probe.ThrowScalar) throw new InvalidOperationException("Synthetic audit SQL failure.");
            return _probe.ScalarResult;
        }
        public override void Prepare() => throw new NotSupportedException();
        protected override DbParameter CreateDbParameter() => new Parameter();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            Require(CommandType == CommandType.Text && CommandTimeout == 15 && behavior == CommandBehavior.SingleResult);
            _probe.Sql = CommandText; _probe.Parameters = _parameters.Cast<DbParameter>().ToList();
            if (_probe.ThrowRead) throw new InvalidOperationException("Synthetic SQL failure.");
            return _probe.Data.CreateDataReader();
        }
        protected override void Dispose(bool disposing) { if (disposing) _probe.CommandDisposed = true; base.Dispose(disposing); }
    }

    private sealed class Parameter : DbParameter
    {
        public override DbType DbType { get; set; }
        public override ParameterDirection Direction { get; set; } = ParameterDirection.Input;
        public override bool IsNullable { get; set; }
        public override string ParameterName { get; set; }
        public override string SourceColumn { get; set; }
        public override object Value { get; set; }
        public override bool SourceColumnNullMapping { get; set; }
        public override int Size { get; set; }
        public override void ResetDbType() { }
    }

    private sealed class ParameterCollection : DbParameterCollection
    {
        private readonly List<DbParameter> _items = new List<DbParameter>();
        public override int Count => _items.Count;
        public override object SyncRoot => ((ICollection)_items).SyncRoot;
        public override int Add(object value) { _items.Add((DbParameter)value); return Count - 1; }
        public override void AddRange(Array values) { foreach (object value in values) Add(value); }
        public override void Clear() => _items.Clear();
        public override bool Contains(object value) => _items.Contains((DbParameter)value);
        public override bool Contains(string value) => IndexOf(value) >= 0;
        public override void CopyTo(Array array, int index) => ((ICollection)_items).CopyTo(array, index);
        public override IEnumerator GetEnumerator() => _items.GetEnumerator();
        public override int IndexOf(object value) => _items.IndexOf((DbParameter)value);
        public override int IndexOf(string parameterName) => _items.FindIndex(p => p.ParameterName == parameterName);
        public override void Insert(int index, object value) => _items.Insert(index, (DbParameter)value);
        public override void Remove(object value) => _items.Remove((DbParameter)value);
        public override void RemoveAt(int index) => _items.RemoveAt(index);
        public override void RemoveAt(string parameterName) => RemoveAt(IndexOf(parameterName));
        protected override DbParameter GetParameter(int index) => _items[index];
        protected override DbParameter GetParameter(string parameterName) => GetParameter(IndexOf(parameterName));
        protected override void SetParameter(int index, DbParameter value) => _items[index] = value;
        protected override void SetParameter(string parameterName, DbParameter value) => SetParameter(IndexOf(parameterName), value);
    }
}
