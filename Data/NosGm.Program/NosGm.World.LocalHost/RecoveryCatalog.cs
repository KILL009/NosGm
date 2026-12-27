using System.Data;
using System.Diagnostics;
using Microsoft.Data.SqlClient;

// Called only by the non-listening owner of the run's freshly created catalog.
internal static class RecoveryCatalog
{
    public static async Task HoldCheckpointAsync(string connectionString, long account)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var db = new SqlConnection(connectionString);
        await db.OpenAsync(timeout.Token);
        using var tx = db.BeginTransaction(IsolationLevel.Serializable);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandTimeout = 5;
        cmd.CommandText = @"SELECT [CharacterId] FROM [dbo].[Character] WITH (XLOCK, ROWLOCK, HOLDLOCK, INDEX(1))
            WHERE [CharacterId] = (SELECT [CharacterId] FROM [dbo].[Character] WHERE [AccountId] = @account)
            AND [AccountId] = @account AND [MapId] = 20001 AND [MapX] = 1 AND [MapY] = 0";
        cmd.Parameters.Add("@account", SqlDbType.BigInt).Value = account;
        if (await cmd.ExecuteScalarAsync(timeout.Token) == null)
            throw new InvalidOperationException("Missing confirmed position");
        Signal("LOCKED");

        // Prove the production checkpoint SELECT actually reached this lock.
        // Never log statements, session identifiers or connection details.
        cmd.Parameters.Clear();
        cmd.CommandText = @"SELECT COUNT(*) FROM sys.dm_exec_requests AS r
            CROSS APPLY sys.dm_exec_sql_text(r.sql_handle) AS t
            WHERE r.database_id = DB_ID() AND r.blocking_session_id = @@SPID
              AND r.wait_type LIKE 'LCK_M_%' AND t.text LIKE '%XLOCK%ROWLOCK%HOLDLOCK%'";
        var watch = Stopwatch.StartNew();
        while ((int)await cmd.ExecuteScalarAsync(timeout.Token) != 1)
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException("No waiting checkpoint");
            await Task.Delay(25, timeout.Token);
        }
        Signal("PENDING");
        // Read on a worker because redirected console reads may block synchronously.
        if (await Task.Run(Console.ReadLine).WaitAsync(timeout.Token) != "release")
            throw new InvalidOperationException("Expected checkpoint release");
        tx.Rollback();
        Signal("RELEASED");
    }

    private static void Signal(string marker)
    {
        Console.WriteLine(marker);
        Console.Out.Flush();
    }
}
