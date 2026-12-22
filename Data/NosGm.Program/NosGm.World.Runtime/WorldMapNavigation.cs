using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NosGm.DAL;
using NosGm.PathFinder;

namespace NosGm.World.Runtime;

public enum WorldNavigationKind { Monster, Pet, Partner }
public enum WorldNavigationState { Idle, Pursuing, Following, InRange, Returning, Waiting, Frozen, Removed }
public readonly record struct WorldNavigationKey(WorldNavigationKind Kind, long Id);
public readonly record struct WorldNavigationEntity(WorldNavigationKey Key, RouteCell Position, WorldNavigationState State);
public sealed record WorldNavigationTick(IReadOnlyList<WorldNavigationEntity> Changes, int Decisions,
    int FieldBuilds, int FieldHits, int FallbackSearches, int Moves, bool Interrupted = false);

internal readonly record struct WorldNavigationTarget(long CharacterId, Guid Lease, RouteCell Position);
internal sealed class WorldNavigationActor
{
    internal WorldNavigationKey Key;
    internal RouteCell Spawn;
    internal RouteCell Position;
    internal WorldNavigationTarget? Target;
    internal WorldNavigationKey? EntityTarget;
    internal int AttackRange;
    internal WorldNavigationState State;
    internal byte Speed;
    internal long? LastDecision;
    internal WorldNavigationEntity View => new(Key, Position, State);
}

/// <summary>
/// Trusted host-owned base-map navigation scheduler. The host is responsible
/// for spawning authorized entities, selecting attackable targets, supplying
/// effective speeds and publishing the resulting snapshots. This service
/// never grants ownership, performs combat, teleports, or writes character rows.
/// </summary>
public sealed class WorldMapNavigation : IDisposable
{
    public const int MaxActors = 1024;
    public const int MaxDecisionsPerTick = 256;
    public const int MaxFieldBuildsPerTick = 4;
    public const int MaxFallbacksPerTick = 8;
    public const int FieldCapacity = 16;
    private const int MonsterLeash = 32;
    private readonly object _gate = new();
    private readonly WorldMapPresence _presence;
    private readonly Guid _world;
    private readonly WorldMapDefinition _map;
    private readonly TimeProvider _clock;
    private readonly Dictionary<WorldNavigationKey, WorldNavigationActor> _actors = new();
    private readonly LinkedList<(RouteCell Goal, BoundedFlowField Field)> _recent = new();
    private readonly Dictionary<RouteCell, LinkedListNode<(RouteCell Goal, BoundedFlowField Field)>> _fields = new();
    private int _cursor;
    private long? _lastTick;
    private bool _disposed;

    public WorldMapNavigation(WorldMapPresence presence, Guid world, WorldMapDefinition map, TimeProvider clock = null)
    {
        _presence = presence ?? throw new ArgumentNullException(nameof(presence));
        if (world == Guid.Empty) throw new ArgumentException("World identity required.", nameof(world));
        _world = world;
        _map = map ?? throw new ArgumentNullException(nameof(map));
        if (map.TerrainVersion == null) throw new ArgumentException("Validated terrain required.", nameof(map));
        _clock = clock ?? TimeProvider.System;
    }

    public bool TryAddMonster(long monsterId, RouteCell spawn, byte effectiveSpeed)
    {
        lock (_gate)
            return TryAdd(new(WorldNavigationKind.Monster, monsterId), spawn, effectiveSpeed, null);
    }

    // Only the trusted host may register a mate it already authorized.
    // Owner handles are scoped to the current exact player lease.
    public bool TryAddCompanion(WorldNavigationKind kind, long mateId, long ownerId,
        RouteCell spawn, byte effectiveSpeed) =>
        TryAddCompanion(kind, mateId, ownerId, spawn, effectiveSpeed, null);

