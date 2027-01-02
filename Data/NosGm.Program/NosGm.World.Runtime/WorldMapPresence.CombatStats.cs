using System;
using System.Collections.Generic;

namespace NosGm.World.Runtime;

public sealed partial class WorldMapPresence
{
    // Called only while the trusted map runtime holds its serialization gate.
    // The presence gate rechecks exact generation and leases so disconnect,
    // movement, expiry, effect mutation and damage cannot partially interleave.
    private bool TryCombatProjection((Guid World, short Map) key, Guid runtimeId, out EntityProjection projection) =>
        _entities.TryGetValue(key, out projection) && projection.RuntimeId == runtimeId && projection.CombatEnabled;

    internal void ExpireCombatEffects(Guid world, short map, Guid runtimeId, TimeProvider clock, long now)
    {
        lock (_gate)
        {
            var key = (world, map);
            if (!TryCombatProjection(key, runtimeId, out var projection)) return;
            List<WorldCombatView> changed = null;
            foreach (var state in projection.Combatants.Values)
                if (WorldCombatRules.Expire(state, clock, now))
                    (changed ??= new()).Add(state.View);
            if (changed != null)
                NotifyCombat(key, projection, WorldCombatChange.Upsert, changed.ToArray(), Array.Empty<WorldCombatHit>());
        }
    }

    private void PublishStats((Guid World, short Map) key, EntityProjection projection, WorldCombatant state) =>
        NotifyCombat(key, projection, WorldCombatChange.Upsert, new[] { state.View }, Array.Empty<WorldCombatHit>());

    internal WorldCombatView? ReadCombatStats(Guid world, short map, Guid runtimeId, WorldCombatant state,
        TimeProvider clock, long now)
    {
        lock (_gate)
        {
            var key = (world, map);
            // A defeated player may still be read, but a removed or replaced
            // generation may not manufacture a stale snapshot.
            if (!TryCombatProjection(key, runtimeId, out var projection) ||
                !projection.Combatants.TryGetValue(state.Handle.Key, out var current) ||
                !ReferenceEquals(state, current)) return null;
            if (WorldCombatRules.Expire(state, clock, now)) PublishStats(key, projection, state);
            return state.View;
        }
    }

    internal bool UpdateCombatStats(Guid world, short map, Guid runtimeId, WorldCombatant state,
        WorldCombatStats stats, TimeProvider clock, long now)
    {
        lock (_gate)
        {
            var key = (world, map);
            if (!stats.IsValidBase || !TryCombatProjection(key, runtimeId, out var projection) ||
                !IsCurrentCombatant(key, projection, state, out _)) return false;
            bool changed = WorldCombatRules.Expire(state, clock, now);
            if (state.BaseStats != stats)
            {
                state.BaseStats = stats;
                WorldCombatRules.Recompute(state);
                changed = true;
            }
            if (changed) PublishStats(key, projection, state);
            return true;
        }
    }

    internal bool ApplyCombatEffect(Guid world, short map, Guid runtimeId, WorldCombatant state,
        WorldCombatEffect effect, TimeProvider clock, long now)
    {
        lock (_gate)
        {
            var key = (world, map);
            if (!effect.IsValid || !TryCombatProjection(key, runtimeId, out var projection) ||
                !IsCurrentCombatant(key, projection, state, out _)) return false;
            bool changed = WorldCombatRules.Expire(state, clock, now);
            bool added = state.ActiveEffects.Count < WorldCombatRules.MaxActiveEffects &&
                WorldCombatRules.CanApply(state.EffectiveStats, effect) &&
                state.ActiveEffects.TryAdd(effect.Id, new(effect, now));
            if (added) WorldCombatRules.Recompute(state);
            if (changed || added) PublishStats(key, projection, state);
            return added;
        }
    }

    internal bool RemoveCombatEffect(Guid world, short map, Guid runtimeId, WorldCombatant state, int effectId,
        TimeProvider clock, long now)
    {
        lock (_gate)
        {
            var key = (world, map);
            if (effectId <= 0 || !TryCombatProjection(key, runtimeId, out var projection) ||
                !IsCurrentCombatant(key, projection, state, out _)) return false;
            bool changed = WorldCombatRules.Expire(state, clock, now);
            bool removed = state.ActiveEffects.Remove(effectId);
            if (removed) WorldCombatRules.Recompute(state);
            if (changed || removed) PublishStats(key, projection, state);
            return removed;
        }
    }
}
