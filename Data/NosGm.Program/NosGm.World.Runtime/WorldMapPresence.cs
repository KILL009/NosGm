using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using NosGm.DAL;
using NosGm.Core.Networking.Modern;
using NosGm.PathFinder;
using System.Threading;
using System.Threading.Tasks;

namespace NosGm.World.Runtime;

// Host-only projection. Neither account credentials nor the authority lease
// are part of the synchronization surface.
public readonly record struct WorldMapOccupant(long CharacterId, short X, short Y);
public sealed record WorldMapSnapshot(Guid WorldId, short MapId, long Revision,
    IReadOnlyList<WorldMapOccupant> Occupants);

public readonly record struct WorldDefeat(WorldCombatHandle Monster, WorldCombatHandle Player, int X, int Y);

public enum WorldMapChange { Initial, Enter, Leave, Move, Correction, Entities, Combat }
public enum WorldEntityChange { Initial, Upsert, Despawn }
public readonly record struct WorldEntityView(WorldNavigationEntity Navigation, short DefinitionId, long OwnerId, byte EffectiveSpeed);
public sealed record WorldEntityBatch(WorldEntityChange Change, IReadOnlyList<WorldEntityView> Entities);
internal readonly record struct WorldTrackedEntity(WorldEntityView View, Guid OwnerLease);
public sealed record WorldMapUpdate(WorldMapChange Change, WorldMapSnapshot Map)
{
    internal long Queued { get; init; }
    public WorldEntityBatch Entities { get; init; }
    public WorldCombatBatch Combat { get; init; }
}

public sealed partial class WorldMapPresence
{
    private static readonly ConditionalWeakTable<RuntimePersistenceScope, WorldMapPresence> Scopes = new();
    private readonly object _gate = new();
    private readonly Dictionary<(Guid World, long Character), (Guid Lease, short Map, string Terrain)> _owners = new();
    private readonly Dictionary<(Guid World, short Map), Dictionary<long, WorldMapOccupant>> _maps = new();
    private readonly Dictionary<(Guid World, short Map), Dictionary<long, Channel<WorldMapUpdate>>> _feeds = new();
    private sealed class EntityProjection
    {
        internal Guid RuntimeId;
        internal string Terrain;
        internal readonly Dictionary<WorldNavigationKey, WorldTrackedEntity> Entities = new();
        internal readonly HashSet<long> Subscribers = new();
        internal bool CombatEnabled;
        // One latest defeat per spawn, bounded by the map roster.
        internal readonly Dictionary<long, WorldDefeat> Defeats = new();
        internal readonly HashSet<long> CombatSubscribers = new();
        internal readonly HashSet<long> CombatEligible = new();
        internal readonly Dictionary<WorldCombatKey, WorldCombatant> Combatants = new();
    }
    private readonly Dictionary<(Guid World, short Map), EntityProjection> _entities = new();
    private long _revision;
    private readonly WorldRouteCache _routes = new();

    internal async Task<RouteResult?> PlanAsync(Guid world, long id, Guid lease, WorldMapDefinition map,
        RouteCell target, CancellationToken token)
    {
        RouteCell origin;
        lock (_gate)
        {
            if (!_owners.TryGetValue((world, id), out var owner) || owner.Lease != lease ||
                owner.Map != map.MapId || owner.Terrain != map.TerrainVersion) return null;
            var key = (world, owner.Map);
            if (!_feeds.TryGetValue(key, out var peers) || !peers.ContainsKey(id)) return null;
            var current = _maps[key][id];
            origin = new(current.X, current.Y);
        }
        // The immutable terrain and origin are captured under the membership lock.
        // Search and its bounded cache never run while holding that lock.
        return await _routes.FindAsync(world, map, origin, target, token).ConfigureAwait(false);
    }

    // Trusted navigation uses only currently enrolled players on the exact
    // map terrain. The lease never leaves the internal target handle.
    internal bool TryCaptureNavigationTarget(Guid world, WorldMapDefinition map, long id,
        out WorldNavigationTarget target)
    {
        lock (_gate)
        {
            target = default;
            var key = (world, map.MapId);
            if (!_owners.TryGetValue((world, id), out var owner) || owner.Map != map.MapId ||
                owner.Terrain != map.TerrainVersion ||
                !_feeds.TryGetValue(key, out var peers) || !peers.ContainsKey(id)) return false;
            var member = _maps[key][id];
            target = new(id, owner.Lease, new(member.X, member.Y));
            return true;
        }
    }