    internal bool TryAddCompanion(WorldNavigationKind kind, long mateId, long ownerId,
        RouteCell spawn, byte effectiveSpeed, Guid? expectedLease)
    {
        if (kind != WorldNavigationKind.Pet && kind != WorldNavigationKind.Partner) return false;
        lock (_gate)
        {
            if (_disposed || !_presence.TryCaptureNavigationTarget(_world, _map, ownerId, out var owner) ||
                (expectedLease.HasValue && owner.Lease != expectedLease.Value)) return false;
            return TryAdd(new(kind, mateId), spawn, effectiveSpeed, owner);
        }
    }

    private bool TryAdd(WorldNavigationKey key, RouteCell spawn, byte speed, WorldNavigationTarget? target)
    {
        if (_disposed || key.Id <= 0 || _actors.Count >= MaxActors || !_map.CanEnter(spawn.X, spawn.Y)) return false;
        return _actors.TryAdd(key, new WorldNavigationActor
        {
            Key = key, Spawn = spawn, Position = spawn, Speed = speed, Target = target,
            State = WorldNavigationState.Idle
        });
    }

    public bool TrySetMonsterTarget(long monsterId, long targetId) =>
        TrySetMonsterTarget(monsterId, targetId, null, 0);

    internal bool TrySetMonsterTarget(long monsterId, long targetId, Guid? expectedLease, int range)
    {
        lock (_gate)
        {
            if (_disposed || !_actors.TryGetValue(new(WorldNavigationKind.Monster, monsterId), out var actor) ||
                !_presence.TryCaptureNavigationTarget(_world, _map, targetId, out var target) ||
                !WithinLeash(actor.Spawn, target.Position) || (expectedLease.HasValue && target.Lease != expectedLease.Value)) return false;
            actor.Target = target;
            actor.EntityTarget = null;
            actor.AttackRange = range;
            return true;
        }
    }

    public bool ClearMonsterTarget(long monsterId)
    {
        lock (_gate)
        {
            if (_disposed || !_actors.TryGetValue(new(WorldNavigationKind.Monster, monsterId), out var actor)) return false;
            actor.Target = null;
            actor.EntityTarget = null;
            actor.AttackRange = 0;
            return true;
        }
    }

    internal bool TrySetCreatureTarget(WorldNavigationKey source, WorldNavigationKey target, int range)
    {
        lock (_gate)
        {
            if (_disposed || source == target || range < 1 || range > WorldCombatProfile.MaxRange ||
                !_actors.TryGetValue(source, out var actor) || !_actors.TryGetValue(target, out var creature) ||
                (source.Kind == WorldNavigationKind.Monster && !WithinLeash(actor.Spawn, creature.Position))) return false;
            if (source.Kind == WorldNavigationKind.Monster) actor.Target = null;
            actor.EntityTarget = target;
            actor.AttackRange = range;
            return true;
        }
    }

    internal void ClearCombatTarget(WorldNavigationKey key)
    {
        lock (_gate)
            if (_actors.TryGetValue(key, out var actor))
            {
                if (key.Kind == WorldNavigationKind.Monster) actor.Target = null;
                actor.EntityTarget = null;
                actor.AttackRange = 0;
            }
    }

    public bool TrySetSpeed(WorldNavigationKey key, byte effectiveSpeed)
    {
        lock (_gate)
        {
            if (_disposed || !_actors.TryGetValue(key, out var actor)) return false;
            actor.Speed = effectiveSpeed;
            return true;
        }
    }

    public bool Remove(WorldNavigationKey key)
    {
        lock (_gate)
        {
            if (_disposed || !_actors.Remove(key)) return false;
            foreach (var actor in _actors.Values)
                if (actor.EntityTarget == key) { actor.EntityTarget = null; actor.AttackRange = 0; }
            return true;
        }
    }

    internal int CachedFieldCount { get { lock (_gate) return _fields.Count; } }

    public IReadOnlyList<WorldNavigationEntity> Read()
    {
        lock (_gate)
            return Array.AsReadOnly(_actors.Values.OrderBy(a => a.Key.Kind).ThenBy(a => a.Key.Id).Select(a => a.View).ToArray());
    }

    private static bool WithinLeash(RouteCell spawn, RouteCell cell) =>
        Math.Max(Math.Abs(spawn.X - cell.X), Math.Abs(spawn.Y - cell.Y)) <= MonsterLeash;

