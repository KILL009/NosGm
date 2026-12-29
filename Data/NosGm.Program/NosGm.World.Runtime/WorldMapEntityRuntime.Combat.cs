using System;
using System.Collections.Generic;
using System.Linq;
using NosGm.PathFinder;

namespace NosGm.World.Runtime;

public sealed partial class WorldMapEntityRuntime
{
    public const int MaxCombatants = 1280;
    public const int MaxAttackAttemptsPerTick = 128;
    public const int MaxEffectsPerCombatant = WorldCombatRules.MaxActiveEffects;
    private readonly bool _combatEnabled;
    private readonly TimeProvider _combatClock;
    private readonly Dictionary<WorldCombatKey, WorldCombatant> _combatants = new();
    private int _combatCursor;
    private long? _lastCombatTick;

    public WorldDefeat? LastDefeat(WorldCombatHandle monster) =>
        _presence.LastDefeat(_world, MapId, _runtimeId, monster);

    public bool InPickupRange(WorldCombatHandle player, int x, int y)
    {
        lock (_gate)
        {
            if (_closed || player.Key.Kind != WorldCombatKind.Player ||
                !FindCombatant(player, out var state) || state.Health <= 0 ||
                !_presence.TryCaptureNavigationTarget(_world, _map, player.Key.Id, out var live) ||
                live.Lease != state.OwnerLease) return false;
            return System.Math.Abs((long)live.Position.X - x) <= 2 &&
                System.Math.Abs((long)live.Position.Y - y) <= 2;
        }
    }

    public bool TryRestorePlayerMana(WorldCombatHandle player, int amount)
    {
        lock (_gate)
            return !_closed && _combatEnabled && player.Key.Kind == WorldCombatKind.Player &&
                amount > 0 && FindCombatant(player, out var state) &&
                _presence.RestorePlayerMana(_world, MapId, _runtimeId, state, amount);
    }

    public bool CombatEnabled => _combatEnabled;

    // Deliberately no client handler or stat source here. The trusted host
    // supplies one immutable, effective profile for each current lifetime.
    // The map registry, not the numeric ID alone, authorizes membership.
    public bool TryRegisterCombatant(WorldCombatKey key, WorldCombatProfile profile, out WorldCombatHandle handle)
    {
        lock (_gate)
        {
            handle = default;
            if (_closed || !_combatEnabled || key.Id <= 0 || !profile.IsValid) return false;
            ReconcileCombat();
            if (_combatants.Count >= MaxCombatants || _combatants.ContainsKey(key)) return false;
            var state = new WorldCombatant { Handle = new(key, Guid.NewGuid()), Profile = profile, Health = profile.Health, Mana = profile.Mana };
            state.BaseStats = profile.Stats ?? new WorldCombatStats(profile.Damage, 0, 0, 0,
                WorldDamageKind.Physical, WorldCombatImmunity.None);
            WorldCombatRules.Recompute(state);
            if (key.Kind == WorldCombatKind.Player)
            {
                if (!_presence.TryCaptureNavigationTarget(_world, _map, key.Id, out var owner)) return false;
                state.OwnerId = key.Id;
                state.OwnerLease = owner.Lease;
            }
            else
            {
                var nav = WorldCombatGeometry.NavigationKey(key);
                if (!nav.HasValue || !_active.TryGetValue(nav.Value, out var row)) return false;
                state.OwnerId = row.View.OwnerId;
                state.OwnerLease = row.OwnerLease;
                if (key.Kind == WorldCombatKind.Monster)
                {
                    var spawn = _spawns[key.Id];
                    state.MonsterSpawn = new(spawn.X, spawn.Y);
                }
            }
            if (!_presence.RegisterCombatant(_world, MapId, _runtimeId, state)) return false;
            _combatants.Add(key, state);
            handle = state.Handle;
            return true;
        }
    }

    private bool FindCombatant(WorldCombatHandle handle, out WorldCombatant state) =>
        _combatants.TryGetValue(handle.Key, out state) && state.Handle == handle;

    public WorldCombatView? ReadCombatant(WorldCombatHandle handle)
    {
        lock (_gate)
        {
            if (_closed || !_combatEnabled) return null;
            ReconcileCombat();
            return FindCombatant(handle, out var state)
                ? _presence.ReadCombatStats(_world, MapId, _runtimeId, state, _combatClock, _combatClock.GetTimestamp())
                : null;
        }
    }

    // Trusted in-process host only. Base-stat refreshes do not reenroll,
    // heal, reset cooldowns or remove already authorized effects.
    public bool TryUpdateCombatStats(WorldCombatHandle handle, WorldCombatStats stats)
    {
        lock (_gate)
            return !_closed && _combatEnabled && FindCombatant(handle, out var state) &&
                _presence.UpdateCombatStats(_world, MapId, _runtimeId, state, stats, _combatClock, _combatClock.GetTimestamp());
    }

    public bool TryApplyCombatEffect(WorldCombatHandle handle, WorldCombatEffect effect)
    {
        lock (_gate)
            return !_closed && _combatEnabled && FindCombatant(handle, out var state) &&
                _presence.ApplyCombatEffect(_world, MapId, _runtimeId, state, effect, _combatClock, _combatClock.GetTimestamp());
    }

    public bool TryRemoveCombatEffect(WorldCombatHandle handle, int effectId)
    {
        lock (_gate)
            return !_closed && _combatEnabled && FindCombatant(handle, out var state) &&
                _presence.RemoveCombatEffect(_world, MapId, _runtimeId, state, effectId, _combatClock, _combatClock.GetTimestamp());
    }