    // Called only by the serial map navigation tick after terrain validation.
    // Recheck the captured target and apply one position atomically with
    // respect to player departure or movement. No host callback under this lock.
    internal bool TryCommitNavigationStep(Guid world, WorldMapDefinition map,
        WorldNavigationTarget expected, WorldNavigationActor actor, RouteCell next)
    {
        lock (_gate)
        {
            var key = (world, map.MapId);
            if (!_owners.TryGetValue((world, expected.CharacterId), out var owner) ||
                owner.Lease != expected.Lease || owner.Map != map.MapId || owner.Terrain != map.TerrainVersion ||
                !_feeds.TryGetValue(key, out var peers) || !peers.ContainsKey(expected.CharacterId)) return false;
            var member = _maps[key][expected.CharacterId];
            if (new RouteCell(member.X, member.Y) != expected.Position) return false;
            actor.Position = next;
            return true;
        }
    }

    // A creature-to-creature movement step is committed while navigation has
    // both actor positions locked. Recheck the source and target companion
    // owner leases against movement/logout under the presence lock.
    internal bool TryCommitCreatureStep(Guid world, WorldMapDefinition map, WorldNavigationActor actor, RouteCell next,
        WorldNavigationTarget? sourceOwner, WorldNavigationTarget? targetOwner)
    {
        lock (_gate)
        {
            bool Live(WorldNavigationTarget expected) =>
                _owners.TryGetValue((world, expected.CharacterId), out var owner) &&
                owner.Lease == expected.Lease && owner.Map == map.MapId && owner.Terrain == map.TerrainVersion &&
                _feeds.TryGetValue((world, map.MapId), out var peers) && peers.ContainsKey(expected.CharacterId);
            if ((sourceOwner.HasValue && !Live(sourceOwner.Value)) ||
                (targetOwner.HasValue && !Live(targetOwner.Value))) return false;
            actor.Position = next;
            return true;
        }
    }

    // Enrollment and the initial view share the same lock as departures.
    // Only prepared, opted-in sessions see each other. Never run a host
    // callback or wait for a socket while holding this lock.
    internal ChannelReader<WorldMapUpdate> Subscribe(Guid world, long id, Guid lease, Guid? entityRuntime = null, bool combat = false, bool combatEligible = false)
    {
        lock (_gate)
        {
            if (!_owners.TryGetValue((world, id), out var owner) || owner.Lease != lease) return null;
            var key = (world, owner.Map);
            EntityProjection projection = null;
            if (entityRuntime.HasValue && (!_entities.TryGetValue(key, out projection) ||
                projection.RuntimeId != entityRuntime.Value || projection.Terrain != owner.Terrain)) return null;
            if (combat && (projection == null || !projection.CombatEnabled)) return null;
            if (!_feeds.TryGetValue(key, out var peers))
                _feeds.Add(key, peers = new());
            if (peers.ContainsKey(id)) return null;

            var channel = Channel.CreateBounded<WorldMapUpdate>(new BoundedChannelOptions(256)
            {
                SingleReader = true, AllowSynchronousContinuations = false,
                FullMode = BoundedChannelFullMode.Wait
            });
            var members = _maps[key];
            var others = peers.Keys.OrderBy(x => x).Select(x => members[x]).ToArray();
            long revision = ++_revision;
            channel.Writer.TryWrite(new(WorldMapChange.Initial,
                new(world, owner.Map, revision, Array.AsReadOnly(others))));
            Notify(peers, WorldMapChange.Enter, world, owner.Map, revision, members[id]);
            peers.Add(id, channel);
            if (projection != null)
            {
                projection.Subscribers.Add(id);
                channel.Writer.TryWrite(EntityUpdate(world, owner.Map, ++_revision, WorldEntityChange.Initial,
                    projection.Entities.Values.Select(e => e.View).ToArray()));
                if (combat)
                {
                    projection.CombatSubscribers.Add(id);
                    if (combatEligible) projection.CombatEligible.Add(id);
                    channel.Writer.TryWrite(CombatUpdate(world, owner.Map, ++_revision, WorldCombatChange.Initial,
                        projection.Combatants.Values.Select(c => c.View).ToArray(), Array.Empty<WorldCombatHit>()));
                }
            }
            return channel.Reader;
        }
    }

