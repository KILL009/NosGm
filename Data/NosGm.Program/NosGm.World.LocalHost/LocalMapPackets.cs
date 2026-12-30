using System.Collections.Concurrent;
using NosGm.Core;
using NosGm.Core.Networking.Modern;
using NosGm.DAL.EF;
using NosGm.Domain;
using NosGm.World.Runtime;

// The private host owns a fixed roster for one disposable run. Retain only
// public appearance fields so a queued Enter can still precede a rapid Leave.
// Membership and positions come exclusively from the ordered map feed.
internal sealed record LocalPlayerView(string Name, string Appearance, string Equipment,
    string Upgrades, byte Level, byte HeroLevel, short Compliment)
{
    // Normal visible players, full health and mana, no party, faction or morph.
    public string Spawn(WorldMapOccupant player) =>
        $"in 1 {Name} - {player.CharacterId} {player.X} {player.Y} 0 0 {Appearance} {Equipment} " +
        $"100 100 0 -1 0 0 0 0 0 0 {Upgrades} -1 - 1 0 0 0 0 {Level} 0 0|0|0 0 {Compliment} 106 {HeroLevel} 0";
}

// The disposable map has one static guide, one hostile spawn and one active pet.
// NPCs and pets share wire type 2. Use a separate run-local transport ID for the pet.
internal sealed record LocalEntityCatalog(string Guide, int MonsterId, long MateId, long OwnerId,
    short PetDefinition, short Skin, string Name)
{
    internal const int PetTransport = 2000001;
    public static LocalEntityCatalog Read(NosGmContext db)
    {
        var guide = db.MapNpc.Single(n => n.MapId == 20001 && !n.IsDisabled && !n.IsMoving);
        var monster = db.MapMonster.Single(m => m.MapId == 20001 && !m.IsDisabled);
        var pet = db.Mate.Single(m => m.IsTeamMember && m.MateType == MateType.Pet && m.Hp > 0);
        if (guide.MapNpcId == PetTransport || string.IsNullOrEmpty(pet.Name) ||
            pet.Name.Any(c => c < '!' || c > '~')) throw new InvalidOperationException();
        string spawn = $"in 2 {guide.NpcVNum} {guide.MapNpcId} {guide.MapX} {guide.MapY} {guide.Position} " +
            $"100 100 {guide.Dialog} 0 0 -1 0 0 -1 - 0 -1 0 0 0 0 0 0 0 0";
        return new(spawn, monster.MapMonsterId, pet.MateId, pet.CharacterId, pet.NpcMonsterVNum, pet.Skin, pet.Name);
    }
}

