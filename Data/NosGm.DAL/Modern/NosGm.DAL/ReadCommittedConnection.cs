using System.Data;
using Microsoft.Data.SqlClient;

namespace NosGm.DAL;

/// <summary>
/// A pooled session can keep the isolation level of an earlier SERIALIZABLE
/// transaction. Restore the default on every open, before any caller uses it.
/// A failed reset fails the open.
/// </summary>
public static class ReadCommittedConnection
{
    public static SqlConnection Create(string connectionString)
    {
        var connection = new SqlConnection(connectionString);
        connection.StateChange += (_, change) =>
        {
            if (change.CurrentState != ConnectionState.Open || change.OriginalState == ConnectionState.Open) return;
            try
            {
                using var reset = connection.CreateCommand();
                reset.CommandText = "SET TRANSACTION ISOLATION LEVEL READ COMMITTED";
                reset.CommandTimeout = 5;
                reset.ExecuteNonQuery();
            }
            catch
            {
                // Open has already changed state. Never hand out an unverified session.
                try { SqlConnection.ClearPool(connection); }
                finally { connection.Close(); }
                throw;
            }
        };
        return connection;
    }
}