    // Install exactly one generation per base map. Entity consumers opt in;
    // old map encoders never receive these batches. All projection and feed
    // changes share the membership lock, never a socket or navigation callback.
    internal bool InstallEntities(Guid world, WorldMapDefinition map, Guid runtimeId, WorldTrackedEntity[] initial, bool combatEnabled = false)
    {
        lock (_gate)
        {
            var key = (world, map.MapId);
            if (_entities.ContainsKey(key) || initial.Length > WorldMapNavigation.MaxActors) return false;
            var projection = new EntityProjection { RuntimeId = runtimeId, Terrain = map.TerrainVersion, CombatEnabled = combatEnabled };
            foreach (var entity in initial)
            {
                if (entity.View.OwnerId != 0 || !projection.Entities.TryAdd(entity.View.Navigation.Key, entity))
                    return false;
            }
            _entities.Add(key, projection);
            return true;
        }
    }

    private static WorldMapUpdate EntityUpdate(Guid world, short map, long revision,
        WorldEntityChange change, WorldEntityView[] views) =>
        new(WorldMapChange.Entities, new(world, map, revision, Array.Empty<WorldMapOccupant>()))
        { Entities = new(change, Array.AsReadOnly(views)) };

    private void NotifyEntities((Guid World, short Map) key, EntityProjection projection,
        WorldEntityChange change, WorldEntityView[] views)
    {
        if (views.Length == 0 || !_feeds.TryGetValue(key, out var peers)) return;
        var update = EntityUpdate(key.World, key.Map, ++_revision, change, views);
        foreach (var id in projection.Subscribers)
            if (peers.TryGetValue(id, out var peer) && !peer.Writer.TryWrite(update))
                peer.Writer.TryComplete(new InvalidOperationException("Map feed full"));
    }

    internal bool PublishEntities(Guid world, short map, Guid runtimeId, WorldTrackedEntity[] upserts)
    {
        lock (_gate)
        {
            var key = (world, map);
            if (!_entities.TryGetValue(key, out var projection) || projection.RuntimeId != runtimeId) return false;
            // Validate the whole batch before changing a projection. Exact owner
            // lease and opted-in membership prevent stale reconnect publication.
            foreach (var e in upserts)
            {
                if (e.View.OwnerId != 0 &&
                    (!_owners.TryGetValue((world, e.View.OwnerId), out var owner) ||
                     owner.Lease != e.OwnerLease || owner.Map != map || owner.Terrain != projection.Terrain ||
                     !projection.Subscribers.Contains(e.View.OwnerId))) return false;
                if (projection.Entities.TryGetValue(e.View.Navigation.Key, out var previous) &&
                    (previous.OwnerLease != e.OwnerLease || previous.View.OwnerId != e.View.OwnerId)) return false;
            }
            if (projection.Entities.Count + upserts.Count(e => !projection.Entities.ContainsKey(e.View.Navigation.Key)) >
                WorldMapNavigation.MaxActors) return false;
            var changed = new List<WorldEntityView>();
            foreach (var e in upserts)
            {
                if (projection.Entities.TryGetValue(e.View.Navigation.Key, out var old) && old == e) continue;
                projection.Entities[e.View.Navigation.Key] = e;
                changed.Add(e.View);
            }
            NotifyEntities(key, projection, WorldEntityChange.Upsert, changed.ToArray());
            return true;
        }
    }

    // One tick produces one ordered batch for all successful actors. A stale
    // owner is rejected individually, and a tick can never recreate a removed
    // projection. This avoids per-actor fan-out and stale resurrection.
    internal WorldNavigationKey[] PublishEntityTick(Guid world, short map, Guid runtimeId, WorldTrackedEntity[] upserts)
    {
        lock (_gate)
        {
            var key = (world, map);
            if (!_entities.TryGetValue(key, out var projection) || projection.RuntimeId != runtimeId) return null;
            var rejected = new List<WorldNavigationKey>();
            var changed = new List<WorldEntityView>();
            foreach (var e in upserts)
            {
                var entity = e.View.Navigation.Key;
                if (!projection.Entities.TryGetValue(entity, out var old) || old.OwnerLease != e.OwnerLease ||
                    old.View.OwnerId != e.View.OwnerId ||
                    (e.View.OwnerId != 0 && (!_owners.TryGetValue((world, e.View.OwnerId), out var owner) ||
                      owner.Lease != e.OwnerLease || owner.Map != map || owner.Terrain != projection.Terrain ||
                      !projection.Subscribers.Contains(e.View.OwnerId))))
                {
                    rejected.Add(entity);
                    continue;
                }
                if (old == e) continue;
                projection.Entities[entity] = e;
                changed.Add(e.View);
            }
            NotifyEntities(key, projection, WorldEntityChange.Upsert, changed.ToArray());
            return rejected.ToArray();
        }
    }

