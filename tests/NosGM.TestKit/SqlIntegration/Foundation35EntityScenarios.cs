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
using NosGm.DAL.EF.Entities;
using NosGm.Domain;
using NosGm.World.Runtime;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;
using static SyntheticWorldFrames;

internal static partial class TradeSqlIntegration
{
    private const short EntityDefinition = 25351;
    private const int EntitySpawn = 25351;
    private const int DisabledEntitySpawn = 25352;
    private const int InvalidEntitySpawn = 25353;

    private static void RunFoundation35EntityScenarios() =>
        RunFoundation35EntityScenariosAsync().GetAwaiter().GetResult();

    private static async Task RunFoundation35EntityScenariosAsync()
    {
        using var scope = new RuntimePersistenceScope(CreateSecondaryDefinitionContext);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        var account = scope.WorldEntryIdentity.ResolveAccountByName(EntryOwner);
        var otherAccount = scope.WorldEntryIdentity.ResolveAccountByName(EntryOther);
        var id = scope.WorldEntryIdentity.ResolveCharacterBySlot(account.AccountId, 0).CharacterId;
        var otherId = scope.WorldEntryIdentity.ResolveCharacterBySlot(otherAccount.AccountId, 1).CharacterId;
        var owner = (await scope.WorldCharacterBootstrap.ReadAsync(account.AccountId, 0, id, token)).Snapshot;
        var other = (await scope.WorldCharacterBootstrap.ReadAsync(otherAccount.AccountId, 1, otherId, token)).Snapshot;
        Check(owner != null && other != null, "Foundation 35 selected SQL identities");
        long petId, partnerId, foreignId;
        // Fixture rows are deliberately invented and confined to the private
        // secondary test database, never live data or client assets.
        using (var db = CreateSecondaryDefinitionContext())
        {
            db.NpcMonster.Add(new NpcMonster { NpcMonsterVNum = EntityDefinition, Name = "entity-fixture",
                Speed = 10, IsHostile = true, MaxHP = 50 });
            db.SaveChanges();
            db.MapMonster.AddRange(new[] {
                new MapMonster { MapMonsterId = EntitySpawn, MapId = DefinitionKey, MonsterVNum = EntityDefinition,
                    MapX = 5, MapY = 1, IsMoving = true },
                new MapMonster { MapMonsterId = DisabledEntitySpawn, MapId = DefinitionKey, MonsterVNum = EntityDefinition,
                    MapX = 2, MapY = 0, IsDisabled = true }
            });
            Mate Make(long character, MateType kind, bool active, double hp) =>
                new() { CharacterId = character, MateType = kind, IsTeamMember = active,
                    Hp = hp, NpcMonsterVNum = EntityDefinition, Name = "entity-fixture" };
            var pet = Make(id, MateType.Pet, true, 50);
            var partner = Make(id, MateType.Partner, true, 50);
            var foreign = Make(otherId, MateType.Pet, true, 50);
            db.Mate.AddRange(new[] { pet, partner, foreign,
                Make(id, MateType.Pet, false, 50), Make(id, MateType.Partner, true, 0) });
            db.SaveChanges();
            petId = pet.MateId; partnerId = partner.MateId; foreignId = foreign.MateId;
        }

        try
        {
            var manifest = await scope.WorldEntities.ReadMapAsync(DefinitionKey, token);
            Check(manifest?.Spawns.Count == 1 && manifest.Spawns[0].Id == EntitySpawn &&
                manifest.Spawns[0].BaseSpeed == 10 && manifest.Map.TerrainVersion == owner.Map.TerrainVersion,
                "real SQL enabled monster and definition; disabled blocked row ignored");
            var mates = await scope.WorldEntities.ReadCompanionsAsync(account.AccountId, 0, id, DefinitionKey, token);
            Check(mates.Count == 2 && mates.Any(m => m.Id == petId) && mates.Any(m => m.Id == partnerId),
                "exact owned active living companions only");
            Equal(null, await scope.WorldEntities.ReadCompanionsAsync(account.AccountId, 0, otherId, DefinitionKey, token),
                "wrong owner denied");
            var foreign = await scope.WorldEntities.ReadCompanionsAsync(otherAccount.AccountId, 1, otherId, DefinitionKey, token);
            Equal(foreignId, foreign.Single().Id, "other roster isolated");
            using (var primary = new RuntimePersistenceScope(CreateContext))
            {
                var separate = await primary.WorldEntities.ReadMapAsync(DefinitionKey, token);
                Check(separate != null && separate.Spawns.Count == 0, "same map id, separate private catalog");
            }
            using (var db = CreateSecondaryDefinitionContext())
            {
                db.MapMonster.Add(new MapMonster { MapMonsterId = InvalidEntitySpawn, MapId = DefinitionKey,
                    MonsterVNum = EntityDefinition, MapX = 2, MapY = 0 });
                db.SaveChanges();
            }
            Equal(null, await scope.WorldEntities.ReadMapAsync(DefinitionKey, token), "blocked enabled spawn fails closed");
            using (var db = CreateSecondaryDefinitionContext())
            {
                db.MapMonster.Remove(db.MapMonster.Find(InvalidEntitySpawn));
                db.SaveChanges();
            }
            using (var canceled = new CancellationTokenSource())
            {
                canceled.Cancel();
                Equal(null, await scope.WorldEntities.ReadMapAsync(DefinitionKey, canceled.Token), "canceled map read");
            }
            Pass("Foundation 35 fixed-catalog SQL entity manifests, ownership, active roster, invalid terrain and cancellation");

            var world = Guid.NewGuid();
            var clock = new NavigationClock();
            var presence = WorldMapPresence.For(scope);
            await using var runtime = await WorldMapEntityRuntime.OpenCoreAsync(scope, world, DefinitionKey, clock, false, token);
            Check(runtime != null, "world runtime opens from SQL");
            Equal(null, await WorldMapEntityRuntime.OpenCoreAsync(scope, world, DefinitionKey, clock, false, token),
                "one runtime generation per map");
            var lease = Guid.NewGuid();
            var peerLease = Guid.NewGuid();
            Check(presence.TryEnter(world, lease, owner) && presence.TryEnter(world, peerLease, other),
                "admitted scoped owners");
            var oldFeed = presence.Subscribe(world, otherId, peerLease);
            Check(oldFeed != null && oldFeed.TryRead(out var oldInitial) && oldInitial.Entities == null,
                "classic map encoder does not opt in");
            var feed = await runtime.SubscribeAsync(presence, world, lease, owner, token);
            Check(feed != null, "entity subscription");
            var first = await feed.ReadAsync(token);
            var initial = await feed.ReadAsync(token);
            var companions = await feed.ReadAsync(token);
            Check(first.Change == WorldMapChange.Initial && initial.Entities.Change == WorldEntityChange.Initial &&
                initial.Entities.Entities.Single().Navigation.Key.Id == EntitySpawn &&
                companions.Entities.Change == WorldEntityChange.Upsert &&
                companions.Entities.Entities.Select(x => x.Navigation.Key.Id).OrderBy(x => x)
                    .SequenceEqual(new[] { petId, partnerId }.OrderBy(x => x)),
                "initial view precedes exact companion spawn delta");
            Check(!oldFeed.TryRead(out var legacyDelta) || legacyDelta.Entities == null, "legacy feed remains entity-free");
            Check(runtime.TrySetMonsterTarget(EntitySpawn, id), "trusted host assigns SQL monster target");
            var tick = runtime.Tick(token);
            Check(tick.Moves == 1 && tick.Changes.Any(c => c.Key.Id == EntitySpawn),
                "SQL monster moves with bounded navigation");
            var moved = await feed.ReadAsync(token);
            Check(moved.Entities.Change == WorldEntityChange.Upsert && moved.Entities.Entities.Any(e =>
                e.Navigation.Key.Id == EntitySpawn && e.Navigation.Position != new NosGm.PathFinder.RouteCell(5, 1)),
                "committed movement published on same stream");
            while (feed.TryRead(out _)) { }
            Check(runtime.DespawnMonster(EntitySpawn) && !runtime.DespawnMonster(EntitySpawn),
                "idempotent despawn");
            Equal(WorldEntityChange.Despawn, (await feed.ReadAsync(token)).Entities.Change, "despawn delta");
            Check(runtime.RespawnMonster(EntitySpawn) && !runtime.RespawnMonster(EntitySpawn),
                "respawn from catalog and no duplicate");
            var respawn = (await feed.ReadAsync(token)).Entities.Entities.Single();
            Check(respawn.Navigation.Position == new NosGm.PathFinder.RouteCell(5, 1), "original SQL spawn restored");

            presence.Leave(world, id, lease);
            var returning = owner with { MapX = 4, MapY = 1 };
            var replacement = Guid.NewGuid();
            Check(presence.TryEnter(world, replacement, returning), "fresh exact lease");
            presence.Leave(world, id, lease);
            var reopened = await runtime.SubscribeAsync(presence, world, replacement, returning, token);
            Check(reopened != null, "reconnect prunes stale actors");
            _ = await reopened.ReadAsync(token);
            var fresh = (await reopened.ReadAsync(token)).Entities;
            Check(fresh.Entities.Count == 1 && fresh.Entities.Single().OwnerId == 0, "no old companions in initial view");
            var freshMates = (await reopened.ReadAsync(token)).Entities.Entities;
            Equal(2, freshMates.Count, "one fresh companion of each kind");
            // Compare the two ordered feeds without a second game packet encoder.
            presence.Leave(world, otherId, peerLease);
            peerLease = Guid.NewGuid();
            Check(presence.TryEnter(world, peerLease, other), "observer returns");
            var observer = await runtime.SubscribeAsync(presence, world, peerLease, other, token);
            Check(observer != null, "observer subscribes to navigation");
            while (observer.TryRead(out _)) { }
            while (reopened.TryRead(out _)) { }
            for (short x = 3; x >= 1; x--)
                Check(presence.Step(world, id, replacement, returning.Map, x, 1, true), "owner step");
            Check(runtime.TrySetMonsterTarget(EntitySpawn, id), "target returning owner");
            for (int i = 0; i < 5; i++)
            {
                clock.Advance(200);
                runtime.Tick(token);
            }
            bool followed = false, pursued = false;
            while (reopened.TryRead(out var update))
            {
                Check(observer.TryRead(out var peerUpdate) && peerUpdate.Map.Revision == update.Map.Revision &&
                    peerUpdate.Change == update.Change, "same ordered revisions");
                if (update.Change != WorldMapChange.Entities) continue;
                Check(peerUpdate.Entities.Entities.SequenceEqual(update.Entities.Entities), "same actor updates");
                foreach (var actor in update.Entities.Entities)
                {
                    var nav = actor.Navigation;
                    followed |= nav.Key.Kind == WorldNavigationKind.Pet && nav.Key.Id == petId && nav.Position.X < 4;
                    pursued |= nav.Key.Kind == WorldNavigationKind.Monster && nav.Key.Id == EntitySpawn && nav.Position.X < 5;
                }
            }
            Check(followed && pursued && !observer.TryRead(out _), "both feeds see follow and pursuit");
            presence.Leave(world, id, replacement);
            Check(observer.TryRead(out var gone) && gone.Entities?.Change == WorldEntityChange.Despawn &&
                gone.Entities.Entities.Any(e => e.OwnerId == id && e.Navigation.Key.Id == petId) &&
                observer.TryRead(out var left) && left.Change == WorldMapChange.Leave &&
                left.Map.Occupants.Single().CharacterId == id, "pet leaves before owner");
            presence.Leave(world, otherId, peerLease);
            clock.Advance(200);
            runtime.Tick(token);
            Equal(0, presence.Read(world, DefinitionKey).Occupants.Count, "exact lifecycle drains occupants");
            Pass("Foundation 35 ordered entity projection, SQL-backed pursuit, despawn/respawn and exact reconnect cleanup");

            await CheckFoundation35SocketAsync(scope, id, token);
            await CheckFoundation36CombatAsync(scope, owner, other, petId, token);
            await CheckFoundation37CombatStatsAsync(scope, owner, other, token);
            await CheckFoundation38SkillsAsync(scope, owner, token);
            await CheckFoundation39MonsterAiAsync(scope, owner, other, token);
            using (var db = CreateSecondaryDefinitionContext())
            {
                Check(db.Mate.Count(m => m.NpcMonsterVNum == EntityDefinition) == 5 &&
                    db.MapMonster.Find(EntitySpawn).MapX == 5 && db.MapMonster.Find(EntitySpawn).MapY == 1,
                    "navigation did not alter stored companion roster or spawn rows");
            }
        }
        finally
        {
            using var db = CreateSecondaryDefinitionContext();
            db.Mate.RemoveRange(db.Mate.Where(m => m.NpcMonsterVNum == EntityDefinition));
            db.MapMonster.RemoveRange(db.MapMonster.Where(m => m.MonsterVNum == EntityDefinition));
            db.SaveChanges();
            db.NpcMonster.Remove(db.NpcMonster.Find(EntityDefinition));
            db.SaveChanges();
        }
    }

