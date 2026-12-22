using System;
using System.Data;
using System.Data.Entity;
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

    public async Task<bool> SaveAsync(long account, long id, short mapId, short oldX, short oldY,
        short x, short y, Func<CancellationToken, Task<bool>> confirmLease, CancellationToken token)
    {
        if (account <= 0 || id <= 0 || mapId <= 0 || x < 0 || y < 0 || confirmLease == null) return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var ct = timeout.Token;
        try
        {
            using var db = _createContext();
            db.Database.CommandTimeout = 5;
            using var tx = db.Database.BeginTransaction(IsolationLevel.Serializable);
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
            tx.Commit();
            return true;
        }
        catch (Exception)
        {
            // Caller closes and releases once. Never retry an uncertain commit.
            return false;
        }
    }
}
