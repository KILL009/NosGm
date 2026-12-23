using System;
using System.Linq;
using NosGm.DAL;
using NosGm.PathFinder;

namespace NosGm.World.Runtime;

public sealed partial class WorldMapPresence
{
    internal bool EnableMonsterAi(Guid world, short map, Guid runtimeId, WorldCombatant source, WorldMonsterAiPolicy policy)
    {
        lock (_gate)
        {
            if (!policy.IsValid || source.Handle.Key.Kind != WorldCombatKind.Monster || source.MonsterAi != null ||
                source.Skills.Pending.HasValue || source.Skills.Pulses.Count != 0 ||
                !TryCombatProjection((world, map), runtimeId, out var projection) ||
                !IsCurrentCombatant((world, map), projection, source, out _)) return false;
            source.MonsterAi = new(policy);
            return true;
        }
    }

    internal bool AuthorizeMonsterAiTarget(Guid world, short map, Guid runtimeId, WorldCombatant source, WorldCombatant target)
    {
        lock (_gate)
        {
            var key = (world, map);
            return source.MonsterAi is { } ai && ai.Targets.Count < WorldMonsterAiState.MaximumTargets &&
                TryCombatProjection(key, runtimeId, out var projection) &&
                IsCurrentCombatant(key, projection, source, out _) &&
                WorldCombatGeometry.Opposed(source.Handle.Key, target.Handle.Key) &&
                IsCurrentCombatant(key, projection, target, out var to) && WorldCombatGeometry.WithinLeash(source, to) &&
                ai.Targets.Add(target.Handle);
        }
    }

    // Explicit revoke/disable retires pending and committed periodic actions.
    // The existing skill ledger retains sequence and cooldown; no refund.
    private void CancelMonsterAiActions(Guid world, short map, Guid runtimeId, WorldCombatant source,
        WorldCombatHandle? target = null)
    {
        if (source.Skills.Pending is { } pending && (!target.HasValue || pending.Target == target.Value))
            CancelSkill(world, map, runtimeId, source, pending.Sequence);
        foreach (long sequence in source.Skills.Pulses.Values
            .Where(p => !target.HasValue || p.Cast.Target == target.Value).Select(p => p.Cast.Sequence).ToArray())
            CancelSkill(world, map, runtimeId, source, sequence);
    }

    internal bool RevokeMonsterAiTarget(Guid world, short map, Guid runtimeId, WorldCombatant source, WorldCombatHandle target)
    {
        lock (_gate)
        {
            var key = (world, map);
            if (source.MonsterAi is not { } ai || !TryCombatProjection(key, runtimeId, out var projection) ||
                !IsCurrentCombatant(key, projection, source, out _) || !ai.Targets.Remove(target)) return false;
            CancelMonsterAiActions(world, map, runtimeId, source, ai.Targets.Count == 0 ? null : target);
            return true;
        }
    }

    internal bool DisableMonsterAi(Guid world, short map, Guid runtimeId, WorldCombatant source)
    {
        lock (_gate)
        {
            var key = (world, map);
            if (source.MonsterAi == null || !TryCombatProjection(key, runtimeId, out var projection) ||
                !IsCurrentCombatant(key, projection, source, out _)) return false;
            CancelMonsterAiActions(world, map, runtimeId, source);
            source.MonsterAi = null;
            return true;
        }
    }

    private static long AiDistanceSquared(RouteCell from, RouteCell to)
    {
        long dx = (long)from.X - to.X, dy = (long)from.Y - to.Y;
        return dx * dx + dy * dy;
    }

    private static bool BetterAiSkill(WorldCombatSkillDefinition candidate, int score,
        WorldCombatSkillDefinition? best, int bestScore) =>
        !best.HasValue || score > bestScore || score == bestScore &&
        (candidate.CastMs < best.Value.CastMs ||
         candidate.CastMs == best.Value.CastMs && candidate.Id < best.Value.Id);

