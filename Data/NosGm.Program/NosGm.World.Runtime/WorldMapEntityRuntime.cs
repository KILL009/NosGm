using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using NosGm.DAL;
using NosGm.Domain;
using NosGm.PathFinder;

namespace NosGm.World.Runtime;

/// <summary>
/// Explicitly opened by the trusted modern host for one base map and catalog.
/// Owns a single paced scheduler and published entity projection. The host
/// chooses attackable targets and effective speeds. The optional generic
/// combat ledger is transient; no automatic aggression, client command
/// dispatch or SQL mutation is performed.
/// </summary>
public sealed partial class WorldMapEntityRuntime : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly RuntimePersistenceScope _scope;
    private readonly WorldMapPresence _presence;
    private readonly WorldMapNavigation _navigation;
    private readonly Dictionary<long, WorldMonsterSpawn> _spawns;
    private readonly Dictionary<WorldNavigationKey, WorldTrackedEntity> _active = new();
    private readonly Guid _runtimeId = Guid.NewGuid();
    private readonly Guid _world;
    private readonly WorldMapDefinition _map;
    private readonly CancellationTokenSource _stop = new();
    private Task _worker = Task.CompletedTask;
    private Task _dispose;
    private bool _closed;

    private WorldMapEntityRuntime(RuntimePersistenceScope scope, Guid world, WorldEntityMapManifest manifest, TimeProvider clock, bool combatEnabled)
    {
        _scope = scope;
        _presence = WorldMapPresence.For(scope);
        _world = world;
        _map = manifest.Map;
        _spawns = manifest.Spawns.ToDictionary(s => (long)s.Id);
        _navigation = new(_presence, world, _map, clock);
        _combatClock = clock;
        _combatEnabled = combatEnabled;
    }

    public static Task<WorldMapEntityRuntime> OpenAsync(RuntimePersistenceScope scope, Guid world,
        short mapId, CancellationToken token) => OpenCoreAsync(scope, world, mapId, TimeProvider.System, true, token);

    public static Task<WorldMapEntityRuntime> OpenCombatAsync(RuntimePersistenceScope scope, Guid world,
        short mapId, CancellationToken token) => OpenCoreAsync(scope, world, mapId, TimeProvider.System, true, token, true);

    internal static async Task<WorldMapEntityRuntime> OpenCoreAsync(RuntimePersistenceScope scope, Guid world,
        short mapId, TimeProvider clock, bool startWorker, CancellationToken token, bool combatEnabled = false)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (world == Guid.Empty || token.IsCancellationRequested) return null;
        var manifest = await scope.WorldEntities.ReadMapAsync(mapId, token).ConfigureAwait(false);
        if (manifest == null || token.IsCancellationRequested) return null;
        var runtime = new WorldMapEntityRuntime(scope, world, manifest, clock, combatEnabled);
        foreach (var spawn in manifest.Spawns)
            if (!runtime.AddMonster(spawn))
            {
                await runtime.DisposeAsync().ConfigureAwait(false);
                return null;
            }
        if (token.IsCancellationRequested || !runtime._presence.InstallEntities(world, manifest.Map, runtime._runtimeId,
            runtime._active.Values.ToArray(), combatEnabled))
        {
            await runtime.DisposeAsync().ConfigureAwait(false);
            return null;
        }
        if (startWorker) runtime._worker = runtime.RunAsync();
        return runtime;
    }

    public short MapId => _map.MapId;
    public Guid WorldId => _world;

    private bool AddMonster(WorldMonsterSpawn spawn)
    {
        var key = new WorldNavigationKey(WorldNavigationKind.Monster, spawn.Id);
        var cell = new RouteCell(spawn.X, spawn.Y);
        if (!_navigation.TryAddMonster(spawn.Id, cell, spawn.Moving ? spawn.BaseSpeed : (byte)0)) return false;
        _active.Add(key, new(new(new(key, cell, WorldNavigationState.Idle), spawn.DefinitionId, 0, spawn.Moving ? spawn.BaseSpeed : (byte)0), Guid.Empty));
        return true;
    }

    // Trusted combat/lifecycle owner can remove a defeated monster; reappearance
    // is explicitly authorized by that owner and uses the catalog spawn only.
    public bool DespawnMonster(long id)
    {
        lock (_gate)
            return !_closed && Remove(new(WorldNavigationKind.Monster, id));
    }

    public bool RespawnMonster(long id)
    {
        lock (_gate)
        {
            if (_closed || !_spawns.TryGetValue(id, out var spawn) || !AddMonster(spawn)) return false;
            var key = new WorldNavigationKey(WorldNavigationKind.Monster, id);
            if (_presence.PublishEntities(_world, MapId, _runtimeId, new[] { _active[key] })) return true;
            Remove(key);
            return false;
        }
    }

    public bool TrySetMonsterTarget(long id, long characterId)
    {
        lock (_gate)
            return !_closed && !_combatEnabled && _spawns.TryGetValue(id, out var spawn) && spawn.Hostile &&
                _presence.IsEntitySubscriber(_world, MapId, _runtimeId, characterId) &&
                _navigation.TrySetMonsterTarget(id, characterId);
    }

    public bool ClearMonsterTarget(long id)
    {
        lock (_gate)
            return !_closed && !_combatEnabled && _navigation.ClearMonsterTarget(id);
    }

    public bool TrySetSpeed(WorldNavigationKey key, byte effectiveSpeed)
    {
        lock (_gate)
        {
            if (_closed || !_active.TryGetValue(key, out var row) ||
                (key.Kind == WorldNavigationKind.Monster && !_spawns[key.Id].Moving && effectiveSpeed != 0) ||
                !_navigation.TrySetSpeed(key, effectiveSpeed)) return false;
            var update = row with { View = row.View with { EffectiveSpeed = effectiveSpeed } };
            var rejected = _presence.PublishEntityTick(_world, MapId, _runtimeId, new[] { update });
            if (rejected == null || rejected.Length != 0) { Remove(key); return false; }
            _active[key] = update;
            return true;
        }
    }

    private bool Remove(WorldNavigationKey key)
    {
        if (!_active.Remove(key, out var row)) return false;
        RemoveLocalCombatant(WorldCombatGeometry.CombatKey(key));
        _navigation.Remove(key);
        _presence.RemoveEntity(_world, MapId, _runtimeId, key, row.OwnerLease);
        return true;
    }

    private void PruneDeparted()
    {
        foreach (var row in _active.Values.Where(e => e.View.OwnerId != 0).ToArray())
            if (!_presence.TryCaptureNavigationTarget(_world, _map, row.View.OwnerId, out var owner) ||
                owner.Lease != row.OwnerLease) Remove(row.View.Navigation.Key);
    }

    // Called under the exact session gate after authorized character selection.
    // The subscription and initial view are atomic; SQL read precedes activation.
    internal async Task<ChannelReader<WorldMapUpdate>> SubscribeAsync(WorldMapPresence presence,
        Guid world, Guid lease, WorldCharacterBootstrap character, CancellationToken token, bool combat = false)
    {
        if ((combat && !_combatEnabled) || !ReferenceEquals(presence, _presence) || world != _world || character.MapId != MapId ||
            character.Map?.TerrainVersion != _map.TerrainVersion || token.IsCancellationRequested) return null;
        var companions = await _scope.WorldEntities.ReadCompanionsAsync(character.AccountId,
            character.Slot, character.CharacterId, MapId, token).ConfigureAwait(false);
        if (companions == null || token.IsCancellationRequested) return null;
        lock (_gate)
        {
            if (_closed || token.IsCancellationRequested) return null;
            PruneDeparted();
            if (_active.Count + companions.Count > WorldMapNavigation.MaxActors) return null;
            if (combat) _presence.ExpireCombatEffects(_world, MapId, _runtimeId, _combatClock, _combatClock.GetTimestamp());
            var reader = _presence.Subscribe(_world, character.CharacterId, lease, _runtimeId, combat, character.Hp > 0);
            if (reader == null || !_presence.TryCaptureNavigationTarget(_world, _map, character.CharacterId,
                out var owner) || owner.Lease != lease) return null;

            var staged = new List<WorldTrackedEntity>();
            bool success = false;
            try
            {
                foreach (var mate in companions)
                {
                    var kind = mate.Kind == MateType.Pet ? WorldNavigationKind.Pet : WorldNavigationKind.Partner;
                    var key = new WorldNavigationKey(kind, mate.Id);
                    // Spawn beside the live owner, never from old private-area
                    // coordinates. The runtime does not grant a new companion.
                    if (!_navigation.TryAddCompanion(kind, mate.Id, character.CharacterId,
                        owner.Position, mate.BaseSpeed, lease)) return null;
                    var row = new WorldTrackedEntity(new(new(key, owner.Position, WorldNavigationState.Idle),
                        mate.DefinitionId, character.CharacterId, mate.BaseSpeed), lease);
                    _active.Add(key, row);
                    staged.Add(row);
                }
                success = !token.IsCancellationRequested &&
                    _presence.PublishEntities(_world, MapId, _runtimeId, staged.ToArray());
                return success ? reader : null;
            }
            finally
            {
                if (!success)
                    foreach (var row in staged) Remove(row.View.Navigation.Key);
                // Failed enrollment returns null to the session, which closes
                // and removes the exact subscription before releasing authority.
            }
        }
    }

    // The only update source is the bounded navigation tick. No SQL or socket I/O.
    internal WorldNavigationTick Tick(CancellationToken token = default)
    {
        lock (_gate)
        {
            if (_closed) return new(Array.Empty<WorldNavigationEntity>(), 0, 0, 0, 0, 0);
            PruneDeparted();
            if (_combatEnabled) ReconcileCombat();
            var tick = _navigation.Tick(token);
            var updates = new List<WorldTrackedEntity>();
            foreach (var change in tick.Changes)
            {
                if (change.State == WorldNavigationState.Removed) { Remove(change.Key); continue; }
                if (!_active.TryGetValue(change.Key, out var row)) continue;
                var updated = row with { View = row.View with { Navigation = change } };
                _active[change.Key] = updated;
                updates.Add(updated);
            }
            // Aggregate the tick into a single publication. A departed
            // companion is filtered independently without dropping other moves.
            var rejected = _presence.PublishEntityTick(_world, MapId, _runtimeId, updates.ToArray());
            if (rejected == null) throw new InvalidOperationException("Entity projection unavailable");
            foreach (var key in rejected) Remove(key);
            if (_combatEnabled && !token.IsCancellationRequested && !tick.Interrupted) TickCombat();
            return tick;
        }
    }

    private async Task RunAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(25));
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
                Tick(_stop.Token);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception) { lock (_gate) StopLocked(); }
    }

    private void StopLocked()
    {
        if (_closed) return;
        _closed = true;
        _stop.Cancel();
        _presence.UninstallEntities(_world, MapId, _runtimeId);
        _navigation.Dispose();
        _active.Clear();
        _combatants.Clear();
    }

    private async Task DrainAsync()
    {
        await _worker.ConfigureAwait(false);
        _stop.Dispose();
    }

    // Drain the runtime before disposing the fixed SQL scope.
    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            StopLocked();
            return new(_dispose ??= DrainAsync());
        }
    }
}