    private BoundedFlowField GetField(RouteCell goal, ref int builds, ref int hits, CancellationToken token)
    {
        if (_fields.TryGetValue(goal, out var node))
        {
            _recent.Remove(node);
            _recent.AddFirst(node);
            hits++;
            return node.Value.Field;
        }
        if (builds >= MaxFieldBuildsPerTick) return null;
        builds++;
        var field = BoundedFlowField.Build(goal, _map.CanEnter, token: token);
        if (field.Status == FlowFieldStatus.InvalidGoal) return field;
        _fields.Add(goal, _recent.AddFirst((goal, field)));
        if (_fields.Count > FieldCapacity)
        {
            _fields.Remove(_recent.Last.Value.Goal);
            _recent.RemoveLast();
        }
        return field;
    }

    private static double RouteCost(RouteCell start, IReadOnlyList<RouteCell> route)
    {
        double distance = 0;
        foreach (var cell in route)
        {
            distance += start.X != cell.X && start.Y != cell.Y ? Math.Sqrt(2) : 1;
            start = cell;
        }
        return distance;
    }

    public WorldNavigationTick Tick(CancellationToken token = default)
    {
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            long now = _clock.GetTimestamp();
            if (_disposed || _actors.Count == 0 ||
                (_lastTick.HasValue && _clock.GetElapsedTime(_lastTick.Value, now) < TimeSpan.FromMilliseconds(25)))
                return new(Array.Empty<WorldNavigationEntity>(), 0, 0, 0, 0, 0);
            _lastTick = now;
            var actors = _actors.Values.OrderBy(a => a.Key.Kind).ThenBy(a => a.Key.Id).ToArray();
            var changes = new List<WorldNavigationEntity>();
            int decisions = 0, builds = 0, hits = 0, fallbacks = 0, moves = 0;
            var fallbackRoutes = new Dictionary<(RouteCell From, RouteCell Goal), RouteResult>();
            int start = _cursor % actors.Length;
            int visited = 0;
            bool interrupted = false;
            try
            {
            for (; visited < actors.Length && decisions < MaxDecisionsPerTick; visited++)
            {
                token.ThrowIfCancellationRequested();
                var actor = actors[(start + visited) % actors.Length];
                var before = actor.View;
                bool monster = actor.Key.Kind == WorldNavigationKind.Monster;
                WorldNavigationTarget? target = null;
                if (actor.Target is { } old &&
                    _presence.TryCaptureNavigationTarget(_world, _map, old.CharacterId, out var live) &&
                    live.Lease == old.Lease && (!monster || WithinLeash(actor.Spawn, live.Position)))
                {
                    target = live;
                    actor.Target = live;
                }
                else if (!monster)
                {
                    // No owner resurrection or reassociation on reconnect.
                    _actors.Remove(actor.Key);
                    actor.State = WorldNavigationState.Removed;
                    changes.Add(actor.View);
                    decisions++;
                    continue;
                }
                else
                {
                    actor.Target = null;
                    if (!actor.EntityTarget.HasValue) actor.AttackRange = 0;
                }

                WorldNavigationActor creature = null;
                WorldNavigationTarget? creatureOwner = null;
                if (actor.EntityTarget is { } entityKey)
                {
                    if (_actors.TryGetValue(entityKey, out var liveCreature) &&
                        (!monster || WithinLeash(actor.Spawn, liveCreature.Position)))
                    {
                        if (entityKey.Kind == WorldNavigationKind.Monster) creature = liveCreature;
                        else if (liveCreature.Target is { } previousOwner &&
                            _presence.TryCaptureNavigationTarget(_world, _map, previousOwner.CharacterId, out var liveOwner) &&
                            liveOwner.Lease == previousOwner.Lease)
                        { creature = liveCreature; creatureOwner = liveOwner; }
                    }
                    if (creature == null) { actor.EntityTarget = null; actor.AttackRange = 0; }
                }

                int interval = Math.Max(25, 200 - 5 * actor.Speed);
                if (actor.LastDecision.HasValue && _clock.GetElapsedTime(actor.LastDecision.Value, now) <
                    TimeSpan.FromMilliseconds(interval)) continue;

                decisions++;
                actor.LastDecision = now;
                if (actor.Speed == 0)
                {
                    actor.State = WorldNavigationState.Frozen;
                }
                else
                {
                    RouteCell goal = creature?.Position ?? target?.Position ?? actor.Spawn;
                    bool engaging = actor.AttackRange > 0 && (creature != null || monster && target.HasValue);
                    double stop = target.HasValue ? monster ? 1 : 2 : 0;
                    var movingState = creature != null || target.HasValue
                        ? engaging || monster ? WorldNavigationState.Pursuing : WorldNavigationState.Following
                        : WorldNavigationState.Returning;
                    if (engaging && WorldCombatGeometry.CanHit(actor.Position, goal, actor.AttackRange, _map.CanEnter))
                        actor.State = WorldNavigationState.InRange;
                    else if (actor.Position == goal)
                        actor.State = creature != null || target.HasValue ? WorldNavigationState.InRange : WorldNavigationState.Idle;
                    else
                    {
                        var field = GetField(goal, ref builds, ref hits, token);
                        if (field == null)
                        {
                            // Resume at this actor next tick instead of allowing
                            // earlier keys to churn the cache indefinitely.
                            actor.LastDecision = null;
                            break;
                        }
                        RouteCell next = actor.Position;
                        double distance = double.PositiveInfinity;
                        bool found = field != null && field.TryNext(actor.Position, out next, out distance);
                        // If outside the bounded field, use the existing hybrid
                        // planner under a separate per-tick work limit.
                        if (!found && field.Status != FlowFieldStatus.InvalidGoal)
                        {
                            var key = (actor.Position, goal);
                            if (!fallbackRoutes.TryGetValue(key, out var route))
                            {
                                if (fallbacks >= MaxFallbacksPerTick)
                                {
                                    actor.LastDecision = null;
                                    break;
                                }
                                fallbacks++;
                                route = BoundedRouteSearch.FindAdaptive(actor.Position, goal, _map.CanEnter, token);
                                fallbackRoutes.Add(key, route);
                            }
                            if (route.Status == RouteStatus.Found && route.Steps.Count > 0)
                            {
                                next = route.Steps[0];
                                distance = RouteCost(actor.Position, route.Steps);
                                found = true;
                            }
                        }
                        if (!engaging && found && distance <= stop + 1e-9)
                            actor.State = WorldNavigationState.InRange;
                        else if (found && (!monster || WithinLeash(actor.Spawn, next)) &&
                            BoundedFlowField.CanStep(actor.Position, next, _map.CanEnter))
                        {
                            bool committed;
                            if (creature != null)
                                committed = _presence.TryCommitCreatureStep(_world, _map, actor, next,
                                    monster ? null : target, creatureOwner);
                            else if (target.HasValue)
                                committed = _presence.TryCommitNavigationStep(_world, _map, target.Value, actor, next);
                            else
                            {
                                actor.Position = next;
                                committed = true;
                            }
                            actor.State = committed ? movingState : WorldNavigationState.Waiting;
                            if (committed) moves++;
                        }
                        else if (found && monster && (target.HasValue || creature != null) && !WithinLeash(actor.Spawn, next))
                        {
                            actor.Target = null;
                            actor.EntityTarget = null;
                            actor.AttackRange = 0;
                            actor.State = WorldNavigationState.Returning;
                        }
                        else actor.State = WorldNavigationState.Waiting;
                    }
                }
                // Charge the interval from completion, not the tick's start:
                // long field builds must not allow back-to-back movement.
                actor.LastDecision = _clock.GetTimestamp();
                if (actor.View != before) changes.Add(actor.View);
            }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Report every already committed actor change. The host can
                // apply these deltas before disposing or resuming navigation.
                interrupted = true;
            }
            _cursor = (start + visited) % actors.Length;
            return new(changes.AsReadOnly(), decisions, builds, hits, fallbacks, moves, interrupted);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _actors.Clear();
            _fields.Clear();
            _recent.Clear();
        }
    }
}
