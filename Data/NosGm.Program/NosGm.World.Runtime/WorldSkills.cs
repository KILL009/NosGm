using System;
using System.Collections.Generic;
using System.Linq;

namespace NosGm.World.Runtime;

// Trusted host definitions only. No packet, character skill ID or SQL write
// authorizes a cast. Zero pulses means immediate application on completion;
// otherwise the first pulse is due one interval after completion.
public enum WorldSkillKind { Damage, Heal, RestoreMana }
public readonly record struct WorldCombatSkillDefinition(int Id, WorldSkillKind Kind, int Power,
    int Range, int CastMs, int CooldownMs, int HpCost, int MpCost)
{
    public WorldDamageKind DamageKind { get; init; }
    public int PulseCount { get; init; }
    public int PulseIntervalMs { get; init; }
    public bool IsValid => Id > 0 && Power > 0 &&
        (Kind is WorldSkillKind.Damage or WorldSkillKind.Heal or WorldSkillKind.RestoreMana) &&
        (DamageKind is WorldDamageKind.Physical or WorldDamageKind.Arcane) &&
        Range >= 1 && Range <= WorldCombatProfile.MaxRange &&
        CastMs >= 0 && CastMs <= 60000 && CooldownMs >= 100 && CooldownMs <= 60000 &&
        HpCost >= 0 && MpCost >= 0 &&
        (PulseCount == 0 && PulseIntervalMs == 0 ||
         PulseCount >= 1 && PulseCount <= 32 && PulseIntervalMs >= 100 && PulseIntervalMs <= 60000);
}
public readonly record struct WorldSkillCastView(int SkillId, long Sequence, WorldCombatHandle Target, int CastMs);
public readonly record struct WorldSkillPulseView(int SkillId, long Sequence, WorldCombatHandle Target, int RemainingPulses);
public enum WorldSkillStage { Started, Canceled, Completed, Pulse }
public readonly record struct WorldSkillEvent(WorldCombatHandle Caster, WorldCombatHandle Target,
    int SkillId, long Sequence, WorldSkillStage Stage, int HealthDelta, int ManaDelta);

internal readonly record struct WorldSkillCast(WorldCombatSkillDefinition Definition, long Sequence,
    WorldCombatHandle Target, long StartedAt)
{
    internal WorldSkillCastView View => new(Definition.Id, Sequence, Target, Definition.CastMs);
}
internal readonly record struct WorldSkillPulse(WorldSkillCast Cast, int Remaining, long LastPulse)
{
    internal WorldSkillPulseView View => new(Cast.Definition.Id, Cast.Sequence, Cast.Target, Remaining);
}

internal sealed class WorldSkillLedger
{
    internal const int MaximumDefinitions = 16;
    internal readonly Dictionary<int, WorldCombatSkillDefinition> Definitions = new();
    internal readonly Dictionary<int, long> Cooldowns = new();
    internal readonly Dictionary<int, WorldSkillPulse> Pulses = new();
    internal long LastSequence;
    internal WorldSkillCast? Pending;
    internal IReadOnlyList<WorldSkillPulseView> PulseViews => Pulses.Count == 0
        ? Array.Empty<WorldSkillPulseView>()
        : Array.AsReadOnly(Pulses.Values.OrderBy(p => p.Cast.Definition.Id).Select(p => p.View).ToArray());

    internal static bool CanPay(WorldCombatant state, WorldCombatSkillDefinition skill) =>
        state.Health > skill.HpCost && state.Mana >= skill.MpCost;
    internal bool Ready(WorldCombatSkillDefinition skill, TimeProvider clock, long now) =>
        !Cooldowns.TryGetValue(skill.Id, out long last) ||
        clock.GetElapsedTime(last, now) >= TimeSpan.FromMilliseconds(skill.CooldownMs);
    internal void ClearActions()
    {
        Pending = null;
        Pulses.Clear();
    }
}
