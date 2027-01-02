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

namespace NosGm.DAL
{
    internal static class WorldSpawn
    {
        // Same row order as Map and terrain rules as GridPos.IsWalkable.
        // The signed Int16 dimensions keep all offset arithmetic within Int32.
        internal static bool CanEnter(byte[] data, short x, short y)
        {
            if (data == null || data.Length < 4 || x < 0 || y < 0) return false;
            int width = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(data);
            int height = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(2));
            if (x >= width || y >= height || data.Length < 4 + width * height) return false;
            return data[4 + y * width + x] is 0 or 2 or >= 16 and <= 19;
        }
    }

    // Detached, read-only initialization manifest. In particular, stored
    // inventory location is NOT a grant of ownership, usability or trade authority.
    public sealed record WorldMapDefinition(short MapId, short GridMapId, string Name, int Music)
    {
        private readonly byte[] _terrain;

        internal WorldMapDefinition(short mapId, short gridMapId, string name, int music, byte[] terrain)
            : this(mapId, gridMapId, name, music)
        {
            _terrain = terrain;
            TerrainVersion = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(terrain));
        }

        public string TerrainVersion { get; }

        public bool CanEnter(short x, short y) => WorldSpawn.CanEnter(_terrain, x, y);
    }
    public sealed record WorldItemDefinition(short VNum, string Name, byte ItemType,
        EquipmentType EquipmentSlot, byte LevelMinimum);
    public sealed record WorldSkillDefinition(short SkillVNum, string Name, short CastId,
        short Cooldown, short MpCost, byte Range, byte TargetType, byte LevelMinimum);

    public readonly record struct WorldBootstrapItem(Guid Id, short ItemVNum, InventoryType Type,
        short Slot, int Amount, Guid? EquipmentSerialId, short Rare, byte Upgrade, short Design,
        long? BazaarItemId, long? BoundCharacterId, WorldItemDefinition Definition);
    public readonly record struct WorldBootstrapSkill(Guid Id, short SkillVNum,
        bool IsTattoo, byte TattooLevel, bool IsPartnerSkill, WorldSkillDefinition Definition);
    public readonly record struct WorldBootstrapQuicklist(Guid Id, short Morph, short Pos,
        short Q1, short Q2, short Slot, short Type);

    public sealed record WorldCharacterBootstrap(
        long AccountId, long CharacterId, byte Slot, string Name, byte Class,
        byte Level, byte JobLevel, byte HeroLevel, long LevelXp, long JobLevelXp, long HeroXp,
        int Hp, int Mp, short MapId, short MapX, short MapY, long Gold, long GoldBank,
        IReadOnlyList<WorldBootstrapItem> Inventory,
        IReadOnlyList<WorldBootstrapSkill> Skills,
        IReadOnlyList<WorldBootstrapQuicklist> Quicklist, WorldMapDefinition Map);

    public readonly record struct WorldCharacterBootstrapResult(
        WorldEntryIdentityStatus Status, WorldCharacterBootstrap Snapshot = null);

    /// <summary>
    /// Trusted-host-only fixed-catalog reader following exact authority reservation.
    /// Rechecks identity/slot and reads the character/owned rows consistently in
    /// a short local read transaction. No tracked entities, credentials, writes,
    /// cache fallback, gameplay activation, or full item/stat hydration.
    /// </summary>
    public sealed class WorldCharacterBootstrapReader
    {
        private readonly Func<NosGmContext> _createContext;

        internal WorldCharacterBootstrapReader(Func<NosGmContext> createContext) =>
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));

        public async Task<WorldCharacterBootstrapResult> ReadAsync(long accountId, byte slot,
            long reservedCharacterId, CancellationToken token)
        {
            if (accountId <= 0 || reservedCharacterId <= 0)
                return new(WorldEntryIdentityStatus.InvalidRequest);
            if (token.IsCancellationRequested) return new(WorldEntryIdentityStatus.Unavailable);
            try
            {
                using var context = _createContext();
                // One catalog and one transaction for all projections. Serializable
                // protects this initialization read from changes/phantoms until
                // transaction completion; it is NOT a distributed lease or long-lived lock.
                using var transaction = context.Database.BeginTransaction(IsolationLevel.Serializable);
                token.ThrowIfCancellationRequested();
                var identity = WorldEntryIdentityReader.ResolveCharacterBySlot(context, accountId, slot);
                if (identity.Status != WorldEntryIdentityStatus.Success) return new(identity.Status);
                if (identity.AccountId != accountId || identity.CharacterId != reservedCharacterId)
                    return new(WorldEntryIdentityStatus.Ineligible);

                var character = await context.Character.AsNoTracking()
                    .Where(c => c.CharacterId == reservedCharacterId && c.AccountId == accountId &&
                        c.Slot == slot && c.State == (byte)CharacterState.Active)
                    .Select(c => new
                    {
                        c.AccountId, c.CharacterId, c.Slot, c.Name, c.Class,
                        c.Level, c.JobLevel, c.HeroLevel, c.LevelXp, c.JobLevelXp, c.HeroXp,
                        c.Hp, c.Mp, c.MapId, c.MapX, c.MapY, c.Gold, c.GoldBank
                    }).SingleOrDefaultAsync(token).ConfigureAwait(false);
                if (character == null) return new(WorldEntryIdentityStatus.NotFound);

                // Read only the selected map. Keep the detached grid private to its definition.
                var mapId = character.MapId;
                var map = await context.Map.AsNoTracking().Where(m => m.MapId == mapId)
                    .Select(m => new { m.MapId, m.GridMapId, m.Name, m.Music, m.Data })
                    .SingleOrDefaultAsync(token).ConfigureAwait(false);
                if (map == null || !WorldSpawn.CanEnter(map.Data, character.MapX, character.MapY))
                    return new(WorldEntryIdentityStatus.Unavailable);

                var items = await context.ItemInstance.AsNoTracking()
                    .Where(i => i.CharacterId == reservedCharacterId)
                    .OrderBy(i => i.Type).ThenBy(i => i.Slot).ThenBy(i => i.Id)
                    .Select(i => new { i.Id, i.ItemVNum, i.Type, i.Slot, i.Amount, i.EquipmentSerialId,
                        i.Rare, i.Upgrade, i.Design, i.BazaarItemId, i.BoundCharacterId })
                    .ToArrayAsync(token).ConfigureAwait(false);
                var skills = await context.CharacterSkill.AsNoTracking()
                    .Where(s => s.CharacterId == reservedCharacterId)
                    .OrderBy(s => s.SkillVNum).ThenBy(s => s.Id)
                    .Select(s => new { s.Id, s.SkillVNum, s.IsTattoo, s.TattooLevel, s.IsPartnerSkill })
                    .ToArrayAsync(token).ConfigureAwait(false);
                var quicklist = await context.QuicklistEntry.AsNoTracking()
                    .Where(q => q.CharacterId == reservedCharacterId)
                    .OrderBy(q => q.Morph).ThenBy(q => q.Slot).ThenBy(q => q.Id)
                    .Select(q => new { q.Id, q.Morph, q.Pos, q.Q1, q.Q2, q.Slot, q.Type })
                    .ToArrayAsync(token).ConfigureAwait(false);

                // One query per populated family, regardless of the number of instances.
                // Share immutable metadata for repeated VNums within this snapshot only.
                var itemDefinitions = new Dictionary<short, WorldItemDefinition>();
                if (items.Length != 0)
                {
                    var rows = await context.Item.AsNoTracking()
                        .Where(d => context.ItemInstance.Any(i =>
                            i.CharacterId == reservedCharacterId && i.ItemVNum == d.VNum))
                        .Select(d => new { d.VNum, d.Name, d.ItemType, d.EquipmentSlot, d.LevelMinimum })
                        .ToArrayAsync(token).ConfigureAwait(false);
                    foreach (var d in rows)
                        itemDefinitions.Add(d.VNum, new(d.VNum, d.Name, d.ItemType, d.EquipmentSlot, d.LevelMinimum));
                    if (items.Any(i => !itemDefinitions.ContainsKey(i.ItemVNum)))
                        return new(WorldEntryIdentityStatus.Unavailable);
                }

                var skillDefinitions = new Dictionary<short, WorldSkillDefinition>();
                if (skills.Length != 0)
                {
                    var rows = await context.Skill.AsNoTracking()
                        .Where(d => context.CharacterSkill.Any(s =>
                            s.CharacterId == reservedCharacterId && s.SkillVNum == d.SkillVNum))
                        .Select(d => new { d.SkillVNum, d.Name, d.CastId, d.Cooldown, d.MpCost,
                            d.Range, d.TargetType, d.LevelMinimum })
                        .ToArrayAsync(token).ConfigureAwait(false);
                    foreach (var d in rows)
                        skillDefinitions.Add(d.SkillVNum, new(d.SkillVNum, d.Name, d.CastId, d.Cooldown,
                            d.MpCost, d.Range, d.TargetType, d.LevelMinimum));
                    if (skills.Any(s => !skillDefinitions.ContainsKey(s.SkillVNum)))
                        return new(WorldEntryIdentityStatus.Unavailable);
                }

                var snapshot = new WorldCharacterBootstrap(character.AccountId, character.CharacterId,
                    character.Slot, character.Name, character.Class, character.Level, character.JobLevel,
                    character.HeroLevel, character.LevelXp, character.JobLevelXp, character.HeroXp,
                    character.Hp, character.Mp, character.MapId, character.MapX, character.MapY,
                    character.Gold, character.GoldBank,
                    Array.AsReadOnly(items.Select(i => new WorldBootstrapItem(i.Id, i.ItemVNum, i.Type,
                        i.Slot, i.Amount, i.EquipmentSerialId, i.Rare, i.Upgrade, i.Design,
                        i.BazaarItemId, i.BoundCharacterId, itemDefinitions[i.ItemVNum])).ToArray()),
                    Array.AsReadOnly(skills.Select(s => new WorldBootstrapSkill(s.Id, s.SkillVNum,
                        s.IsTattoo, s.TattooLevel, s.IsPartnerSkill, skillDefinitions[s.SkillVNum])).ToArray()),
                    Array.AsReadOnly(quicklist.Select(q => new WorldBootstrapQuicklist(q.Id, q.Morph,
                        q.Pos, q.Q1, q.Q2, q.Slot, q.Type)).ToArray()),
                    new WorldMapDefinition(map.MapId, map.GridMapId, map.Name, map.Music, map.Data));
                token.ThrowIfCancellationRequested();
                transaction.Commit();
                token.ThrowIfCancellationRequested();
                return new(WorldEntryIdentityStatus.Success, snapshot);
            }
            catch (Exception ex) when (ex is DbException || ex is EntityException ||
                ex is InvalidOperationException || ex is OperationCanceledException)
            {
                // No partial data or raw SQL/identity details escape on failure.
                return new(WorldEntryIdentityStatus.Unavailable);
            }
        }
    }
}