    private static WorldMapUpdate CombatUpdate(Guid world, short map, long revision, WorldCombatChange change,
        WorldCombatView[] combatants, WorldCombatHit[] hits, WorldSkillEvent[] skills = null) =>
        new(WorldMapChange.Combat, new(world, map, revision, Array.Empty<WorldMapOccupant>()))
        { Combat = new(change, Array.AsReadOnly(combatants), Array.AsReadOnly(hits))
          { SkillEvents = Array.AsReadOnly(skills ?? Array.Empty<WorldSkillEvent>()) } };

    private void NotifyCombat((Guid World, short Map) key, EntityProjection projection, WorldCombatChange change,
        WorldCombatView[] combatants, WorldCombatHit[] hits, WorldSkillEvent[] skills = null)
    {
        if (!_feeds.TryGetValue(key, out var peers) || projection.CombatSubscribers.Count == 0) return;
        foreach (var hit in hits)
        {
            if (hit.RemainingHealth != 0 || hit.Target.Key.Kind != WorldCombatKind.Monster ||
                hit.Attacker.Key.Kind != WorldCombatKind.Player) continue;
            var entity = projection.Entities[new WorldNavigationKey(WorldNavigationKind.Monster, hit.Target.Key.Id)];
            var cell = entity.View.Navigation.Position;
            projection.Defeats[hit.Target.Key.Id] = new(hit.Target, hit.Attacker, cell.X, cell.Y);
        }
        var update = CombatUpdate(key.World, key.Map, ++_revision, change, combatants, hits, skills);
        foreach (var id in projection.CombatSubscribers)
            if (peers.TryGetValue(id, out var peer) && !peer.Writer.TryWrite(update))
                peer.Writer.TryComplete(new InvalidOperationException("Map feed full"));
    }

    // All current positions and owner leases are read under the same gate as
    // movement and disconnect. No external callback or SQL is run here.
    private bool TryCombatPosition((Guid World, short Map) key, EntityProjection projection,
        WorldCombatant state, out RouteCell position)
    {
        position = default;
        if (state.OwnerId != 0 &&
            (!_owners.TryGetValue((key.World, state.OwnerId), out var owner) ||
             owner.Lease != state.OwnerLease || owner.Map != key.Map || owner.Terrain != projection.Terrain ||
             !projection.CombatSubscribers.Contains(state.OwnerId) || !projection.CombatEligible.Contains(state.OwnerId))) return false;
        if (state.Handle.Key.Kind == WorldCombatKind.Player)
        {
            if (state.OwnerId != state.Handle.Key.Id || !_maps.TryGetValue(key, out var members) ||
                !members.TryGetValue(state.OwnerId, out var member)) return false;
            position = new(member.X, member.Y);
            return true;
        }
        if (state.OwnerId != 0 && (!projection.Combatants.TryGetValue(new(WorldCombatKind.Player, state.OwnerId), out var leader) ||
            leader.Health <= 0 || leader.OwnerLease != state.OwnerLease)) return false;
        var navigationKey = WorldCombatGeometry.NavigationKey(state.Handle.Key);
        if (!navigationKey.HasValue || !projection.Entities.TryGetValue(navigationKey.Value, out var entity) ||
            entity.OwnerLease != state.OwnerLease || entity.View.OwnerId != state.OwnerId) return false;
        position = entity.View.Navigation.Position;
        return true;
    }