    // Actual loopback TCP and production scheduler; only the test wire codec
    // and authority port are synthetic. Existing real authority tests remain.
    private sealed class EntityTestPolicy(WorldMapEntityRuntime runtime) : IngressPolicy, IModernWorldEntityPolicy
    {
        private long _revision;
        public WorldMapEntityRuntime ResolveEntityRuntime(WorldMapDefinition map) => runtime;
        public ReadOnlyMemory<byte> EncodeMapUpdate(WorldMapUpdate update)
        {
            Check(update.Map.Revision > _revision && update.Map.MapId == DefinitionKey &&
                update.Map.WorldId == runtime.WorldId, "ordered entity wire updates");
            _revision = update.Map.Revision;
            var entities = update.Entities;
            var line = entities == null ? update.Change.ToString() :
                $"{entities.Change}|{string.Join(",", entities.Entities.Select(e =>
                    $"{e.Navigation.Key.Kind}:{e.Navigation.Key.Id}:{e.Navigation.Position.X}:{e.Navigation.Position.Y}:{e.Navigation.State}"))}";
            return System.Text.Encoding.ASCII.GetBytes(line + "\n");
        }
    }

    private static async Task CheckFoundation35SocketAsync(RuntimePersistenceScope scope, long characterId, CancellationToken token)
    {
        var world = Guid.NewGuid();
        await using var runtime = await WorldMapEntityRuntime.OpenAsync(scope, world, DefinitionKey, token);
        Check(runtime != null, "paced SQL entity runtime");
        var policy = new EntityTestPolicy(runtime);
        var options = new WorldAdmissionIngressOptions(2, TimeSpan.FromSeconds(10),
            TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(30));
        await using var server = new ModernTcpServer(new IPEndPoint(IPAddress.Loopback, 0), true,
            1, 8, 8192, TimeSpan.FromSeconds(10), connection =>
                new ModernWorldIngressSession(new ModernWorldAdmissionIngress(connection,
                    new ModernWorldSessionAdmission(scope, new SocketLeaseProbe(connection, Result.Success), world),
                    policy, options)));
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(server.LocalEndPoint.Address, server.LocalEndPoint.Port, token);
        await client.GetStream().WriteAsync(ParameterFrame("65535 1")
            .Concat(PacketFrame("0 fixture-entry-one", 1)).Concat(PacketFrame("1 fixture-entry-two", 1))
            .Concat(PacketFrame("2 fixture-select", 1)).ToArray(), token);
        using var reader = new System.IO.StreamReader(client.GetStream());
        Equal("Initial", await reader.ReadLineAsync(token), "ordinary map initial first");
        Check((await reader.ReadLineAsync(token)).StartsWith($"Initial|Monster:{EntitySpawn}:5:1:"),
            "actual TCP initial SQL spawn");
        var spawnDelta = await reader.ReadLineAsync(token);
        Check(spawnDelta.StartsWith("Upsert|") && spawnDelta.Contains("Pet:") && spawnDelta.Contains("Partner:"),
            "actual TCP active companions");
        Check(runtime.TrySetMonsterTarget(EntitySpawn, characterId), "trusted target after authorized subscription");
        string update;
        do
        {
            update = await reader.ReadLineAsync(token);
            Check(update != null, "socket remains open");
        } while (!update.Contains($"Monster:{EntitySpawn}:") || !update.Contains(":Pursuing"));
        Check(!update.Contains($"Monster:{EntitySpawn}:5:1:"), "timer committed movement sent over TCP");
        client.Close();
        Equal(Result.Success, await policy.Closed.Task.WaitAsync(token), "socket closes exact session");
        Equal(0, WorldMapPresence.For(scope).Read(world, DefinitionKey).Occupants.Count, "EOF detaches before notification");
        await server.StopAsync().WaitAsync(token);
        Equal(0, server.ActiveConnections, "drained listener");
        Pass("Foundation 35 real loopback ordered entity stream and scheduled movement, isolated SQL with controlled authority");
    }
}
#endif
