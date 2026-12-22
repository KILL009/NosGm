using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Data.Entity;
using System.Data.Entity.Core;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NosGm.DAL.EF;
using NosGm.Domain;

namespace NosGm.DAL;

// Fixed-catalog, detached navigation manifests. No game-state writes or
// client-supplied identifiers; the host must authorize admission and activation.
public readonly record struct WorldMonsterSpawn(int Id, short DefinitionId, short X, short Y,
    bool Moving, bool Hostile, byte BaseSpeed);
public readonly record struct WorldOwnedCompanion(long Id, short DefinitionId, MateType Kind, byte BaseSpeed);
public sealed record WorldEntityMapManifest(WorldMapDefinition Map, IReadOnlyList<WorldMonsterSpawn> Spawns);

public sealed class WorldEntityReader
{
    public const int MaximumSpawns = 1024;
    private readonly Func<NosGmContext> _create;
    internal WorldEntityReader(Func<NosGmContext> create) => _create = create;

    public async Task<WorldEntityMapManifest> ReadMapAsync(short mapId, CancellationToken token)
    {
        if (mapId <= 0 || token.IsCancellationRequested) return null;
        try
        {
            using var db = _create();
            using var tx = db.Database.BeginTransaction(IsolationLevel.Serializable);
            var map = await db.Map.AsNoTracking().Where(m => m.MapId == mapId)
                .Select(m => new { m.MapId, m.GridMapId, m.Name, m.Music, m.Data })
                .SingleOrDefaultAsync(token).ConfigureAwait(false);
            if (map == null || map.Data == null || map.Data.Length < 4) return null;
            int width = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(map.Data);
            int height = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(map.Data.AsSpan(2));
            if (width <= 0 || height <= 0 || map.Data.Length < 4 + width * height) return null;
            var terrain = new WorldMapDefinition(map.MapId, map.GridMapId, map.Name, map.Music, map.Data);
            var rows = await db.MapMonster.AsNoTracking().Where(m => m.MapId == mapId && !m.IsDisabled)
                .OrderBy(m => m.MapMonsterId).Take(MaximumSpawns + 1)
                .Select(m => new { m.MapMonsterId, m.MonsterVNum, m.MapX, m.MapY, m.IsMoving,
                    m.NpcMonster.IsHostile, m.NpcMonster.Speed })
                .ToArrayAsync(token).ConfigureAwait(false);
            if (rows.Length > MaximumSpawns || rows.Any(m => m.MapMonsterId <= 0 || m.MonsterVNum <= 0 ||
                !terrain.CanEnter(m.MapX, m.MapY))) return null;
            var spawns = rows.Select(m => new WorldMonsterSpawn(m.MapMonsterId, m.MonsterVNum,
                m.MapX, m.MapY, m.IsMoving, m.IsHostile, m.Speed)).ToArray();
            token.ThrowIfCancellationRequested();
            tx.Commit();
            token.ThrowIfCancellationRequested();
            return new(terrain, Array.AsReadOnly(spawns));
        }
        catch (Exception ex) when (ex is DbException || ex is EntityException ||
            ex is InvalidOperationException || ex is OperationCanceledException) { return null; }
    }

    // Only currently selected, living companions. At most one of each
    // kind; an inconsistent active roster fails closed rather than guessing.
    public async Task<IReadOnlyList<WorldOwnedCompanion>> ReadCompanionsAsync(long accountId,
        byte slot, long characterId, short mapId, CancellationToken token)
    {
        if (accountId <= 0 || characterId <= 0 || mapId <= 0 || token.IsCancellationRequested) return null;
        try
        {
            using var db = _create();
            using var tx = db.Database.BeginTransaction(IsolationLevel.Serializable);
            var identity = WorldEntryIdentityReader.ResolveCharacterBySlot(db, accountId, slot);
            if (identity.Status != WorldEntryIdentityStatus.Success || identity.CharacterId != characterId ||
                identity.AccountId != accountId) return null;
            if (!await db.Character.AsNoTracking().AnyAsync(c => c.CharacterId == characterId &&
                c.AccountId == accountId && c.MapId == mapId, token).ConfigureAwait(false)) return null;
            var rows = await db.Mate.AsNoTracking().Where(m => m.CharacterId == characterId && m.IsTeamMember && m.Hp > 0)
                .OrderBy(m => m.MateId).Take(3)
                .Select(m => new { m.MateId, m.NpcMonsterVNum, m.MateType, m.NpcMonster.Speed })
                .ToArrayAsync(token).ConfigureAwait(false);
            if (rows.Length > 2 || rows.Any(m => m.MateId <= 0 || m.NpcMonsterVNum <= 0 ||
                    (m.MateType != MateType.Pet && m.MateType != MateType.Partner)) ||
                rows.Select(m => m.MateType).Distinct().Count() != rows.Length) return null;
            token.ThrowIfCancellationRequested();
            tx.Commit();
            token.ThrowIfCancellationRequested();
            return Array.AsReadOnly(rows.Select(m => new WorldOwnedCompanion(m.MateId,
                m.NpcMonsterVNum, m.MateType, m.Speed)).ToArray());
        }
        catch (Exception ex) when (ex is DbException || ex is EntityException ||
            ex is InvalidOperationException || ex is OperationCanceledException) { return null; }
    }
}
