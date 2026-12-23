#if NET11_0_OR_GREATER
using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NosGm.Core.Networking.Modern;
using NosGm.DAL;
using NosGm.DAL.EF;
using NosGm.PathFinder;
using NosGm.World.Runtime;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;
using static SyntheticWorldFrames;

internal static partial class TradeSqlIntegration
{
    // All profiles and terrain fixtures are invented, generic and private.
    private static async Task CheckFoundation36CombatAsync(RuntimePersistenceScope scope,
        WorldCharacterBootstrap storedOwner, WorldCharacterBootstrap storedOther, long petId, CancellationToken token)
    {
        Check(WorldCombatGeometry.CanHit(new(0, 0), new(1, 0), 1, (_, _) => true), "orthogonal melee");
        Check(!WorldCombatGeometry.CanHit(new(0, 0), new(1, 1), 1, (_, _) => true), "diagonal beyond melee");
        Check(WorldCombatGeometry.CanHit(new(0, 0), new(3, 4), 5, (_, _) => true), "ranged exact boundary");
        Check(!WorldCombatGeometry.CanHit(new(0, 0), new(3, 4), 4, (_, _) => true), "ranged outside boundary");
        bool Open(short x, short y) => (x, y) != (1, 0);
        Check(!WorldCombatGeometry.CanHit(new(0, 0), new(2, 0), 4, Open) &&
            !WorldCombatGeometry.CanHit(new(0, 0), new(1, 1), 4, Open), "walls and strict corner block");
        for (short x = 0; x < 8; x++)
        for (short y = 0; y < 8; y++)
            Equal(WorldCombatGeometry.CanHit(new(0, 0), new(x, y), 16, Open),
                WorldCombatGeometry.CanHit(new(x, y), new(0, 0), 16, Open), "symmetric supercover");
        Check(!WorldCombatGeometry.CanHit(new(short.MinValue, 0), new(short.MaxValue, 0), 16, (_, _) => true),
            "coordinate extremes cannot overflow range");
        Pass("Foundation 36 melee and ranged reach, symmetric line of sight and strict terrain");

        var world = Guid.NewGuid();
        var clock = new NavigationClock();
        var presence = WorldMapPresence.For(scope);
        var owner = storedOwner with { MapX = 0, MapY = 1 };
        var other = storedOther with { MapX = 0, MapY = 1 };
        var playerKey = new WorldCombatKey(WorldCombatKind.Player, owner.CharacterId);
        var monsterKey = new WorldCombatKey(WorldCombatKind.Monster, EntitySpawn);
        var petKey = new WorldCombatKey(WorldCombatKind.Pet, petId);
        var playerProfile = new WorldCombatProfile(100, 100, 100, 4, 200);
        var monsterProfile = new WorldCombatProfile(60, 60, 13, 3, 200);
        var petProfile = new WorldCombatProfile(40, 40, 10, 1, 300);
        await using (var ordinary = await WorldMapEntityRuntime.OpenCoreAsync(scope, Guid.NewGuid(),
            DefinitionKey, clock, false, token))
            Check(!ordinary.TryRegisterCombatant(monsterKey, monsterProfile, out _), "combat disabled by default");
        await using var runtime = await WorldMapEntityRuntime.OpenCoreAsync(scope, world, DefinitionKey, clock, false, token, true);
        Check(runtime != null && runtime.CombatEnabled, "explicit combat runtime");
        var lease = Guid.NewGuid();
        var otherLease = Guid.NewGuid();
        Check(presence.TryEnter(world, lease, owner) && presence.TryEnter(world, otherLease, other), "current base map owners");
        var feed = await runtime.SubscribeAsync(presence, world, lease, owner, token, true);
        var entityOnly = await runtime.SubscribeAsync(presence, world, otherLease, other, token);
        Check(feed != null && entityOnly != null, "both opted and old entity peer");
        Equal(WorldMapChange.Initial, (await feed.ReadAsync(token)).Change, "map initialization first");
        Equal(WorldEntityChange.Initial, (await feed.ReadAsync(token)).Entities.Change, "entity initialization");
        Equal(WorldCombatChange.Initial, (await feed.ReadAsync(token)).Combat.Change, "combat initialization");
        Check(!runtime.TryRegisterCombatant(new(WorldCombatKind.Player, other.CharacterId), playerProfile, out _),
            "entity-only peer cannot become combat target");
        Check(!runtime.TryRegisterCombatant(petKey, petProfile, out _), "companion requires enrolled living owner");
        Check(!runtime.TryRegisterCombatant(monsterKey, monsterProfile with { Range = 17 }, out _), "unbounded profile rejected");
        Check(runtime.TryRegisterCombatant(playerKey, playerProfile, out var player), "trusted player enrollment");
        Check(runtime.TryRegisterCombatant(monsterKey, monsterProfile, out var monster), "trusted SQL monster enrollment");
        Check(runtime.TryRegisterCombatant(petKey, petProfile, out var pet), "trusted SQL companion enrollment");
        Check(!runtime.TryRegisterCombatant(playerKey, playerProfile, out _), "no reset or duplicate");
        Check(!runtime.TrySelectCombatTarget(player, pet) && !runtime.TrySelectCombatTarget(monster, monster) &&
            !runtime.TrySelectCombatTarget(monster, player with { Generation = Guid.NewGuid() }), "no friendly/self or stale selection");
        runtime.Tick(token);
        Equal(100, runtime.ReadCombatant(player).Value.Health, "no auto aggro");
        Check(runtime.TrySelectCombatTarget(monster, player), "authorized ranged pursuit");
        clock.Advance(25);
        runtime.Tick(token);
        Equal(100, runtime.ReadCombatant(player).Value.Health, "out of range no damage");
        clock.Advance(200);
        runtime.Tick(token);
        Equal(100, runtime.ReadCombatant(player).Value.Health, "still out of range");
        clock.Advance(200);
        runtime.Tick(token);
        Equal(87, runtime.ReadCombatant(player).Value.Health, "ranged hit at three cells");
        clock.Advance(25);
        runtime.Tick(token);
        Equal(87, runtime.ReadCombatant(player).Value.Health, "monotonic cooldown");
        clock.Advance(200);
        var ranged = runtime.Tick(token);
        Check(ranged.Changes.Any(c => c.Key.Id == EntitySpawn && c.State == WorldNavigationState.InRange &&
            c.Position == new RouteCell(3, 1)), "ranged navigation stops without closing to melee");
        Equal(74, runtime.ReadCombatant(player).Value.Health, "second paced hit");
        Check(runtime.TrySelectCombatTarget(pet, monster), "authorized companion pursues hostile entity");
        clock.Advance(200);
        var petMove = runtime.Tick(token);
        Check(petMove.Changes.Any(c => c.Key == new WorldNavigationKey(WorldNavigationKind.Pet, petId) &&
            c.Position == new RouteCell(1, 1)), "shared pathfinder creature pursuit");
        Equal(60, runtime.ReadCombatant(monster).Value.Health, "companion cannot hit from two cells");
        clock.Advance(200);
        runtime.Tick(token);
        Equal(50, runtime.ReadCombatant(monster).Value.Health, "companion in-range hit");
        Check(runtime.TrySelectCombatTarget(player, monster), "authorized host player attack");
        clock.Advance(25);
        runtime.Tick(token);
        Check(runtime.ReadCombatant(monster) == null && !runtime.TrySelectCombatTarget(player, monster),
            "defeated monster removed and cannot receive damage");
        bool zero = false, removed = false;
        while (feed.TryRead(out var update))
        {
            if (update.Combat?.Change == WorldCombatChange.Hits &&
                update.Combat.Hits.Any(h => h.Target == monster && h.Damage == 50 && h.RemainingHealth == 0)) zero = true;
            if (update.Entities?.Change == WorldEntityChange.Despawn &&
                update.Entities.Entities.Any(e => e.Navigation.Key.Id == EntitySpawn)) { Check(zero, "death before despawn"); removed = true; }
        }
        Check(zero && removed, "overkill clamped, ordered death and despawn");
        while (entityOnly.TryRead(out var previous)) Check(previous.Combat == null, "entity-only codec never receives combat");
        Check(runtime.RespawnMonster(EntitySpawn), "trusted respawn at SQL spawn");
        Check(runtime.TryRegisterCombatant(monsterKey, monsterProfile with { Damage = 200, Range = 16 }, out var freshMonster) &&
            freshMonster != monster && !runtime.TrySelectCombatTarget(player, monster), "new generation, no stale target");
        Check(presence.Step(world, owner.CharacterId, lease, owner.Map, 1, 1, true), "authorized player step");
        Check(runtime.TrySelectCombatTarget(player, freshMonster), "select new target");
        clock.Advance(25);
        runtime.Tick(token);
        Equal(60, runtime.ReadCombatant(freshMonster).Value.Health, "changing target cannot reset attack cooldown");
        Check(runtime.ClearCombatTarget(player) && runtime.TrySelectCombatTarget(freshMonster, player), "host assigns lethal strike");
        clock.Advance(25);
        runtime.Tick(token);
        Equal(0, runtime.ReadCombatant(player).Value.Health, "dead player remains zero health");
        Check(!runtime.TrySelectCombatTarget(freshMonster, player) &&
            !runtime.TrySelectCombatTarget(player, freshMonster) && !runtime.TrySelectCombatTarget(pet, freshMonster) &&
            !runtime.TryRegisterCombatant(playerKey, playerProfile, out _), "no dead attacks, ownerless combat or reset");
        clock.Advance(500);
        runtime.Tick(token);
        Equal(0, runtime.ReadCombatant(player).Value.Health, "dead target cannot be damaged again");
        presence.Leave(world, owner.CharacterId, lease);
        Check(runtime.ReadCombatant(player) == null && runtime.ReadCombatant(pet) == null, "exact departure invalidates combat handles");
        var replacement = Guid.NewGuid();
        Check(presence.TryEnter(world, replacement, owner), "new lease");
        Check(await runtime.SubscribeAsync(presence, world, replacement, owner, token, true) != null, "new combat subscription");
        presence.Leave(world, owner.CharacterId, lease);
        Check(runtime.TryRegisterCombatant(playerKey, playerProfile, out var freshPlayer) && freshPlayer != player &&
            !runtime.TrySelectCombatTarget(freshMonster, player), "old lease and generation cannot retarget");
        presence.Leave(world, owner.CharacterId, replacement);
        presence.Leave(world, other.CharacterId, otherLease);
        Pass("Foundation 36 authorized PvE, ranged pursuit, companion attacks, cooldown, death, respawn and lease isolation");

        await CheckFoundation36SocketAsync(scope, owner.CharacterId, token);
        await CheckFoundation36BudgetAsync(scope, owner, token);
    }

