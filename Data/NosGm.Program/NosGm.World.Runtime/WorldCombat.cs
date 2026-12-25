using System;
using System.Collections.Generic;
using NosGm.PathFinder;

namespace NosGm.World.Runtime;

// These are host-owned, generic PvE contracts, not client commands or
// a reconstruction of any game's damage formula. Health is transient.
public enum WorldCombatKind { Player, Monster, Pet, Partner }
public readonly record struct WorldCombatKey(WorldCombatKind Kind, long Id);
public readonly record struct WorldCombatHandle(WorldCombatKey Key, Guid Generation);
public readonly record struct WorldCombatProfile(int Health, int MaxHealth, int Damage, int Range, int CooldownMs)
{
    public const int MaxRange = 16;
    public WorldCombatStats? Stats { get; init; }
    public int Mana { get; init; }
    public int MaxMana { get; init; }
    public bool IsValid => Health > 0 && MaxHealth >= Health && Damage > 0 && Mana >= 0 && MaxMana >= Mana &&
        Range >= 1 && Range <= MaxRange && CooldownMs >= 100 && CooldownMs <= 60000 &&
        (!Stats.HasValue || Stats.Value.IsValidBase && Stats.Value.AttackPower == Damage);
}
public readonly record struct WorldCombatView(WorldCombatHandle Handle, int Health, int MaxHealth)
{
    public WorldCombatStats Stats { get; init; }
    public int Mana { get; init; }
    public int MaxMana { get; init; }
    public WorldSkillCastView? PendingSkill { get; init; }
    public IReadOnlyList<WorldSkillPulseView> PeriodicSkills { get; init; }
    public bool AttackBlocked { get; init; }
    // Definition duration, not remaining time. Ordered upserts are authoritative.
    public IReadOnlyList<WorldCombatEffect> Effects { get; init; }
}
public readonly record struct WorldCombatHit(WorldCombatHandle Attacker, WorldCombatHandle Target,
    int Damage, int RemainingHealth)
{
    public WorldCombatHitOutcome Outcome { get; init; }
    public WorldDamageKind DamageKind { get; init; }
    public int SkillId { get; init; }
    public long SkillSequence { get; init; }
    public bool IsPeriodic { get; init; }
}
public enum WorldCombatChange { Initial, Upsert, Remove, Hits }
public sealed record WorldCombatBatch(WorldCombatChange Change, IReadOnlyList<WorldCombatView> Combatants,
    IReadOnlyList<WorldCombatHit> Hits)
{
    public IReadOnlyList<WorldSkillEvent> SkillEvents { get; init; } = Array.Empty<WorldSkillEvent>();
}

internal sealed class WorldCombatant
{
    internal WorldCombatHandle Handle;
    internal WorldCombatProfile Profile;
    internal long OwnerId;
    internal Guid OwnerLease;
    internal int Health;
    internal int Mana;
    internal readonly WorldSkillLedger Skills = new();
    internal WorldMonsterAiState MonsterAi;
    internal RouteCell? MonsterSpawn;
    internal long? LastAttack;
    internal WorldCombatHandle? Target;
    internal WorldCombatStats BaseStats;
    internal WorldCombatStats EffectiveStats;
    internal bool AttackBlocked;
    internal readonly Dictionary<int, WorldCombatEffectInstance> ActiveEffects = new();
    internal IReadOnlyList<WorldCombatEffect> EffectViews = Array.Empty<WorldCombatEffect>();
    internal WorldCombatView View => new(Handle, Health, Profile.MaxHealth)
    { Stats = EffectiveStats, AttackBlocked = AttackBlocked, Effects = EffectViews, Mana = Mana, MaxMana = Profile.MaxMana,
        PendingSkill = Skills.Pending?.View, PeriodicSkills = Skills.PulseViews };
}

internal static class WorldCombatGeometry
{
    // Bounded, deterministic Euclidean reach and strict corner line of sight.
    // Only the immutable server grid is consulted. No route cost equivalence:
    // a nearby target on the other side of a wall cannot be hit.
    internal static bool CanHit(RouteCell from, RouteCell to, int range, Func<short, short, bool> open)
    {
        if (range < 1 || range > WorldCombatProfile.MaxRange) return false;
        long dx = (long)to.X - from.X, dy = (long)to.Y - from.Y;
        if (dx * dx + dy * dy > (long)range * range || !open(from.X, from.Y) || !open(to.X, to.Y)) return false;
        int x = from.X, y = from.Y;
        int ax = Math.Abs((int)dx), ay = Math.Abs((int)dy);
        int sx = Math.Sign(dx), sy = Math.Sign(dy), ix = 0, iy = 0;
        // Supercover crossing order is symmetric in either direction. At
        // exact corner crossings CanStep checks both adjacent side cells.
        while (ix < ax || iy < ay)
        {
            int horizontal = (1 + 2 * ix) * ay;
            int vertical = (1 + 2 * iy) * ax;
            int nx = x, ny = y;
            if (horizontal <= vertical) { nx += sx; ix++; }
            if (horizontal >= vertical) { ny += sy; iy++; }
            if (!BoundedFlowField.CanStep(new((short)x, (short)y), new((short)nx, (short)ny), open)) return false;
            x = nx; y = ny;
        }
        return true;
    }

    internal static WorldNavigationKey? NavigationKey(WorldCombatKey key) => key.Kind switch
    {
        WorldCombatKind.Monster => new(WorldNavigationKind.Monster, key.Id),
        WorldCombatKind.Pet => new(WorldNavigationKind.Pet, key.Id),
        WorldCombatKind.Partner => new(WorldNavigationKind.Partner, key.Id),
        _ => null
    };

    internal static WorldCombatKey CombatKey(WorldNavigationKey key) => new(key.Kind switch
    {
        WorldNavigationKind.Monster => WorldCombatKind.Monster,
        WorldNavigationKind.Pet => WorldCombatKind.Pet,
        WorldNavigationKind.Partner => WorldCombatKind.Partner,
        _ => throw new ArgumentOutOfRangeException(nameof(key))
    }, key.Id);

    internal static bool WithinLeash(WorldCombatant attacker, RouteCell to) =>
        !attacker.MonsterSpawn.HasValue ||
        Math.Max(Math.Abs(attacker.MonsterSpawn.Value.X - to.X), Math.Abs(attacker.MonsterSpawn.Value.Y - to.Y)) <= 32;

    internal static bool Opposed(WorldCombatKey a, WorldCombatKey b) =>
        a != b && (a.Kind == WorldCombatKind.Monster) != (b.Kind == WorldCombatKind.Monster);
}
