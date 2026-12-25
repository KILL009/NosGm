using System;
using System.Linq;
using System.Collections.Generic;

namespace NosGm.World.Runtime;

public sealed partial class WorldMapEntityRuntime
{
    public const int MaxMonsterAiTargets = WorldMonsterAiState.MaximumTargets;
    public const int MaxMonsterAiDecisionsPerTick = 64;
    private int _monsterAiCursor;
    private WorldMonsterAiMetrics _monsterAiMetrics;

    public bool TryEnableMonsterAi(WorldCombatHandle monster, WorldMonsterAiPolicy policy)
    {
        lock (_gate)
        {
            if (_closed || !_combatEnabled || monster.Key.Kind != WorldCombatKind.Monster ||
                !FindCombatant(monster, out var actor) || !_spawns[monster.Key.Id].Hostile ||
                !_presence.EnableMonsterAi(_world, MapId, _runtimeId, actor, policy)) return false;
            ClearCombatNavigation(actor);
            return true;
        }
    }

    public bool TryAuthorizeMonsterAiTarget(WorldCombatHandle monster, WorldCombatHandle target)
    {
        lock (_gate)
            return !_closed && _combatEnabled && FindCombatant(monster, out var actor) &&
                FindCombatant(target, out var victim) &&
                _presence.AuthorizeMonsterAiTarget(_world, MapId, _runtimeId, actor, victim);
    }

    public bool TryRevokeMonsterAiTarget(WorldCombatHandle monster, WorldCombatHandle target)
    {
        lock (_gate)
        {
            if (_closed || !_combatEnabled || !FindCombatant(monster, out var actor) ||
                !_presence.RevokeMonsterAiTarget(_world, MapId, _runtimeId, actor, target)) return false;
            if (actor.Target == target)
            {
                ClearCombatNavigation(actor);
                actor.MonsterAi.BasicAllowed = false;
                actor.MonsterAi.Mode = WorldMonsterAiMode.Idle;
            }
            return true;
        }
    }

    public bool TryDisableMonsterAi(WorldCombatHandle monster)
    {
        lock (_gate)
        {
            if (_closed || !_combatEnabled || !FindCombatant(monster, out var actor) ||
                !_presence.DisableMonsterAi(_world, MapId, _runtimeId, actor)) return false;
            ClearCombatNavigation(actor);
            return true;
        }
    }

    public WorldMonsterAiView? ReadMonsterAi(WorldCombatHandle monster)
    {
        lock (_gate)
        {
            if (_closed || !_combatEnabled) return null;
            ReconcileCombat();
            return FindCombatant(monster, out var actor) && actor.MonsterAi != null &&
                _presence.CombatPairCurrent(_world, MapId, _runtimeId, actor, actor)
                ? actor.MonsterAi.View(actor) : null;
        }
    }

    public WorldMonsterAiMetrics ReadMonsterAiMetrics()
    {
        lock (_gate) return _monsterAiMetrics;
    }

    // Called after skill completion, so a newly chosen instant cast is not
    // committed until the next paced tick. All movement uses the existing
    // bounded pathfinder; no separate per-monster timers or tasks.
    private void TickMonsterAi(long now, HashSet<WorldCombatHandle> completed)
    {
        _monsterAiMetrics = default;
        var actors = _combatants.Values.Where(c => c.MonsterAi != null && c.Health > 0)
            .OrderBy(c => c.Handle.Key.Id).ToArray();
        if (actors.Length == 0) return;
        int start = _monsterAiCursor % actors.Length;
        int visited = 0, decisions = 0, targets = 0, skills = 0, casts = 0;
        for (; visited < actors.Length && decisions < MaxMonsterAiDecisionsPerTick; visited++)
        {
            var source = actors[(start + visited) % actors.Length];
            var ai = source.MonsterAi;
            if (completed.Contains(source.Handle) || ai.LastDecision.HasValue &&
                _combatClock.GetElapsedTime(ai.LastDecision.Value, now) <
                TimeSpan.FromMilliseconds(ai.Policy.DecisionIntervalMs)) continue;
            var decision = _presence.DecideMonsterAi(_world, _map, _runtimeId, source, _combatClock, now);
            decisions++;
            targets += decision.TargetChecks;
            skills += decision.SkillChecks;
            if (decision.CastStarted) casts++;
            ai.LastDecision = _combatClock.GetTimestamp();
            ai.Mode = decision.Mode;
            ai.BasicAllowed = false;
            if (decision.Target is { } handle && FindCombatant(handle, out var victim) &&
                _presence.CombatPairCurrent(_world, MapId, _runtimeId, source, victim) &&
                AssignCombatNavigation(source, victim, decision.Reach))
            {
                source.Target = handle;
                ai.BasicAllowed = decision.BasicAllowed;
            }
            else
            {
                ClearCombatNavigation(source);
                ai.Mode = WorldMonsterAiMode.Idle;
            }
        }
        _monsterAiCursor = (start + visited) % actors.Length;
        _monsterAiMetrics = new(decisions, targets, skills, casts);
    }
}