    private sealed class CombatTestPolicy(WorldMapEntityRuntime runtime) : IngressPolicy, IModernWorldCombatPolicy
    {
        private long _revision;
        public WorldMapEntityRuntime ResolveEntityRuntime(WorldMapDefinition map) => runtime;
        public ReadOnlyMemory<byte> EncodeMapUpdate(WorldMapUpdate update)
        {
            Check(update.Map.Revision > _revision && update.Map.WorldId == runtime.WorldId &&
                update.Map.MapId == DefinitionKey, "ordered same-map combat wire");
            _revision = update.Map.Revision;
            var line = update.Combat is { } combat
                ? $"C|{combat.Change}|{string.Join(",", combat.Hits.Select(h => $"{h.Damage}:{h.RemainingHealth}"))}"
                : update.Entities is { } entities ? $"E|{entities.Change}" : update.Change.ToString();
            if (update.Combat is { } status && status.Combatants.Any(c => c.Effects.Count != 0))
                line += "|effects=" + string.Join(",", status.Combatants.SelectMany(c => c.Effects)
                    .Select(e => $"{e.Id}:{e.Kind}:{e.Amount}"));
            return System.Text.Encoding.ASCII.GetBytes(line + "\n");
        }
    }

    private static async Task CheckFoundation36SocketAsync(RuntimePersistenceScope scope, long characterId, CancellationToken token)
    {
        var world = Guid.NewGuid();
        await using var runtime = await WorldMapEntityRuntime.OpenCombatAsync(scope, world, DefinitionKey, token);
        var policy = new CombatTestPolicy(runtime);
        var options = new WorldAdmissionIngressOptions(2, TimeSpan.FromSeconds(10),
            TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(30));
        await using var server = new ModernTcpServer(new IPEndPoint(IPAddress.Loopback, 0), true,
            1, 8, 8192, TimeSpan.FromSeconds(10), connection => new ModernWorldIngressSession(
                new ModernWorldAdmissionIngress(connection,
                    new ModernWorldSessionAdmission(scope, new SocketLeaseProbe(connection, Result.Success), world),
                    policy, options)));
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(server.LocalEndPoint.Address, server.LocalEndPoint.Port, token);
        await client.GetStream().WriteAsync(ParameterFrame("65535 1").Concat(PacketFrame("0 fixture-entry-one", 1))
            .Concat(PacketFrame("1 fixture-entry-two", 1)).Concat(PacketFrame("2 fixture-select", 1)).ToArray(), token);
        using var reader = new System.IO.StreamReader(client.GetStream());
        Equal("Initial", await reader.ReadLineAsync(token), "ordinary initial over TCP");
        Equal("E|Initial", await reader.ReadLineAsync(token), "entity initial over TCP");
        Equal("C|Initial|", await reader.ReadLineAsync(token), "combat initial over TCP");
        Equal("E|Upsert", await reader.ReadLineAsync(token), "companion roster over TCP");
        Check(runtime.TryRegisterCombatant(new(WorldCombatKind.Player, characterId), new(100, 100, 10, 4, 200), out var player),
            "host registers admitted player");
        Check(runtime.TryRegisterCombatant(new(WorldCombatKind.Monster, EntitySpawn), new(100, 100, 7, 16, 1000), out var monster),
            "host registers current monster");
        Check(runtime.TrySelectCombatTarget(monster, player), "host selects socket peer");
        string update;
        do
        {
            update = await reader.ReadLineAsync(token);
            Check(update != null, "socket remains open");
        } while (!update.StartsWith("C|Hits|"));
        Equal("C|Hits|7:93", update, "real scheduled hit encoded over TCP");
        Check(runtime.TryApplyCombatEffect(monster, new(37001, WorldCombatEffectKind.BlockAttack, 1, 1000)),
            "trusted host applies effect to real socket map");
        do
        {
            update = await reader.ReadLineAsync(token);
            Check(update != null, "socket remains open for effect projection");
        } while (!update.StartsWith("C|Upsert|") || !update.Contains("|effects=37001:BlockAttack:1"));
        Pass("Foundation 37 actual TCP ordered effect projection");
        await client.GetStream().WriteAsync(PacketFrame("3 fixture-forged-attack", 1), token);
        Equal(Result.Success, await policy.Closed.Task.WaitAsync(token), "unrecognized attack command closes and exact release");
        Check(runtime.ReadCombatant(player) == null, "closed socket cannot remain combat target");
        await server.StopAsync().WaitAsync(token);
        Equal(0, server.ActiveConnections, "combat socket drained");
        Pass("Foundation 36 actual loopback combat hit stream and forged command denial");
    }

