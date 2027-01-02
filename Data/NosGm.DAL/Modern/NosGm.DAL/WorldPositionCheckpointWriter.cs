using System;
using System.Data;
using System.Data.Entity;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NosGm.DAL.EF;
using NosGm.Domain;

namespace NosGm.DAL;

/// <summary>
/// Writes only the base-map coordinates of an already selected character.
/// The trusted host confirms the exact lease after obtaining the SQL row lock.
/// This serializes an old checkpoint with a new bootstrap read on this catalog.
/// </summary>
public sealed class WorldPositionCheckpointWriter
{
    private readonly Func<NosGmContext> _createContext;
    internal WorldPositionCheckpointWriter(Func<NosGmContext> createContext) => _createContext = createContext;

    public Task<bool> SaveAsync(long account, long id, short mapId, short oldX, short oldY,
        short x, short y, Func<CancellationToken, Task<bool>> confirmLease, CancellationToken token)
        => SaveAsync(account, id, mapId, oldX, oldY, x, y, confirmLease, token, null);

    public async Task<bool> SaveAsync(long account, long id, short mapId, short oldX, short oldY,
        short x, short y, Func<CancellationToken, Task<bool>> confirmLease, CancellationToken token,
        // Optional timing only: 0 = open and begin, 1 = commit; value is the start timestamp.
        Action<int, long> trace)
    {
        if (account <= 0 || id <= 0 || mapId <= 0 || x < 0 || y < 0 || confirmLease == null) return false;
        void Observe(int stage, long start)
        {
            try { trace?.Invoke(stage, start); }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError("Checkpoint timing failed ({0})", ex.GetType().Name);
            }
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var ct = timeout.Token;
        try
        {
            using var db = _createContext();
            db.Database.CommandTimeout = 5;
            long opening = trace == null ? 0 : Stopwatch.GetTimestamp();
            using var tx = db.Database.BeginTransaction(IsolationLevel.Serializable);
            Observe(0, opening);
            // The CAS also rejects administrative relocations and previous
            // uncertain commits. Keep the exclusive lock through confirmation
            // and commit so a newer bootstrap cannot read across the write.
            long locked = await db.Database.SqlQuery<long>(
                "SELECT [CharacterId] FROM [dbo].[Character] WITH (XLOCK, ROWLOCK, HOLDLOCK, INDEX(1)) " +
                "WHERE [CharacterId]=@p0 AND [AccountId]=@p1 AND [State]=@p2 " +
                "AND [MapId]=@p3 AND [MapX]=@p4 AND [MapY]=@p5",
                id, account, (byte)CharacterState.Active, mapId, oldX, oldY)
                .SingleOrDefaultAsync(ct).ConfigureAwait(false);
            if (locked != id) return false;

            var grid = await db.Map.AsNoTracking().Where(m => m.MapId == mapId)
                .Select(m => m.Data).SingleOrDefaultAsync(ct).ConfigureAwait(false);
            if (!WorldSpawn.CanEnter(grid, x, y)) return false;

            // A failed, expired or ambiguous authority confirmation rolls back.
            if (!await confirmLease(ct).ConfigureAwait(false)) return false;
            ct.ThrowIfCancellationRequested();
            var character = await db.Character.SingleAsync(c => c.CharacterId == id, ct).ConfigureAwait(false);
            character.MapX = x;
            character.MapY = y;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            long committing = trace == null ? 0 : Stopwatch.GetTimestamp();
            tx.Commit();
            Observe(1, committing);
            return true;
        }
        catch (Exception)
        {
            // Caller closes and releases once. Never retry an uncertain commit.
            return false;
        }
    }
}
