using System;
using System.Collections.Generic;

namespace NosGm.World.Runtime;

// Original, opt-in monster behavior. No production AI tables or client input.
// Detection is bounded by the existing 32-cell monster leash; at least 16
// ensures that all legal skill/basic hit ranges fit inside detection.
public readonly record struct WorldMonsterAiPolicy(int DecisionIntervalMs, int DetectionRange,
    int HealBelowBps, int RestoreManaBelowBps, bool AllowBasicAttack)
{
    public bool IsValid => DecisionIntervalMs >= 100 && DecisionIntervalMs <= 5000 &&
        DetectionRange >= WorldCombatProfile.MaxRange && DetectionRange <= 32 &&
        HealBelowBps >= 0 && HealBelowBps <= 10000 &&
        RestoreManaBelowBps >= 0 && RestoreManaBelowBps <= 10000;
}

public enum WorldMonsterAiMode { Idle, Pursuing, Waiting, Casting, Healing, RestoringMana, BasicAttack }

public readonly record struct WorldMonsterAiView(WorldCombatHandle Monster, WorldMonsterAiPolicy Policy,
    WorldCombatHandle? Target, WorldMonsterAiMode Mode, int AuthorizedTargets);

public readonly record struct WorldMonsterAiMetrics(int Decisions, int TargetChecks, int SkillChecks, int CastsStarted);

internal sealed class WorldMonsterAiState
{
    internal const int MaximumTargets = 16;
    internal readonly HashSet<WorldCombatHandle> Targets = new();
    internal readonly WorldMonsterAiPolicy Policy;
    internal long? LastDecision;
    internal WorldMonsterAiMode Mode;
    internal bool BasicAllowed;
    internal WorldMonsterAiState(WorldMonsterAiPolicy policy) => Policy = policy;
    internal WorldMonsterAiView View(WorldCombatant actor) =>
        new(actor.Handle, Policy, actor.Target, Mode, Targets.Count);
}

internal readonly record struct WorldMonsterAiDecision(WorldCombatHandle? Target, int Reach,
    WorldMonsterAiMode Mode, bool BasicAllowed, int TargetChecks, int SkillChecks, bool CastStarted);
