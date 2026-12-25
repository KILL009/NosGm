using System;
using System.Collections.Generic;
using System.Linq;

namespace NosGm.World.Runtime;

// Generic original PvE statistics; the trusted host provides the base
// values, never the client. Percentages are integer basis points (10,000=100%).
public enum WorldDamageKind { Physical, Arcane }
[Flags]
public enum WorldCombatImmunity
{
    None = 0, PhysicalDamage = 1, ArcaneDamage = 2, Debuff = 4, Control = 8
}

public readonly record struct WorldCombatStats(int AttackPower, int FlatDefense, int PhysicalResistanceBps,
    int ArcaneResistanceBps, WorldDamageKind DamageKind, WorldCombatImmunity Immunities)
{
    public const int ResistanceLimit = 10000;
    public const WorldCombatImmunity AllImmunities = WorldCombatImmunity.PhysicalDamage |
        WorldCombatImmunity.ArcaneDamage | WorldCombatImmunity.Debuff | WorldCombatImmunity.Control;
    public bool IsValidBase => AttackPower > 0 && FlatDefense >= 0 &&
        PhysicalResistanceBps >= -ResistanceLimit && PhysicalResistanceBps <= ResistanceLimit &&
        ArcaneResistanceBps >= -ResistanceLimit && ArcaneResistanceBps <= ResistanceLimit &&
        (DamageKind == WorldDamageKind.Physical || DamageKind == WorldDamageKind.Arcane) &&
        (Immunities & ~AllImmunities) == 0;
}

public enum WorldCombatEffectKind
{
    AttackPower, FlatDefense, PhysicalResistance, ArcaneResistance,
    BlockAttack, PhysicalImmunity, ArcaneImmunity, DebuffImmunity, ControlImmunity
}

// One effect ID per target generation. Same-ID application cannot stack
// or extend a live effect. Different IDs aggregate in wide integers.
public readonly record struct WorldCombatEffect(int Id, WorldCombatEffectKind Kind, int Amount, int DurationMs)
{
    public const int MinimumDurationMs = 25;
    public const int MaximumDurationMs = 600000;
    public const int MaximumFlatModifier = 1000000;

    public bool IsValid => Id > 0 && DurationMs >= MinimumDurationMs && DurationMs <= MaximumDurationMs &&
        Amount != 0 && (Kind switch
        {
            WorldCombatEffectKind.AttackPower or WorldCombatEffectKind.FlatDefense =>
                Amount >= -MaximumFlatModifier && Amount <= MaximumFlatModifier,
            WorldCombatEffectKind.PhysicalResistance or WorldCombatEffectKind.ArcaneResistance =>
                Amount >= -WorldCombatStats.ResistanceLimit && Amount <= WorldCombatStats.ResistanceLimit,
            WorldCombatEffectKind.BlockAttack or WorldCombatEffectKind.PhysicalImmunity or
                WorldCombatEffectKind.ArcaneImmunity or WorldCombatEffectKind.DebuffImmunity or
                WorldCombatEffectKind.ControlImmunity => Amount == 1,
            _ => false
        });

    public bool IsHarmful => Kind == WorldCombatEffectKind.BlockAttack || Amount < 0;
}

public enum WorldCombatHitOutcome { Damage, Mitigated, Immune }
internal readonly record struct WorldCombatEffectInstance(WorldCombatEffect Effect, long AppliedAt);

internal static class WorldCombatRules
{
    internal const int MaxActiveEffects = 16;

    internal static bool CanApply(WorldCombatStats stats, WorldCombatEffect effect) =>
        effect.IsValid &&
        (!effect.IsHarmful || (stats.Immunities & WorldCombatImmunity.Debuff) == 0) &&
        (effect.Kind != WorldCombatEffectKind.BlockAttack || (stats.Immunities & WorldCombatImmunity.Control) == 0);

