#if NET11_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NosGm.DAL;
using NosGm.World.Runtime;

internal static partial class TradeSqlIntegration
{
    private static async Task CheckFoundation38SkillsAsync(RuntimePersistenceScope scope,
        WorldCharacterBootstrap storedOwner, CancellationToken token)
    {
        var world = Guid.NewGuid();
        var clock = new NavigationClock();
        var presence = WorldMapPresence.For(scope);
        var owner = storedOwner with { MapX = 1, MapY = 1 };
        var lease = Guid.NewGuid();
        var playerKey = new WorldCombatKey(WorldCombatKind.Player, owner.CharacterId);
        var monsterKey = new WorldCombatKey(WorldCombatKind.Monster, EntitySpawn);
        var profile = new WorldCombatProfile(100, 100, 10, 4, 100) { Mana = 50, MaxMana = 50 };
        var monsterProfile = new WorldCombatProfile(500, 500, 10, 4, 100);
        var strike = new WorldCombatSkillDefinition(1, WorldSkillKind.Damage, 40, 4, 150, 200, 5, 10);
        var periodic = new WorldCombatSkillDefinition(2, WorldSkillKind.Damage, 20, 4, 0, 100, 0, 5)
            { PulseCount = 3, PulseIntervalMs = 100, DamageKind = WorldDamageKind.Arcane };
        var heal = new WorldCombatSkillDefinition(3, WorldSkillKind.Heal, int.MaxValue, 1, 0, 100, 0, 0);
        var restore = new WorldCombatSkillDefinition(4, WorldSkillKind.RestoreMana, int.MaxValue, 1, 0, 100, 0, 0);
        await using var runtime = await WorldMapEntityRuntime.OpenCoreAsync(scope, world, DefinitionKey, clock, false, token, true);
        Check(runtime != null && presence.TryEnter(world, lease, owner), "SQL fixture and current owner");
        var feed = await runtime.SubscribeAsync(presence, world, lease, owner, token, true);
        Check(feed != null, "authorized combat observer");
        Check(!runtime.TryRegisterCombatant(playerKey, profile with { Mana = 51 }, out _), "invalid MP bounds");
        Check(runtime.TryRegisterCombatant(playerKey, profile, out var player), "player resource ledger");
        Check(runtime.TryRegisterCombatant(monsterKey, monsterProfile, out var monster), "monster generation");

        void Drain() { while (feed.TryRead(out _)) { } }
        WorldSkillEvent[] Events()
        {
            var events = new List<WorldSkillEvent>();
            while (feed.TryRead(out var update))
                if (update.Combat != null) events.AddRange(update.Combat.SkillEvents);
            return events.ToArray();
        }
        WorldCombatView Player() => runtime.ReadCombatant(player).Value;
        int MonsterHp() => runtime.ReadCombatant(monster).Value.Health;
        void Advance(int ms) { clock.Advance(ms); runtime.Tick(token); }
        void Resource(int hp, int mp)
        {
            Check(Player().Health == hp && Player().Mana == mp && Player().MaxMana == 50,
                "exact transient resource accounting");
        }

        Check(!runtime.TryAuthorizeSkill(player, strike with { CastMs = -1 }) &&
            !runtime.TryAuthorizeSkill(player, strike with { Kind = (WorldSkillKind)99 }) &&
            !runtime.TryAuthorizeSkill(player, periodic with { PulseCount = 33 }) &&
            !runtime.TryAuthorizeSkill(player, periodic with { PulseIntervalMs = 0 }) &&
            !runtime.TryStartSkill(player, monster, 1, 1), "invalid and unknown definitions denied");
        Check(runtime.TryAuthorizeSkill(player, strike) && runtime.TryAuthorizeSkill(player, periodic) &&
            runtime.TryAuthorizeSkill(player, heal) && runtime.TryAuthorizeSkill(player, restore), "trusted catalog");
        Check(!runtime.TryAuthorizeSkill(player, strike with { Power = 999 }) &&
            !runtime.TryStartSkill(player, player, strike.Id, 1) &&
            !runtime.TryStartSkill(player, monster, heal.Id, 1) &&
            !runtime.TryStartSkill(player, monster, strike.Id, 0), "catalog immutable, opposing/friendly rules and positive sequence");
        Check(runtime.TryAuthorizeSkill(player, strike with { Id = 5, HpCost = 100 }) &&
            runtime.TryAuthorizeSkill(player, strike with { Id = 6, MpCost = 51 }) &&
            runtime.TryAuthorizeSkill(player, strike with { Id = 7, Range = 1 }) &&
            !runtime.TryStartSkill(player, monster, 5, 1) && !runtime.TryStartSkill(player, monster, 6, 1) &&
            !runtime.TryStartSkill(player, monster, 7, 1), "nonlethal HP, MP and server reach");
        int accepted = 0;
        Parallel.For(0, 64, _ => { if (runtime.TryStartSkill(player, monster, strike.Id, 1)) Interlocked.Increment(ref accepted); });
        Equal(1, accepted, "same sequence concurrent start exactly once");
        Equal(1, Events().Count(e => e.Stage == WorldSkillStage.Started), "one ordered start");
        runtime.Tick(token);
        Advance(100);
        Resource(100, 50);
        Equal(500, MonsterHp(), "no early damage");
        Check(!runtime.TryStartSkill(player, monster, strike.Id, 2), "one pending cast");
        int canceled = 0;
        Parallel.For(0, 64, _ => { if (runtime.TryCancelSkill(player, 1)) Interlocked.Increment(ref canceled); });
        Equal(1, canceled, "concurrent cancellation once");
        Check(!runtime.TryStartSkill(player, monster, strike.Id, 1), "canceled sequence retired");
        Resource(100, 50);
        Check(runtime.TryStartSkill(player, monster, strike.Id, 2), "new sequence after cancel");
        Advance(125);
        Equal(500, MonsterHp(), "cast not yet due");
        clock.Advance(25);
        Parallel.For(0, 64, _ => runtime.Tick(token));
        Resource(95, 40);
        Equal(460, MonsterHp(), "one committed hit");
        Equal(1, Events().Count(e => e.Sequence == 2 && e.Stage == WorldSkillStage.Completed), "one completion");
        Check(!runtime.TryStartSkill(player, monster, strike.Id, 2) &&
            !runtime.TryStartSkill(player, monster, strike.Id, 3), "replay and cooldown rejected");
        Advance(175);
        Check(!runtime.TryStartSkill(player, monster, strike.Id, 3), "cooldown not early");
        Advance(25);
        Check(runtime.TryStartSkill(player, monster, strike.Id, 3), "cooldown exact boundary");
        Check(runtime.TryApplyCombatEffect(player, new(1, WorldCombatEffectKind.BlockAttack, 1, 500)), "control during cast");
        Advance(150);
        Resource(95, 40);
        Equal(460, MonsterHp(), "blocked completion pays nothing");
        Check(!runtime.TryStartSkill(player, monster, strike.Id, 3) &&
            runtime.TryRemoveCombatEffect(player, 1), "blocked sequence retired");
        Pass("Foundation 38 authorized catalog, resource and range bounds, concurrent start/cancel/commit, cast and cooldown boundaries");

        Check(runtime.TryStartSkill(player, monster, periodic.Id, 4), "periodic start");
        Advance(25);
        Resource(95, 35);
        Equal(460, MonsterHp(), "first pulse not immediate");
        Check(Player().PeriodicSkills.Single().RemainingPulses == 3 &&
            !runtime.TryStartSkill(player, monster, periodic.Id, 5), "one live sequence per skill");
        Check(runtime.TryApplyCombatEffect(monster, new(2, WorldCombatEffectKind.ArcaneImmunity, 1, 150)), "pulse immunity");
        Advance(100);
        Resource(95, 35);
        Equal(460, MonsterHp(), "pulse respects live immunity");
        Equal(2, Player().PeriodicSkills.Single().RemainingPulses, "immune pulse still consumes one interval");
        clock.Advance(1000);
        Parallel.For(0, 64, _ => runtime.Tick(token));
        Equal(440, MonsterHp(), "large elapsed interval executes only one pulse");
        Equal(1, Player().PeriodicSkills.Single().RemainingPulses, "no burst catch-up");
        Advance(100);
        Equal(420, MonsterHp(), "last pulse");
        Check(Player().PeriodicSkills.Count == 0, "completed periodic sequence removed");
        Equal(3, Events().Count(e => e.Sequence == 4 && e.Stage == WorldSkillStage.Pulse), "exact pulse events");

        Check(runtime.TryStartSkill(player, player, heal.Id, 5), "self heal");
        Advance(25);
        Resource(100, 35);
        Check(runtime.TryStartSkill(player, player, restore.Id, 6), "self mana recovery");
        Advance(25);
        Resource(100, 50);
        Check(runtime.TryStartSkill(player, monster, periodic.Id, 7), "second periodic");
        Advance(25);
        Check(runtime.TryCancelSkill(player, 7) && !runtime.TryCancelSkill(player, 7), "cancel live periodic once");
        Advance(200);
        Resource(100, 45);
        Equal(420, MonsterHp(), "periodic cancellation stops future pulses, no refund");
        Pass("Foundation 38 periodic pacing, typed immunity, capped recovery and idempotent periodic cancellation");

        // Catalog cannot grow without bound, even under parallel enrollment.
        int slots = 0;
        Parallel.For(0, 64, i =>
        {
            if (runtime.TryAuthorizeSkill(player, heal with { Id = 100 + i })) Interlocked.Increment(ref slots);
        });
        Equal(WorldMapEntityRuntime.MaxSkillsPerCombatant - 7, slots, "concurrent bounded catalog");
        Check(runtime.TryStartSkill(player, monster, strike.Id, 8), "cast before movement");
        Check(presence.Step(world, owner.CharacterId, lease, owner.Map, 0, 1, true), "authorized step out of skill range");
        Advance(150);
        Resource(100, 45);
        Equal(420, MonsterHp(), "cast revalidates distance at commitment");
        Check(Player().PendingSkill == null && presence.Step(world, owner.CharacterId, lease, owner.Map, 1, 1, true),
            "out-of-range cast canceled, owner returns");
        Check(runtime.TryStartSkill(player, monster, strike.Id, 9), "cast against current monster");
        Check(runtime.DespawnMonster(EntitySpawn) && runtime.RespawnMonster(EntitySpawn), "monster generation replacement");
        Check(runtime.TryRegisterCombatant(monsterKey, monsterProfile, out var freshMonster) && freshMonster != monster,
            "new exact monster handle");
        Advance(200);
        Resource(100, 45);
        Check(Player().PendingSkill == null &&
            runtime.ReadCombatant(freshMonster).Value.Health == 500 &&
            !runtime.TryStartSkill(player, monster, strike.Id, 10), "stale target cannot hit replacement");
        Check(runtime.TryStartSkill(player, freshMonster, periodic.Id, 10), "periodic on new target");
        Advance(25);
        Resource(100, 40);
        Drain();

        Parallel.Invoke(
            () => presence.Leave(world, owner.CharacterId, lease),
            () => runtime.TryCancelSkill(player, 10));
        Check(runtime.ReadCombatant(player) == null &&
            !runtime.TryStartSkill(player, freshMonster, periodic.Id, 11) &&
            !runtime.TryCancelSkill(player, 9), "stale source invalidated");
        var replacement = Guid.NewGuid();
        Check(presence.TryEnter(world, replacement, owner), "new player lease");
        var freshFeed = await runtime.SubscribeAsync(presence, world, replacement, owner, token, true);
        Check(freshFeed != null, "replacement combat feed");
        Check(runtime.TryRegisterCombatant(playerKey, profile, out var fresh) && fresh != player, "new player generation");
        Advance(500);
        var state = runtime.ReadCombatant(fresh).Value;
        Check(state.Health == 100 && state.Mana == 50 && state.PendingSkill == null && state.PeriodicSkills.Count == 0 &&
            runtime.ReadCombatant(freshMonster).Value.Health == 500 &&
            !runtime.TryStartSkill(fresh, freshMonster, strike.Id, 1), "no inherited skills, pulses, costs or sequence");
        Check(runtime.TryAuthorizeSkill(fresh, heal) && runtime.TryStartSkill(fresh, fresh, heal.Id, 1),
            "fresh generation sequence and cancel/commit race");
        clock.Advance(25);
        bool raceCancel = false;
        Parallel.Invoke(() => runtime.Tick(token), () => raceCancel = runtime.TryCancelSkill(fresh, 1));
        var terminals = new List<WorldSkillEvent>();
        while (freshFeed.TryRead(out var update))
            if (update.Combat != null) terminals.AddRange(update.Combat.SkillEvents.Where(e =>
                e.Caster == fresh && e.Sequence == 1 && e.Stage != WorldSkillStage.Started));
        Check(terminals.Count == 1 && terminals[0].Stage ==
            (raceCancel ? WorldSkillStage.Canceled : WorldSkillStage.Completed), "cancel and commit mutually exclusive");
        var lethal = strike with { Id = 50, Power = 1000, CastMs = 0, HpCost = 0, MpCost = 0 };
        Check(runtime.TryAuthorizeSkill(freshMonster, lethal) && runtime.TryAuthorizeSkill(fresh, strike) &&
            runtime.TryStartSkill(fresh, freshMonster, strike.Id, 2) &&
            runtime.TryStartSkill(freshMonster, fresh, lethal.Id, 1), "lethal skill and pending victim");
        Advance(25);
        var dead = runtime.ReadCombatant(fresh).Value;
        Check(dead.Health == 0 && dead.PendingSkill == null && dead.PeriodicSkills.Count == 0 &&
            !runtime.TryStartSkill(fresh, freshMonster, strike.Id, 3) &&
            !runtime.TryAuthorizeSkill(fresh, heal), "death cancels cast and denies new action");
        Advance(200);
        Equal(500, runtime.ReadCombatant(freshMonster).Value.Health, "dead caster cannot later hit");
        presence.Leave(world, owner.CharacterId, replacement);
        using (var db = CreateSecondaryDefinitionContext())
        {
            var row = db.Character.Single(c => c.CharacterId == owner.CharacterId);
            Equal(storedOwner.Hp, row.Hp, "no SQL health writes");
            Equal(storedOwner.Mp, row.Mp, "no SQL mana writes");
        }
        Pass("Foundation 38 bounded authorization, departure and death cancellation, generations and unchanged SQL HP/MP");
    }
}
#endif