    private static bool BelowAiThreshold(int current, int maximum, int bps) =>
        maximum > 0 && bps > 0 && (long)current * 10000 < (long)maximum * bps;

    // The runtime already holds the map scheduler gate. The presence gate
    // provides one authoritative snapshot of membership/positions/resources.
    // Only authorized exact handles and existing skill definitions are read.
    internal WorldMonsterAiDecision DecideMonsterAi(Guid world, WorldMapDefinition map, Guid runtimeId,
        WorldCombatant source, TimeProvider clock, long now)
    {
        lock (_gate)
        {
            var key = (world, map.MapId);
            if (source.MonsterAi is not { } ai || !TryCombatProjection(key, runtimeId, out var projection) ||
                projection.Terrain != map.TerrainVersion || !IsCurrentCombatant(key, projection, source, out var from))
                return default;

            WorldCombatant target = null;
            RouteCell targetPosition = default;
            long bestDistance = long.MaxValue;
            int targetChecks = 0, skillChecks = 0;
            // The selected target stays sticky while valid; otherwise choose
            // nearest authorized generation, tie by kind and numeric ID.
            bool sticky = false;
            foreach (var handle in ai.Targets.OrderBy(h => h.Key.Kind).ThenBy(h => h.Key.Id).ToArray())
            {
                targetChecks++;
                if (!projection.Combatants.TryGetValue(handle.Key, out var candidate) || candidate.Handle != handle ||
                    !WorldCombatGeometry.Opposed(source.Handle.Key, handle.Key) ||
                    !IsCurrentCombatant(key, projection, candidate, out var to))
                {
                    ai.Targets.Remove(handle);
                    continue;
                }
                long distance = AiDistanceSquared(from, to);
                if (!WorldCombatGeometry.WithinLeash(source, to) ||
                    distance > (long)ai.Policy.DetectionRange * ai.Policy.DetectionRange) continue;
                bool selected = source.Target == handle;
                if (selected || !sticky && distance < bestDistance)
                {
                    target = candidate;
                    targetPosition = to;
                    bestDistance = distance;
                    sticky = selected;
                }
            }
            if (target == null)
            {
                // Recovery continues. Committed pulses validate their own targets.
                if (source.Skills.Pending is { Definition.Kind: WorldSkillKind.Damage } offense)
                    CancelSkill(world, map.MapId, runtimeId, source, offense.Sequence);
                return new(null, 0, WorldMonsterAiMode.Idle, false, targetChecks, 0, false);
            }

            WorldMonsterAiDecision Result(int range, WorldMonsterAiMode mode, bool basic = false, bool cast = false) =>
                new(target.Handle, range, mode, basic, targetChecks, skillChecks, cast);

            if (source.Skills.Pending is { } pending)
            {
                // The same launch continues; the skill commit independently
                // validates its exact target, costs and line of sight.
                if (pending.Definition.Kind != WorldSkillKind.Damage || pending.Target == target.Handle)
                    return Result(pending.Definition.Kind == WorldSkillKind.Damage ? pending.Definition.Range : source.Profile.Range,
                        WorldMonsterAiMode.Casting);
                CancelSkill(world, map.MapId, runtimeId, source, pending.Sequence);
            }
            if (source.AttackBlocked) return Result(source.Profile.Range, WorldMonsterAiMode.Waiting);

            WorldCombatSkillDefinition? heal = null, restore = null, damage = null;
            int healScore = 0, restoreScore = 0, damageScore = 0, readyReach = 0, viableReach = 0;
            bool needsHeal = BelowAiThreshold(source.Health, source.Profile.MaxHealth, ai.Policy.HealBelowBps) &&
                !source.Skills.Pulses.Values.Any(p => p.Cast.Definition.Kind == WorldSkillKind.Heal);
            bool needsMana = BelowAiThreshold(source.Mana, source.Profile.MaxMana, ai.Policy.RestoreManaBelowBps) &&
                !source.Skills.Pulses.Values.Any(p => p.Cast.Definition.Kind == WorldSkillKind.RestoreMana);

            if (source.Skills.LastSequence < long.MaxValue)
            {
                foreach (var skill in source.Skills.Definitions.Values)
                {
                    skillChecks++;
                    if (!WorldSkillLedger.CanPay(source, skill) || source.Skills.Pulses.ContainsKey(skill.Id)) continue;
                    bool ready = source.Skills.Ready(skill, clock, now);
                    switch (skill.Kind)
                    {
                        case WorldSkillKind.Heal when needsHeal && ready:
                            int health = (int)(Math.Min((long)skill.Power, (long)source.Profile.MaxHealth - source.Health + skill.HpCost) - skill.HpCost);
                            if (health > 0 && BetterAiSkill(skill, health, heal, healScore))
                            { heal = skill; healScore = health; }
                            break;
                        case WorldSkillKind.RestoreMana when needsMana && ready:
                            int mana = (int)(Math.Min((long)skill.Power, (long)source.Profile.MaxMana - source.Mana + skill.MpCost) - skill.MpCost);
                            if (mana > 0 && BetterAiSkill(skill, mana, restore, restoreScore))
                            { restore = skill; restoreScore = mana; }
                            break;
                        case WorldSkillKind.Damage:
                            // Rank useful damage by the same live mitigation
                            // rules. A periodic skill's score is one pulse,
                            // not speculative cumulative future damage.
                            var (power, _) = WorldCombatRules.ResolveDamage(
                                source.EffectiveStats with { AttackPower = skill.Power, DamageKind = skill.DamageKind },
                                target.EffectiveStats, target.Health);
                            if (power <= 0) break;
                            viableReach = Math.Max(viableReach, skill.Range);
                            if (!ready) break;
                            readyReach = Math.Max(readyReach, skill.Range);
                            if (WorldCombatGeometry.CanHit(from, targetPosition, skill.Range, map.CanEnter) &&
                                BetterAiSkill(skill, power, damage, damageScore))
                            { damage = skill; damageScore = power; }
                            break;
                    }
                }
            }

            // Defensive actions take priority. Actual start and execution
            // still use Foundation 38's authorization, sequence and costs.
            var selectedSkill = heal ?? restore ?? damage;
            if (selectedSkill is { } chosen)
            {
                var victim = chosen.Kind == WorldSkillKind.Damage ? target : source;
                if (StartSkill(world, map, runtimeId, source, victim, chosen.Id, source.Skills.LastSequence + 1, clock, now))
                {
                    var mode = chosen.Kind switch
                    {
                        WorldSkillKind.Heal => WorldMonsterAiMode.Healing,
                        WorldSkillKind.RestoreMana => WorldMonsterAiMode.RestoringMana,
                        _ => WorldMonsterAiMode.Casting
                    };
                    return Result(chosen.Kind == WorldSkillKind.Damage ? chosen.Range : source.Profile.Range, mode, cast: true);
                }
            }

            if (readyReach > 0) return Result(readyReach, WorldMonsterAiMode.Pursuing);
            var (basicDamage, _) = WorldCombatRules.ResolveDamage(source.EffectiveStats, target.EffectiveStats, target.Health);
            if (ai.Policy.AllowBasicAttack && basicDamage > 0)
                return Result(source.Profile.Range, WorldCombatGeometry.CanHit(from, targetPosition, source.Profile.Range, map.CanEnter)
                    ? WorldMonsterAiMode.BasicAttack : WorldMonsterAiMode.Pursuing, basic: true);
            int reach = Math.Max(source.Profile.Range, viableReach);
            return Result(reach, WorldCombatGeometry.CanHit(from, targetPosition, reach, map.CanEnter)
                ? WorldMonsterAiMode.Waiting : WorldMonsterAiMode.Pursuing);
        }
    }
}
