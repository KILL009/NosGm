using System.Collections.Concurrent;
using NosGm.Core;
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

internal sealed class LocalMapPackets(ConcurrentDictionary<long, LocalPlayerView> roster)
{
    private readonly WorldCryptography codec = new();
    private readonly HashSet<long> visible = new();
    private long self;
    private bool ready;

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
            return players.Select(Enter).Append("finit").SelectMany(p => codec.Encrypt(p)).ToArray();
        }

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
