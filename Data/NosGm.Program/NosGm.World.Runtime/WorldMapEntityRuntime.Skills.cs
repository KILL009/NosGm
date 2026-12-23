using System;

namespace NosGm.World.Runtime;

public sealed partial class WorldMapEntityRuntime
{
    public const int MaxSkillsPerCombatant = WorldSkillLedger.MaximumDefinitions;
    public const int MaxSkillActionsPerTick = 128;
    private int _skillCursor;

    // No skill definition or action is exposed to untrusted socket handlers.
    // Registration is append-only per exact living generation.
    public bool TryAuthorizeSkill(WorldCombatHandle caster, WorldCombatSkillDefinition definition)
    {
        lock (_gate)
            return !_closed && _combatEnabled && FindCombatant(caster, out var source) &&
                _presence.AuthorizeSkill(_world, MapId, _runtimeId, source, definition);
    }

    // The trusted host assigns a strictly increasing positive sequence per
    // generation. Accepted sequences are retired even on cancellation.
    public bool TryStartSkill(WorldCombatHandle caster, WorldCombatHandle target, int skillId, long sequence)
    {
        lock (_gate)
            return !_closed && _combatEnabled && FindCombatant(caster, out var source) &&
                source.MonsterAi == null && FindCombatant(target, out var victim) &&
                (caster.Key.Kind != WorldCombatKind.Monster || _spawns[caster.Key.Id].Hostile) &&
                _presence.StartSkill(_world, _map, _runtimeId, source, victim, skillId, sequence,
                    _combatClock, _combatClock.GetTimestamp());
    }

    public bool TryCancelSkill(WorldCombatHandle caster, long sequence)
    {
        lock (_gate)
            return !_closed && _combatEnabled && FindCombatant(caster, out var source) &&
                _presence.CancelSkill(_world, MapId, _runtimeId, source, sequence);
    }

    private void RemoveDefeated(WorldCombatHandle handle)
    {
        if (!FindCombatant(handle, out var victim) || victim.Health != 0) return;
        ClearCombatNavigation(victim);
        if (WorldCombatGeometry.NavigationKey(victim.Handle.Key) is { } nav) Remove(nav);
    }
}