    internal bool RestorePlayerMana(Guid world, short map, Guid runtimeId, WorldCombatant state, int amount)
    {
        lock (_gate)
        {
            var key = (world, map);
            if (!_entities.TryGetValue(key, out var projection) || projection.RuntimeId != runtimeId ||
                !IsCurrentCombatant(key, projection, state, out _) || state.Mana >= state.Profile.MaxMana)
                return false;
            state.Mana += Math.Min(amount, state.Profile.MaxMana - state.Mana);
            NotifyCombat(key, projection, WorldCombatChange.Upsert, new[] { state.View }, Array.Empty<WorldCombatHit>());
            return true;
        }
    }

    internal bool RegisterCombatant(Guid world, short map, Guid runtimeId, WorldCombatant state)
    {
        lock (_gate)
        {
            var key = (world, map);
            if (!_entities.TryGetValue(key, out var projection) || projection.RuntimeId != runtimeId ||
                !projection.CombatEnabled || !TryCombatPosition(key, projection, state, out _) ||
                !projection.Combatants.TryAdd(state.Handle.Key, state)) return false;
            NotifyCombat(key, projection, WorldCombatChange.Upsert, new[] { state.View }, Array.Empty<WorldCombatHit>());
            return true;
        }
    }

    internal HashSet<WorldCombatHandle> CurrentCombatants(Guid world, short map, Guid runtimeId)
    {
        lock (_gate)
        {
            var key = (world, map);
            if (!_entities.TryGetValue(key, out var projection) || projection.RuntimeId != runtimeId)
                return new();
            return projection.Combatants.Values.Select(c => c.Handle).ToHashSet();
        }
    }

    internal bool CombatPairCurrent(Guid world, short map, Guid runtimeId, WorldCombatant attacker, WorldCombatant target)
    {
        lock (_gate)
        {
            var key = (world, map);
            return _entities.TryGetValue(key, out var projection) && projection.RuntimeId == runtimeId &&
                IsCurrentCombatant(key, projection, attacker, out _) &&
                IsCurrentCombatant(key, projection, target, out var to) && WorldCombatGeometry.WithinLeash(attacker, to);
        }
    }

    private bool IsCurrentCombatant((Guid World, short Map) key, EntityProjection projection, WorldCombatant state,
        out RouteCell position)
    {
        position = default;
        return state.Health > 0 && projection.Combatants.TryGetValue(state.Handle.Key, out var current) &&
            ReferenceEquals(state, current) && TryCombatPosition(key, projection, state, out position);
    }

    // The runtime has already applied monotonic cooldown and a bounded round
    // robin budget. Commit live damage and publish one ordered hit batch
    // atomically with move/leave. Each subsequent hit sees earlier deaths.
    internal WorldCombatHit[] CommitCombatTick(Guid world, WorldMapDefinition map, Guid runtimeId,
        (WorldCombatant Attacker, WorldCombatant Target)[] attempts)
    {
        lock (_gate)
        {
            var key = (world, map.MapId);
            if (!_entities.TryGetValue(key, out var projection) || projection.RuntimeId != runtimeId ||
                projection.Terrain != map.TerrainVersion || !projection.CombatEnabled) return Array.Empty<WorldCombatHit>();
            var hits = new List<WorldCombatHit>();
            var changed = new Dictionary<WorldCombatKey, WorldCombatView>();
            foreach (var (attacker, target) in attempts)
            {
                if (attacker.AttackBlocked || attacker.Skills.Pending.HasValue ||
                    attacker.MonsterAi is { BasicAllowed: false } || attacker.Target != target.Handle || !WorldCombatGeometry.Opposed(attacker.Handle.Key, target.Handle.Key) ||
                    !IsCurrentCombatant(key, projection, attacker, out var from) ||
                    !IsCurrentCombatant(key, projection, target, out var to) ||
                    !WorldCombatGeometry.WithinLeash(attacker, to) ||
                    !WorldCombatGeometry.CanHit(from, to, attacker.Profile.Range, map.CanEnter)) continue;
                var (damage, outcome) = WorldCombatRules.ResolveDamage(attacker.EffectiveStats, target.EffectiveStats, target.Health);
                target.Health -= damage;
                // Death clears temporary effects before the final health view.
                if (target.Health == 0) DefeatSkillTarget(projection, target, changed);
                // Even a completely mitigated or immune hit spends cooldown.
                hits.Add(new(attacker.Handle, target.Handle, damage, target.Health)
                { Outcome = outcome, DamageKind = attacker.EffectiveStats.DamageKind });
                changed[target.Handle.Key] = target.View;
            }
            if (hits.Count != 0)
                NotifyCombat(key, projection, WorldCombatChange.Hits, changed.Values.ToArray(), hits.ToArray());
            return hits.ToArray();
        }
    }

