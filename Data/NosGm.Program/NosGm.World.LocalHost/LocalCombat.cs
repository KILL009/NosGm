using NosGm.DAL;
using NosGm.World.Runtime;

// One private encounter per disposable map. Profiles and allowed casts are
// host-owned fixtures. Never accept an attacker ID, damage or costs from TCP.
internal sealed class LocalCombat : IAsyncDisposable
{
    private readonly WorldMapEntityRuntime actors;
    private readonly object gate = new();
    private readonly CancellationTokenSource stop = new();
    private readonly Task worker;
    private WorldCombatHandle monster;

    public LocalRewards Rewards { get; }
    private volatile LocalDrop latest;
    public LocalDrop Latest => latest;

    public LocalCombat(WorldMapEntityRuntime actors, int monsterId, LocalRewards rewards)
    {
        this.actors = actors;
        Rewards = rewards;
        monster = RegisterMonster(monsterId);
        worker = WatchAsync();
    }

    private WorldCombatHandle RegisterMonster(long id) =>
        actors.TryRegisterCombatant(new(WorldCombatKind.Monster, id), new(50, 50, 1, 1, 60000), out var handle)
            ? handle : throw new InvalidOperationException("Private monster registration failed");

    public WorldCombatHandle Join(WorldCharacterBootstrap character, bool pursue, int attack)
    {
        lock (gate)
        {
            var profile = new WorldCombatProfile(character.Hp, 100, attack, 8, 60000)
                { Mana = character.Mp, MaxMana = 100 };
            if (!actors.TryRegisterCombatant(new(WorldCombatKind.Player, character.CharacterId), profile, out var player) ||
                !actors.TryAuthorizeSkill(player, new(1, WorldSkillKind.Damage, 40, 8, 150, 1000, 0, 15)) ||
                (pursue && !actors.TrySelectCombatTarget(monster, player)))
                throw new InvalidOperationException("Private combat admission failed");
            return player;
        }
    }

    public bool Attack(WorldCombatHandle player, string frame, ref long sequence)
    {
        // The ingress has checked the ordered packet number. Only the two
        // fixture cast slots and the current hostile spawn are selectable.
        var fields = frame.Split(' ');
        lock (gate)
        {
            if (fields is not [_, "u_s", "0" or "1", "3", var target] ||
                target != monster.Key.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)) return false;
            return fields[2] == "0" ? actors.TrySelectCombatTarget(player, monster)
                : actors.TryStartSkill(player, monster, 1, ++sequence);
        }
    }

    private async Task WatchAsync()
    {
        try
        {
            while (true)
            {
                await Task.Delay(100, stop.Token);
                if (actors.ReadCombatant(monster) != null) continue;
                if (actors.LastDefeat(monster) is { } kill)
                {
                    latest = await Rewards.AwardAsync(kill, stop.Token);
                    // Replay the same authoritative event in this private test.
                    if (latest == null || await Rewards.AwardAsync(kill, stop.Token) != null)
                        throw new InvalidOperationException("Duplicate defeat reward");
                }
                await Task.Delay(500, stop.Token);
                lock (gate)
                {
                    var previous = monster;
                    if (!actors.RespawnMonster(previous.Key.Id)) throw new InvalidOperationException("Respawn failed");
                    monster = RegisterMonster(previous.Key.Id);
                    if (previous == monster || actors.ReadCombatant(previous) != null)
                        throw new InvalidOperationException("Stale combat generation");
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        try { await worker; }
        finally { stop.Dispose(); }
    }
}