    // Explicit host selection. No automatic aggro, player-v-player attack,
    // target IDs from the socket, or implicit retarget to a new generation.
    public bool TrySelectCombatTarget(WorldCombatHandle attacker, WorldCombatHandle target)
    {
        lock (_gate)
        {
            if (_closed || !_combatEnabled || !FindCombatant(attacker, out var source) ||
                !FindCombatant(target, out var victim) || source.MonsterAi != null || !WorldCombatGeometry.Opposed(attacker.Key, target.Key) ||
                (attacker.Key.Kind == WorldCombatKind.Monster && !_spawns[attacker.Key.Id].Hostile) ||
                !_presence.CombatPairCurrent(_world, MapId, _runtimeId, source, victim)) return false;
            if (!AssignCombatNavigation(source, victim, source.Profile.Range)) return false;
            source.Target = target;
            // Changing targets does not reset attack cooldown.
            return true;
        }
    }

    private bool AssignCombatNavigation(WorldCombatant source, WorldCombatant victim, int range)
    {
        var sourceNav = WorldCombatGeometry.NavigationKey(source.Handle.Key);
        if (!sourceNav.HasValue) return true;
        return victim.Handle.Key.Kind == WorldCombatKind.Player
            ? _navigation.TrySetMonsterTarget(source.Handle.Key.Id, victim.Handle.Key.Id, victim.OwnerLease, range)
            : WorldCombatGeometry.NavigationKey(victim.Handle.Key) is { } targetNav &&
                _navigation.TrySetCreatureTarget(sourceNav.Value, targetNav, range);
    }

    public bool ClearCombatTarget(WorldCombatHandle attacker)
    {
        lock (_gate)
        {
            if (_closed || !_combatEnabled || !FindCombatant(attacker, out var state) || state.MonsterAi != null) return false;
            ClearCombatNavigation(state);
            return true;
        }
    }

    private void ClearCombatNavigation(WorldCombatant state)
    {
        state.Target = null;
        if (state.MonsterAi is { } ai)
        {
            ai.BasicAllowed = false;
            ai.Mode = WorldMonsterAiMode.Idle;
        }
        if (WorldCombatGeometry.NavigationKey(state.Handle.Key) is { } nav)
            _navigation.ClearCombatTarget(nav);
    }

    private void RemoveLocalCombatant(WorldCombatKey key)
    {
        if (!_combatants.Remove(key, out var previous)) return;
        ClearCombatNavigation(previous);
        foreach (var state in _combatants.Values)
        {
            state.MonsterAi?.Targets.Remove(previous.Handle);
            if (state.Target == previous.Handle) ClearCombatNavigation(state);
        }
    }

    private void ReconcileCombat()
    {
        var current = _presence.CurrentCombatants(_world, MapId, _runtimeId);
        foreach (var state in _combatants.Values.ToArray())
            if (!current.Contains(state.Handle)) RemoveLocalCombatant(state.Handle.Key);
        foreach (var source in _combatants.Values)
            if (source.Target is { } handle &&
                (!FindCombatant(handle, out var victim) ||
                 !_presence.CombatPairCurrent(_world, MapId, _runtimeId, source, victim)))
                ClearCombatNavigation(source);
    }

    private void TickCombat()
    {
        long now = _combatClock.GetTimestamp();
        if (_lastCombatTick.HasValue && _combatClock.GetElapsedTime(_lastCombatTick.Value, now) < TimeSpan.FromMilliseconds(25))
            return;
        _lastCombatTick = now;
        _presence.ExpireCombatEffects(_world, MapId, _runtimeId, _combatClock, now);
        var skillTick = _presence.CommitSkillTick(_world, _map, _runtimeId, _combatClock, now, ref _skillCursor);
        foreach (var defeated in skillTick.Defeated) RemoveDefeated(defeated);
        if (skillTick.Defeated.Count != 0) ReconcileCombat();
        TickMonsterAi(now, skillTick.Completed);
        var actors = _combatants.Values.Where(c => c.Target.HasValue && c.Health > 0 && !c.AttackBlocked &&
            !c.Skills.Pending.HasValue && !skillTick.Completed.Contains(c.Handle) &&
            (c.MonsterAi == null || c.MonsterAi.BasicAllowed))
            .OrderBy(c => c.Handle.Key.Kind).ThenBy(c => c.Handle.Key.Id).ToArray();
        if (actors.Length == 0) return;
        int start = _combatCursor % actors.Length;
        int visited = 0;
        var attempts = new List<(WorldCombatant Attacker, WorldCombatant Target)>();
        for (; visited < actors.Length && attempts.Count < MaxAttackAttemptsPerTick; visited++)
        {
            var source = actors[(start + visited) % actors.Length];
            if (source.LastAttack.HasValue && _combatClock.GetElapsedTime(source.LastAttack.Value, now) <
                TimeSpan.FromMilliseconds(source.Profile.CooldownMs)) continue;
            if (source.Target is { } selected && FindCombatant(selected, out var victim))
                attempts.Add((source, victim));
        }
        _combatCursor = (start + visited) % actors.Length;
        if (attempts.Count == 0) return;
        var hits = _presence.CommitCombatTick(_world, _map, _runtimeId, attempts.ToArray());
        long completed = _combatClock.GetTimestamp();
        foreach (var hit in hits)
            if (FindCombatant(hit.Attacker, out var source)) source.LastAttack = completed;
        // Hit publication precedes removal. A dead target could not receive
        // later hits in this batch. Respawn must explicitly create and enroll
        // a new generation; no cooldown or selected target is inherited.
        foreach (var hit in hits)
            if (hit.RemainingHealth == 0) RemoveDefeated(hit.Target);
        ReconcileCombat();
    }
}