    private void RemoveCombatants((Guid World, short Map) key, EntityProjection projection, WorldCombatant[] states)
    {
        if (states.Length == 0) return;
        foreach (var state in states)
        {
            projection.Combatants.Remove(state.Handle.Key);
            state.Skills.ClearActions();
        }
        var changed = new Dictionary<WorldCombatKey, WorldCombatView>();
        foreach (var state in states) InvalidateSkillReferences(projection, state.Handle, changed);
        if (changed.Count != 0)
            NotifyCombat(key, projection, WorldCombatChange.Upsert, changed.Values.ToArray(), Array.Empty<WorldCombatHit>());
        NotifyCombat(key, projection, WorldCombatChange.Remove, states.Select(c => c.View).ToArray(),
            Array.Empty<WorldCombatHit>());
    }

    internal WorldDefeat? LastDefeat(Guid world, short map, Guid runtimeId, WorldCombatHandle monster)
    {
        lock (_gate)
            return _entities.TryGetValue((world, map), out var projection) && projection.RuntimeId == runtimeId &&
                projection.Defeats.TryGetValue(monster.Key.Id, out var kill) && kill.Monster == monster ? kill : null;
    }

    internal bool IsEntitySubscriber(Guid world, short map, Guid runtimeId, long characterId)
    {
        lock (_gate)
            return _entities.TryGetValue((world, map), out var projection) &&
                projection.RuntimeId == runtimeId && projection.Subscribers.Contains(characterId);
    }

    internal void RemoveEntity(Guid world, short map, Guid runtimeId, WorldNavigationKey entity, Guid ownerLease)
    {
        lock (_gate)
        {
            var key = (world, map);
            if (!_entities.TryGetValue(key, out var projection) || projection.RuntimeId != runtimeId ||
                !projection.Entities.TryGetValue(entity, out var row) || row.OwnerLease != ownerLease) return;
            projection.Entities.Remove(entity);
            if (projection.Combatants.TryGetValue(WorldCombatGeometry.CombatKey(entity), out var combatant))
                RemoveCombatants(key, projection, new[] { combatant });
            NotifyEntities(key, projection, WorldEntityChange.Despawn, new[] { row.View });
        }
    }

    internal void UninstallEntities(Guid world, short map, Guid runtimeId)
    {
        lock (_gate)
        {
            var key = (world, map);
            if (!_entities.TryGetValue(key, out var projection) || projection.RuntimeId != runtimeId) return;
            _entities.Remove(key);
            if (_feeds.TryGetValue(key, out var peers))
                foreach (var id in projection.Subscribers)
                    if (peers.TryGetValue(id, out var peer))
                        peer.Writer.TryComplete(new InvalidOperationException("Entity runtime stopped"));
        }
    }

    private static void Notify(Dictionary<long, Channel<WorldMapUpdate>> peers, WorldMapChange change,
        Guid world, short map, long revision, WorldMapOccupant occupant)
    {
        if (peers.Count == 0) return;
        var update = new WorldMapUpdate(change, new(world, map, revision, Array.AsReadOnly(new[] { occupant }))) { Queued = WorldTiming.Now() };
        foreach (var peer in peers.Values)
        {
            // A missed delta invalidates this view. Terminate only that feed.
            if (!peer.Writer.TryWrite(update)) peer.Writer.TryComplete(new InvalidOperationException("Map feed full"));
        }
    }

    private WorldMapPresence() { }

    // All connections on a host share the existing catalog scope. Its lifetime
    // bounds the registry, which holds no reference back to the host or sockets.
    public static WorldMapPresence For(RuntimePersistenceScope scope) =>
        Scopes.GetValue(scope, static _ => new WorldMapPresence());

    internal bool TryEnter(Guid world, Guid lease, WorldCharacterBootstrap character)
    {
        if (world == Guid.Empty || lease == Guid.Empty || character == null || character.CharacterId <= 0)
            return false;
        lock (_gate)
        {
            var id = character.CharacterId;
            if (!_owners.TryAdd((world, id), (lease, character.MapId, character.Map?.TerrainVersion))) return false;
            var key = (world, character.MapId);
            if (!_maps.TryGetValue(key, out var members))
                _maps.Add(key, members = new());
            members.Add(id, new(id, character.MapX, character.MapY));
            _revision++;
            return true;
        }
    }