internal sealed class LocalMapPackets(ConcurrentDictionary<long, LocalPlayerView> roster,
    LocalCombat combat, LocalEntityCatalog catalog, LocalTrade trade, LocalShop shop, LocalChat chat)
{
    private readonly WorldCryptography codec = new();
    private readonly HashSet<long> visible = new();
    private long self;
    private bool ready, entitiesReady;
    private readonly Dictionary<WorldNavigationKey, WorldEntityView> known = new();

    private WorldCombatHandle player;
    private long sequence;
    private (int Hp, int Mp)? lastStats;

    public async Task<string[]> ActivateAsync(NosGm.DAL.WorldCharacterBootstrap character, ModernTcpConnection connection, CancellationToken token)
    {
        var bag = await combat.Rewards.SnapshotAsync(self, token);
        player = combat.Join(character, self != catalog.OwnerId, bag.Attack);
        await trade.JoinAsync(player, connection, token);
        return bag.Packets;
    }

    public void JoinChat(ModernTcpConnection connection, short map)
    {
        chat.Join(player, map, () => connection.IsConnected,
            async packet => await connection.SendCriticalAsync(new WorldCryptography().Encrypt(packet)));
    }

    public ValueTask<bool> ChatAsync(string frame, CancellationToken token) =>
        chat.PublishAsync(player, frame, token);

    public ValueTask LeaveAsync()
    {
        chat.Leave(player);
        return trade.LeaveAsync(player);
    }

    public bool TryAttack(string frame) => combat.Attack(player, frame, ref sequence);

    public async ValueTask<bool> PickupAsync(ModernTcpConnection connection, string frame, CancellationToken token)
    {
        var fields = frame.Split(' ');
        if (fields is [_, "lab_shop", ..])
        {
            var packets = await shop.HandleAsync(player, fields, token) ?? new[] { "cancel 2 0" };
            var sender = new WorldCryptography();
            return await connection.SendCriticalAsync(packets.SelectMany(p => sender.Encrypt(p)).ToArray());
        }
        if (fields is [_, "lab_trade", ..])
            return await trade.HandleAsync(player, connection, fields, token);
        if (fields is [_, "lab_move" or "lab_delete", ..])
        {
            var packets = await combat.Rewards.StackAsync(player, fields, token) ?? new[] { "cancel 2 0" };
            var sender = new WorldCryptography();
            return await connection.SendCriticalAsync(packets.SelectMany(p => sender.Encrypt(p)).ToArray());
        }
        if (fields is [_, "wear", "0"] or [_, "remove", "7"] or [_, "use", "1", "1"])
        {
            var packets = await combat.Rewards.UseAsync(player, fields[1], token) ?? new[] { "cancel 2 0" };
            var sender = new WorldCryptography();
            return await connection.SendCriticalAsync(packets.SelectMany(p => sender.Encrypt(p)).ToArray());
        }
        if (fields is not [_, "get", "1", var picker, var transport] ||
            picker != self.ToString(System.Globalization.CultureInfo.InvariantCulture) ||
            !long.TryParse(transport, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out long id) || id <= 0) return false;
        int? slot = await combat.Rewards.PickupAsync(player, id, token);
        // The ordered input loop owns this codec. The feed encoder runs independently.
        var writer = new WorldCryptography();
        var response = slot.HasValue
            ? writer.Encrypt($"get 1 {self} {id} 0").Concat(writer.Encrypt($"ivn 1 {slot}.{LocalRewards.ItemNumber}.1.0")).ToArray()
            : writer.Encrypt($"cancel 2 {id}");
        return await connection.SendCriticalAsync(response);
    }

    private byte[] Combat(WorldCombatBatch batch)
    {
        var packets = new List<string>();
        foreach (var hit in batch.Hits)
        {
            int source = hit.Attacker.Key.Kind == WorldCombatKind.Player ? 1 : 3;
            int target = hit.Target.Key.Kind == WorldCombatKind.Player ? 1 : 3;
            int max = batch.Combatants.Single(c => c.Handle == hit.Target).MaxHealth;
            int percent = (int)(100L * hit.RemainingHealth / max);
            int alive = hit.RemainingHealth > 0 ? 1 : 0;
            packets.Add($"su {source} {hit.Attacker.Key.Id} {target} {hit.Target.Key.Id} {hit.SkillId} " +
                $"{(hit.SkillId == 0 ? 600 : 10)} 0 0 0 0 {alive} {percent} {hit.Damage} 0 0");
            if (alive == 0)
                packets.Add($"die {target} {hit.Target.Key.Id} {source} {hit.Attacker.Key.Id}");
        }
        foreach (var view in batch.Combatants)
        {
            if (view.Handle != player || batch.Change == WorldCombatChange.Remove ||
                lastStats == (view.Health, view.Mana)) continue;
            lastStats = (view.Health, view.Mana);
            packets.Add($"stat {view.Health} {view.MaxHealth} {view.Mana} {view.MaxMana} 0 0");
        }
        return packets.SelectMany(p => codec.Encrypt(p)).ToArray();
    }

    private byte[] Entities(WorldEntityBatch batch)
    {
        bool initial = batch.Change == WorldEntityChange.Initial;
        if (initial == entitiesReady) throw new InvalidOperationException();
        var packets = new List<string>();
        foreach (var entity in batch.Entities)
        {
            var key = entity.Navigation.Key;
            var cell = entity.Navigation.Position;
            bool monster = key.Kind == WorldNavigationKind.Monster;
            if (monster ? key.Id != catalog.MonsterId || entity.OwnerId != 0 :
                key.Kind != WorldNavigationKind.Pet || key.Id != catalog.MateId ||
                entity.DefinitionId != catalog.PetDefinition || entity.OwnerId != catalog.OwnerId ||
                (self != entity.OwnerId && !visible.Contains(entity.OwnerId)))
                throw new InvalidOperationException("Unexpected private actor");
            int type = monster ? 3 : 2;
            long id = monster ? key.Id : LocalEntityCatalog.PetTransport;
            if (batch.Change == WorldEntityChange.Despawn)
            {
                if (!known.Remove(key)) throw new InvalidOperationException();
                packets.Add($"out {type} {id}");
            }
            else if (known.TryGetValue(key, out var previous))
            {
                if (cell != previous.Navigation.Position)
                    packets.Add($"mv {type} {id} {cell.X} {cell.Y} {entity.EffectiveSpeed}");
                known[key] = entity;
            }
            else
            {
                known.Add(key, entity);
                if (monster && !initial && combat.Latest is { } reward && reward.Owner == self)
                {
                    roster[self] = roster[self] with { Level = reward.Level };
                    packets.Add($"lev {reward.Level} {reward.Xp} 0 0 100 0 0 0 0 0 0 0");
                    packets.Add($"levelup {self}");
                    packets.Add($"drop {LocalRewards.ItemNumber} {reward.Id} {reward.X} {reward.Y} 1 0 0 -1");
                }
                string prefix = $"in {type} {entity.DefinitionId} {id} {cell.X} {cell.Y} 0 100 100";
                packets.Add(monster
                    ? $"{prefix} 0 0 0 -1 0 0 0 - 0 0 0 0 0 0 0 0 0 0 0 0 0 0"
                    : $"{prefix} 0 0 3 {entity.OwnerId} 1 0 {catalog.Skin} {catalog.Name} 2 -1 0 0 0 0 0 0 0 0 0 0 0");
            }
        }
        if (initial)
        {
            entitiesReady = true;
            packets.Add("finit");
        }
        return packets.SelectMany(p => codec.Encrypt(p)).ToArray();
    }

    public void Prepare(long id, LocalPlayerView view)
    {
        if (id <= 0 || self != 0 || roster.GetOrAdd(id, view) != view)
            throw new InvalidOperationException("Unexpected private character identity");
        self = id;
    }

    private string Enter(WorldMapOccupant player)
    {
        if (player.CharacterId == self || !visible.Add(player.CharacterId))
            throw new InvalidOperationException("Duplicate or self appearance");
        return roster[player.CharacterId].Spawn(player);
    }

    public ReadOnlyMemory<byte> Encode(WorldMapUpdate update, byte speed)
    {
        var players = update.Map.Occupants;
        if (self == 0) throw new InvalidOperationException();
        if (!ready)
        {
            if (update.Change != WorldMapChange.Initial) throw new InvalidOperationException();
            ready = true;
            return players.Select(Enter).Append(catalog.Guide).SelectMany(p => codec.Encrypt(p)).ToArray();
        }

        if (update.Change == WorldMapChange.Combat) return Combat(update.Combat);
        if (update.Change == WorldMapChange.Entities) return Entities(update.Entities);
        var player = players.Single();
        long id = player.CharacterId;
        switch (update.Change)
        {
            case WorldMapChange.Enter:
                return codec.Encrypt(Enter(player));
            case WorldMapChange.Leave when visible.Remove(id):
                return codec.Encrypt($"out 1 {id}");
            case WorldMapChange.Move when id == self || visible.Contains(id):
                byte[] move = codec.Encrypt($"mv 1 {id} {player.X} {player.Y} {speed}");
                if (id != self) return move;
                return move.Concat(codec.Encrypt($"cond 1 {id} 0 0 {speed}")).ToArray();
            case WorldMapChange.Correction when id == self:
                return codec.Encrypt($"tp 1 {id} {player.X} {player.Y} 0");
            default:
                throw new InvalidOperationException("Unexpected private player update");
        }
    }
}
