using System;
using System.Collections.Generic;
using System.Linq;
using NosGm.DAL;

namespace NosGm.World.Runtime;

public sealed partial class WorldMapPresence
{
    internal bool AuthorizeSkill(Guid world, short map, Guid runtimeId, WorldCombatant source, WorldCombatSkillDefinition skill)
    {
        lock (_gate)
            return skill.IsValid && TryCombatProjection((world, map), runtimeId, out var projection) &&
                IsCurrentCombatant((world, map), projection, source, out _) &&
                source.Skills.Definitions.Count < WorldSkillLedger.MaximumDefinitions &&
                source.Skills.Definitions.TryAdd(skill.Id, skill);
    }

    private bool TrySkillTarget((Guid World, short Map) key, EntityProjection projection, WorldMapDefinition map,
        WorldCombatant source, WorldCombatHandle target, WorldCombatSkillDefinition skill, out WorldCombatant victim)
    {
        victim = null;
        if (!IsCurrentCombatant(key, projection, source, out var from) ||
            !projection.Combatants.TryGetValue(target.Key, out var current) || current.Handle != target ||
            !IsCurrentCombatant(key, projection, current, out var to) ||
            !WorldCombatGeometry.WithinLeash(source, to) ||
            !WorldCombatGeometry.CanHit(from, to, skill.Range, map.CanEnter)) return false;
        bool opposed = WorldCombatGeometry.Opposed(source.Handle.Key, target.Key);
        if (skill.Kind == WorldSkillKind.Damage ? !opposed : opposed) return false;
        victim = current;
        return true;
    }

    private static WorldSkillEvent SkillEvent(WorldCombatant source, WorldSkillCast cast, WorldSkillStage stage,
        int health = 0, int mana = 0) =>
        new(source.Handle, cast.Target, cast.Definition.Id, cast.Sequence, stage, health, mana);

    internal bool StartSkill(Guid world, WorldMapDefinition map, Guid runtimeId,
        WorldCombatant source, WorldCombatant target, int skillId, long sequence, TimeProvider clock, long now)
    {
        lock (_gate)
        {
            var key = (world, map.MapId);
            if (!TryCombatProjection(key, runtimeId, out var projection) || projection.Terrain != map.TerrainVersion ||
                sequence <= 0 || sequence <= source.Skills.LastSequence || source.Skills.Pending.HasValue ||
                !source.Skills.Definitions.TryGetValue(skillId, out var skill) ||
                source.Skills.Pulses.ContainsKey(skillId) || !source.Skills.Ready(skill, clock, now) ||
                !WorldSkillLedger.CanPay(source, skill) || !TrySkillTarget(key, projection, map, source, target.Handle, skill, out _))
                return false;
            if (WorldCombatRules.Expire(source, clock, now)) PublishStats(key, projection, source);
            if (source.AttackBlocked) return false;
            var cast = new WorldSkillCast(skill, sequence, target.Handle, now);
            source.Skills.Pending = cast;
            source.Skills.LastSequence = sequence;
            NotifyCombat(key, projection, WorldCombatChange.Upsert, new[] { source.View }, Array.Empty<WorldCombatHit>(),
                new[] { SkillEvent(source, cast, WorldSkillStage.Started) });
            return true;
        }
    }

    internal bool CancelSkill(Guid world, short map, Guid runtimeId, WorldCombatant source, long sequence)
    {
        lock (_gate)
        {
            var key = (world, map);
            if (!TryCombatProjection(key, runtimeId, out var projection) ||
                !IsCurrentCombatant(key, projection, source, out _) || sequence <= 0) return false;
            WorldSkillCast cast;
            if (source.Skills.Pending is { } pending && pending.Sequence == sequence)
            {
                cast = pending;
                source.Skills.Pending = null;
            }
            else
            {
                var pulse = source.Skills.Pulses.Values.FirstOrDefault(p => p.Cast.Sequence == sequence);
                if (pulse.Cast.Sequence != sequence) return false;
                cast = pulse.Cast;
                source.Skills.Pulses.Remove(cast.Definition.Id);
            }
            // An already committed periodic skill is not refunded.
            NotifyCombat(key, projection, WorldCombatChange.Upsert, new[] { source.View }, Array.Empty<WorldCombatHit>(),
                new[] { SkillEvent(source, cast, WorldSkillStage.Canceled) });
            return true;
        }
    }