    // Called by the one paced worker for this session. Resolve the origin
    // from the live lease, never from client input or the login snapshot.
    internal bool Step(Guid world, long id, Guid lease, WorldMapDefinition map, short x, short y, bool canMove)
    {
        long waiting = WorldTiming.Now();
        lock (_gate)
        {
            WorldTiming.End(WorldTiming.Stage.MapLock, waiting);
            if (!_owners.TryGetValue((world, id), out var owner) || owner.Lease != lease ||
                owner.Map != map.MapId || owner.Terrain != map.TerrainVersion) return false;
            var key = (world, owner.Map);
            if (!_feeds.TryGetValue(key, out var peers) || !peers.TryGetValue(id, out var self)) return false;
            var members = _maps[key];
            var current = members[id];
            if (current.X == x && current.Y == y) return false;
            short nx = (short)(current.X + Math.Sign(x - current.X));
            short ny = (short)(current.Y + Math.Sign(y - current.Y));
            if (!canMove || Math.Abs(x - current.X) > 1 || Math.Abs(y - current.Y) > 1 || !map.CanEnter(x, y) || !map.CanEnter(nx, ny) ||
                (nx != current.X && ny != current.Y &&
                 (!map.CanEnter(nx, current.Y) || !map.CanEnter(current.X, ny))))
            {
                // Only the rejected mover needs to resynchronize.
                var fix = new WorldMapUpdate(WorldMapChange.Correction,
                    new(world, owner.Map, ++_revision, Array.AsReadOnly(new[] { current })));
                if (!self.Writer.TryWrite(fix)) self.Writer.TryComplete(new InvalidOperationException("Map feed full"));
                return false;
            }
            var next = new WorldMapOccupant(id, nx, ny);
            members[id] = next;
            long fanout = WorldTiming.Now();
            Notify(peers, WorldMapChange.Move, world, owner.Map, ++_revision, next);
            WorldTiming.End(WorldTiming.Stage.Fanout, fanout);
            return true;
        }
    }

    internal void Leave(Guid world, long characterId, Guid lease)
    {
        lock (_gate)
        {
            var owner = (world, characterId);
            if (!_owners.TryGetValue(owner, out var entry) || entry.Lease != lease) return;
            var key = (world, entry.Map);
            var members = _maps[key];
            if (_entities.TryGetValue(key, out var projection))
            {
                projection.Subscribers.Remove(characterId);
                projection.CombatSubscribers.Remove(characterId);
                projection.CombatEligible.Remove(characterId);
                var combatDeparted = projection.Combatants.Values.Where(c => c.OwnerId == characterId && c.OwnerLease == lease).ToArray();
                RemoveCombatants(key, projection, combatDeparted);
                var departed = projection.Entities.Values.Where(e => e.View.OwnerId == characterId && e.OwnerLease == lease).ToArray();
                foreach (var entity in departed) projection.Entities.Remove(entity.View.Navigation.Key);
                NotifyEntities(key, projection, WorldEntityChange.Despawn, departed.Select(e => e.View).ToArray());
            }
            if (_feeds.TryGetValue(key, out var peers) && peers.Remove(characterId, out var channel))
            {
                channel.Writer.TryComplete();
                Notify(peers, WorldMapChange.Leave, world, entry.Map, _revision + 1, members[characterId]);
                if (peers.Count == 0) _feeds.Remove(key);
            }
            members.Remove(characterId);
            if (members.Count == 0) _maps.Remove(key);
            _owners.Remove(owner);
            _revision++;
        }
    }

    // Revision is scope-wide. Compare only snapshots from this same scope.
    public WorldMapSnapshot Read(Guid world, short mapId)
    {
        WorldMapOccupant[] copy;
        long revision;
        lock (_gate)
        {
            revision = _revision;
            copy = _maps.TryGetValue((world, mapId), out var members)
                ? members.Values.ToArray() : Array.Empty<WorldMapOccupant>();
        }
        Array.Sort(copy, static (a, b) => a.CharacterId.CompareTo(b.CharacterId));
        return new(world, mapId, revision, Array.AsReadOnly(copy));
    }
}
