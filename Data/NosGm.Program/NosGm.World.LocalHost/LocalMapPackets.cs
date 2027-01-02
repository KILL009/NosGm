using NosGm.Core;
using NosGm.DAL.EF;
using NosGm.Domain;
using NosGm.World.Runtime;

internal sealed record LocalEntityCatalog(int MonsterId, long MateId, long OwnerId,
    short PetDefinition, short Skin, string Name)
{
    internal const int PetTransport = 2000001;
    public static LocalEntityCatalog Read(NosGmContext db)
    {
        var monster = db.MapMonster.Single(m => m.MapId == 20001 && !m.IsDisabled);
        var pet = db.Mate.Single(m => m.IsTeamMember && m.MateType == MateType.Pet && m.Hp > 0);
        if (string.IsNullOrEmpty(pet.Name) ||
            pet.Name.Any(c => c < '!' || c > '~')) throw new InvalidOperationException();
        return new(monster.MapMonsterId, pet.MateId, pet.CharacterId, pet.NpcMonsterVNum, pet.Skin, pet.Name);
    }
}

internal sealed class LocalMapPackets(WorldMapEntityRuntime actors, LocalEntityCatalog catalog)
{
    private readonly WorldCryptography codec = new();
    private readonly HashSet<long> visible = new();
    private long self;
    private bool ready, entitiesReady;
    private readonly Dictionary<WorldNavigationKey, WorldEntityView> known = new();

    public void StartPursuit()
    {
        if (self != catalog.OwnerId && !actors.TrySetMonsterTarget(catalog.MonsterId, self))
            throw new InvalidOperationException("Private navigation target unavailable");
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

    public void Prepare(long id)
    {
        if (id <= 0 || self != 0)
            throw new InvalidOperationException("Unexpected private character identity");
        self = id;
    }

    private void Enter(WorldMapOccupant player)
    {
        if (player.CharacterId == self || !visible.Add(player.CharacterId))
            throw new InvalidOperationException("Duplicate or self appearance");
    }

    public ReadOnlyMemory<byte> Encode(WorldMapUpdate update, byte speed)
    {
        var players = update.Map.Occupants;
        if (self == 0) throw new InvalidOperationException();
        if (!ready)
        {
            if (update.Change != WorldMapChange.Initial) throw new InvalidOperationException();
            ready = true;
            foreach (var peer in players) Enter(peer);
            return codec.Encrypt(LocalPolicy.FormatPositions(update));
        }

        if (update.Change == WorldMapChange.Entities) return Entities(update.Entities);
        var player = players.Single();
        long id = player.CharacterId;
        switch (update.Change)
        {
            case WorldMapChange.Enter:
                Enter(player);
                return codec.Encrypt(LocalPolicy.FormatPositions(update));
            case WorldMapChange.Leave when visible.Remove(id):
                return codec.Encrypt(LocalPolicy.FormatPositions(update));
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