    // Called on death and removal while holding the same membership gate.
    // A reference to a retired generation cannot affect its replacement.
    private static void InvalidateSkillReferences(EntityProjection projection, WorldCombatHandle invalid,
        Dictionary<WorldCombatKey, WorldCombatView> changed)
    {
        foreach (var state in projection.Combatants.Values)
        {
            bool dirty = false;
            if (state.Handle == invalid)
            {
                dirty = state.Skills.Pending.HasValue || state.Skills.Pulses.Count != 0;
                state.Skills.ClearActions();
            }
            else
            {
                if (state.Skills.Pending is { } pending && pending.Target == invalid)
                {
                    state.Skills.Pending = null;
                    dirty = true;
                }
                foreach (int id in state.Skills.Pulses.Where(p => p.Value.Cast.Target == invalid).Select(p => p.Key).ToArray())
                    dirty |= state.Skills.Pulses.Remove(id);
            }
            if (dirty) changed[state.Handle.Key] = state.View;
        }
    }

    private static void DefeatSkillTarget(EntityProjection projection, WorldCombatant victim,
        Dictionary<WorldCombatKey, WorldCombatView> changed)
    {
        victim.ActiveEffects.Clear();
        WorldCombatRules.Recompute(victim);
        InvalidateSkillReferences(projection, victim.Handle, changed);
        changed[victim.Handle.Key] = victim.View;
    }

    internal sealed record SkillTickResult(HashSet<WorldCombatHandle> Completed, HashSet<WorldCombatHandle> Defeated);