    // Aggregate first, clamp once; insertion order cannot change rounding,
    // resistance, or available damage. The ledger is deliberately bounded.
    internal static void Recompute(WorldCombatant state)
    {
        var stats = state.BaseStats;
        long power = stats.AttackPower, defense = stats.FlatDefense,
            physical = stats.PhysicalResistanceBps, arcane = stats.ArcaneResistanceBps;
        var immunity = stats.Immunities;
        bool blocked = false;
        foreach (var instance in state.ActiveEffects.Values)
        {
            var e = instance.Effect;
            switch (e.Kind)
            {
                case WorldCombatEffectKind.AttackPower: power += e.Amount; break;
                case WorldCombatEffectKind.FlatDefense: defense += e.Amount; break;
                case WorldCombatEffectKind.PhysicalResistance: physical += e.Amount; break;
                case WorldCombatEffectKind.ArcaneResistance: arcane += e.Amount; break;
                case WorldCombatEffectKind.BlockAttack: blocked = true; break;
                case WorldCombatEffectKind.PhysicalImmunity: immunity |= WorldCombatImmunity.PhysicalDamage; break;
                case WorldCombatEffectKind.ArcaneImmunity: immunity |= WorldCombatImmunity.ArcaneDamage; break;
                case WorldCombatEffectKind.DebuffImmunity: immunity |= WorldCombatImmunity.Debuff; break;
                case WorldCombatEffectKind.ControlImmunity: immunity |= WorldCombatImmunity.Control; break;
            }
        }
        state.EffectiveStats = new((int)Math.Clamp(power, 0, int.MaxValue), (int)Math.Clamp(defense, 0, int.MaxValue),
            (int)Math.Clamp(physical, -WorldCombatStats.ResistanceLimit, WorldCombatStats.ResistanceLimit),
            (int)Math.Clamp(arcane, -WorldCombatStats.ResistanceLimit, WorldCombatStats.ResistanceLimit),
            stats.DamageKind, immunity);
        state.AttackBlocked = blocked;
        state.EffectViews = Array.AsReadOnly(state.ActiveEffects.Values.Select(e => e.Effect).OrderBy(e => e.Id).ToArray());
    }

    // No wall-clock arithmetic, unbounded catch-up or random rolls.
    // Expiration occurs at the exact duration boundary.
    internal static bool Expire(WorldCombatant state, TimeProvider clock, long now)
    {
        if (state.ActiveEffects.Count == 0) return false;
        List<int> expired = null;
        foreach (var (id, instance) in state.ActiveEffects)
            if (clock.GetElapsedTime(instance.AppliedAt, now) >= TimeSpan.FromMilliseconds(instance.Effect.DurationMs))
                (expired ??= new()).Add(id);
        if (expired == null) return false;
        foreach (int id in expired) state.ActiveEffects.Remove(id);
        Recompute(state);
        return true;
    }

    internal static (int Damage, WorldCombatHitOutcome Outcome) ResolveDamage(WorldCombatStats source,
        WorldCombatStats target, int remainingHealth)
    {
        if (remainingHealth <= 0) return (0, WorldCombatHitOutcome.Mitigated);
        var immunity = source.DamageKind == WorldDamageKind.Physical
            ? WorldCombatImmunity.PhysicalDamage : WorldCombatImmunity.ArcaneDamage;
        if ((target.Immunities & immunity) != 0) return (0, WorldCombatHitOutcome.Immune);
        int resistance = source.DamageKind == WorldDamageKind.Physical
            ? target.PhysicalResistanceBps : target.ArcaneResistanceBps;
        // Subtraction and multiplication are widened before arithmetic;
        // round downward once and clamp to live HP, including overkill.
        long afterDefense = Math.Max(0L, (long)source.AttackPower - target.FlatDefense);
        long scaled = afterDefense * (WorldCombatStats.ResistanceLimit - resistance) /
            WorldCombatStats.ResistanceLimit;
        int damage = (int)Math.Min(remainingHealth, scaled);
        return (damage, damage > 0 ? WorldCombatHitOutcome.Damage : WorldCombatHitOutcome.Mitigated);
    }
}