    private static async Task CheckFoundation36BudgetAsync(RuntimePersistenceScope scope, WorldCharacterBootstrap owner, CancellationToken token)
    {
        const int extra = 260, first = 25400;
        using (var db = CreateSecondaryDefinitionContext())
        {
            db.MapMonster.AddRange(Enumerable.Range(first, extra).Select(id => new MapMonster {
                MapMonsterId = id, MapId = DefinitionKey, MonsterVNum = EntityDefinition,
                MapX = 5, MapY = 1, IsMoving = true }));
            db.SaveChanges();
        }
        try
        {
            var world = Guid.NewGuid();
            var clock = new NavigationClock();
            var presence = WorldMapPresence.For(scope);
            await using var runtime = await WorldMapEntityRuntime.OpenCoreAsync(scope, world, DefinitionKey, clock, false, token, true);
            Check(runtime != null, "SQL-backed group combat");
            var lease = Guid.NewGuid();
            Check(presence.TryEnter(world, lease, owner), "group target enrolled");
            var feed = await runtime.SubscribeAsync(presence, world, lease, owner, token, true);
            Check(feed != null, "group combat subscription");
            Check(runtime.TryRegisterCombatant(new(WorldCombatKind.Player, owner.CharacterId),
                new(10000, 10000, 1, 1, 1000), out var target), "group target profile");
            foreach (int id in Enumerable.Range(first, extra).Prepend(EntitySpawn))
            {
                Check(runtime.TryRegisterCombatant(new(WorldCombatKind.Monster, id), new(100, 100, 1, 16, 5000), out var actor),
                    "SQL-loaded synthetic monster profile");
                Check(runtime.TrySelectCombatTarget(actor, target), "host assigns group target");
                while (feed.TryRead(out _)) { }
            }
            runtime.Tick(token);
            Equal(10000 - 128, runtime.ReadCombatant(target).Value.Health, "hard first tick attack budget");
            clock.Advance(25);
            runtime.Tick(token);
            Equal(10000 - 256, runtime.ReadCombatant(target).Value.Health, "round robin second batch");
            clock.Advance(25);
            runtime.Tick(token);
            Equal(10000 - 261, runtime.ReadCombatant(target).Value.Health, "all actors served once");
            clock.Advance(25);
            runtime.Tick(token);
            Equal(10000 - 261, runtime.ReadCombatant(target).Value.Health, "no repeated cooldown bypass");
            var hits = new System.Collections.Generic.List<WorldCombatHit>();
            while (feed.TryRead(out var update))
                if (update.Combat?.Change == WorldCombatChange.Hits)
                {
                    Check(update.Combat.Hits.Count <= WorldMapEntityRuntime.MaxAttackAttemptsPerTick, "bounded single hit batch");
                    hits.AddRange(update.Combat.Hits);
                }
            Equal(261, hits.Select(h => h.Attacker).Distinct().Count(), "261 distinct attackers, exactly one hit each");
            Equal(261, hits.Count, "no duplicated damage publication");
            presence.Leave(world, owner.CharacterId, lease);
            Pass("Foundation 36 261 SQL-backed synthetic attackers, 128-attempt tick cap, fair scheduling and one hit per generation");
        }
        finally
        {
            using var db = CreateSecondaryDefinitionContext();
            db.MapMonster.RemoveRange(db.MapMonster.Where(m => m.MapMonsterId >= first && m.MapMonsterId < first + extra &&
                m.MonsterVNum == EntityDefinition));
            db.SaveChanges();
        }
    }
}
#endif