    internal SkillTickResult CommitSkillTick(Guid world, WorldMapDefinition map, Guid runtimeId,
        TimeProvider clock, long now, ref int cursor)
    {
        var completed = new HashSet<WorldCombatHandle>();
        var defeated = new HashSet<WorldCombatHandle>();
        lock (_gate)
        {
            var key = (world, map.MapId);
            if (!TryCombatProjection(key, runtimeId, out var projection) || projection.Terrain != map.TerrainVersion)
                return new(completed, defeated);
            if (!projection.Combatants.Values.Any(c => c.Skills.Pending.HasValue || c.Skills.Pulses.Count != 0))
                return new(completed, defeated);
            // Stable ordering and rotating bounded work budget. Each catalog
            // has at most 16 pulse sequences and one pending cast.
            var due = new List<(WorldCombatant Source, WorldSkillCast Cast, bool Periodic)>();
            foreach (var source in projection.Combatants.Values.OrderBy(c => c.Handle.Key.Kind).ThenBy(c => c.Handle.Key.Id))
            {
                if (source.Skills.Pending is { } cast &&
                    clock.GetElapsedTime(cast.StartedAt, now) >= TimeSpan.FromMilliseconds(cast.Definition.CastMs))
                    due.Add((source, cast, false));
                foreach (var pulse in source.Skills.Pulses.Values.OrderBy(p => p.Cast.Definition.Id))
                    if (clock.GetElapsedTime(pulse.LastPulse, now) >= TimeSpan.FromMilliseconds(pulse.Cast.Definition.PulseIntervalMs))
                        due.Add((source, pulse.Cast, true));
            }
            if (due.Count == 0) return new(completed, defeated);
            int start = cursor % due.Count;
            int count = Math.Min(due.Count, WorldMapEntityRuntime.MaxSkillActionsPerTick);
            var changed = new Dictionary<WorldCombatKey, WorldCombatView>();
            var hits = new List<WorldCombatHit>();
            var events = new List<WorldSkillEvent>();
            for (int i = 0; i < count; i++)
            {
                var (source, cast, periodic) = due[(start + i) % due.Count];
                var skill = cast.Definition;
                // An earlier action may have killed or invalidated either
                // generation; re-read the ledger, never trust the due snapshot.
                WorldSkillPulse pulse = default;
                if (periodic)
                {
                    if (!source.Skills.Pulses.TryGetValue(skill.Id, out pulse) || pulse.Cast != cast) continue;
                }
                else
                {
                    if (source.Skills.Pending != cast) continue;
                    source.Skills.Pending = null;
                }
                if (!TrySkillTarget(key, projection, map, source, cast.Target, skill, out var victim) ||
                    (!periodic && (source.AttackBlocked || !WorldSkillLedger.CanPay(source, skill) ||
                        !source.Skills.Ready(skill, clock, now) || source.Skills.Pulses.ContainsKey(skill.Id))))
                {
                    if (periodic) source.Skills.Pulses.Remove(skill.Id);
                    changed[source.Handle.Key] = source.View;
                    events.Add(SkillEvent(source, cast, WorldSkillStage.Canceled));
                    continue;
                }

                if (!periodic)
                {
                    source.Health -= skill.HpCost; // Nonlethal by construction.
                    source.Mana -= skill.MpCost;
                    source.Skills.Cooldowns[skill.Id] = now;
                    completed.Add(source.Handle);
                    if (skill.PulseCount > 0)
                    {
                        source.Skills.Pulses.Add(skill.Id, new(cast, skill.PulseCount, now));
                        changed[source.Handle.Key] = source.View;
                        events.Add(SkillEvent(source, cast, WorldSkillStage.Completed));
                        continue;
                    }
                }
                else
                {
                    // No burst catch-up: at most one pulse per sequence per
                    // tick, and schedule the next relative to actual execution.
                    if (pulse.Remaining == 1) source.Skills.Pulses.Remove(skill.Id);
                    else source.Skills.Pulses[skill.Id] = pulse with { Remaining = pulse.Remaining - 1, LastPulse = now };
                }

                int health = 0, mana = 0;
                switch (skill.Kind)
                {
                    case WorldSkillKind.Damage:
                        // Host-defined power, target's current mitigation and
                        // typed immunity, same overflow-safe rules as basic hits.
                        var (damage, outcome) = WorldCombatRules.ResolveDamage(
                            source.EffectiveStats with { AttackPower = skill.Power, DamageKind = skill.DamageKind },
                            victim.EffectiveStats, victim.Health);
                        victim.Health -= damage;
                        health = -damage;
                        hits.Add(new(source.Handle, victim.Handle, damage, victim.Health)
                        {
                            Outcome = outcome, DamageKind = skill.DamageKind, SkillId = skill.Id,
                            SkillSequence = cast.Sequence, IsPeriodic = periodic
                        });
                        if (victim.Health == 0)
                        {
                            defeated.Add(victim.Handle);
                            DefeatSkillTarget(projection, victim, changed);
                        }
                        break;
                    case WorldSkillKind.Heal:
                        health = Math.Min(skill.Power, victim.Profile.MaxHealth - victim.Health);
                        victim.Health += health;
                        break;
                    case WorldSkillKind.RestoreMana:
                        mana = Math.Min(skill.Power, victim.Profile.MaxMana - victim.Mana);
                        victim.Mana += mana;
                        break;
                }
                changed[source.Handle.Key] = source.View;
                changed[victim.Handle.Key] = victim.View;
                events.Add(SkillEvent(source, cast, periodic ? WorldSkillStage.Pulse : WorldSkillStage.Completed, health, mana));
            }
            cursor = (start + count) % due.Count;
            if (events.Count != 0)
                NotifyCombat(key, projection, hits.Count == 0 ? WorldCombatChange.Upsert : WorldCombatChange.Hits,
                    changed.Values.ToArray(), hits.ToArray(), events.ToArray());
            return new(completed, defeated);
        }
    }
}
