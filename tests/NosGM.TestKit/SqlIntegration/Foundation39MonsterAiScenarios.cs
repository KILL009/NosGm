#if NET11_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NosGm.DAL;
using NosGm.DAL.EF;
using NosGm.World.Runtime;

internal static partial class TradeSqlIntegration
{
    private static async Task CheckFoundation39MonsterAiAsync(RuntimePersistenceScope scope,
        WorldCharacterBootstrap storedOwner, WorldCharacterBootstrap storedOther, CancellationToken token)
    {
        var world = Guid.NewGuid();
        var clock = new NavigationClock();
        var presence = WorldMapPresence.For(scope);
        var owner = storedOwner with { MapX = 1, MapY = 1 };
        var other = storedOther with { MapX = 4, MapY = 1 };
        var lease = Guid.NewGuid();
        var otherLease = Guid.NewGuid();
        var monsterKey = new WorldCombatKey(WorldCombatKind.Monster, EntitySpawn);
        var policy = new WorldMonsterAiPolicy(100, 16, 5000, 3000, true);
        var profile = new WorldCombatProfile(40, 100, 7, 1, 200) { Mana = 2, MaxMana = 20 };
        var immune = new WorldCombatStats(1, 0, 0, 0, WorldDamageKind.Physical, WorldCombatImmunity.PhysicalDamage);
        var playerProfile = new WorldCombatProfile(500, 500, 1, 1, 200) { Stats = immune };
        var heal = new WorldCombatSkillDefinition(1, WorldSkillKind.Heal, 30, 1, 0, 500, 0, 0);
        var restore = new WorldCombatSkillDefinition(2, WorldSkillKind.RestoreMana, 10, 1, 0, 500, 0, 0);
        var physical = new WorldCombatSkillDefinition(3, WorldSkillKind.Damage, 100, 3, 100, 300, 0, 5);
        var arcane = new WorldCombatSkillDefinition(4, WorldSkillKind.Damage, 20, 3, 100, 300, 0, 5)
            { DamageKind = WorldDamageKind.Arcane };
        await using var runtime = await WorldMapEntityRuntime.OpenCoreAsync(scope, world, DefinitionKey, clock, false, token, true);
        Check(runtime != null && presence.TryEnter(world, lease, owner) && presence.TryEnter(world, otherLease, other),
            "private SQL map and two admitted owners");
        var feed = await runtime.SubscribeAsync(presence, world, lease, owner, token, true);
        var otherFeed = await runtime.SubscribeAsync(presence, world, otherLease, other, token, true);
        Check(feed != null && otherFeed != null, "authorized projections");
        Check(runtime.TryRegisterCombatant(new(WorldCombatKind.Player, owner.CharacterId), playerProfile, out var player), "first player");
        Check(runtime.TryRegisterCombatant(new(WorldCombatKind.Player, other.CharacterId), playerProfile, out var nearby), "nearby player");
        Check(runtime.TryRegisterCombatant(monsterKey, profile, out var monster), "current hostile monster");
        Check(runtime.TryAuthorizeSkill(monster, heal) && runtime.TryAuthorizeSkill(monster, restore) &&
            runtime.TryAuthorizeSkill(monster, physical) && runtime.TryAuthorizeSkill(monster, arcane), "host-approved generic skills");

        var events = new List<WorldSkillEvent>();
        var hits = new List<WorldCombatHit>();
        void Collect()
        {
            while (feed.TryRead(out var update))
                if (update.Combat != null)
                {
                    events.AddRange(update.Combat.SkillEvents);
                    hits.AddRange(update.Combat.Hits);
                }
            while (otherFeed.TryRead(out _)) { }
        }
        void Advance(int ms) { clock.Advance(ms); runtime.Tick(token); Collect(); }
        WorldCombatView Monster() => runtime.ReadCombatant(monster).Value;
        WorldMonsterAiView Ai() => runtime.ReadMonsterAi(monster).Value;

        runtime.Tick(token);
        Check(runtime.ReadMonsterAi(monster) == null && Monster().Health == 40 && hits.Count == 0,
            "off by default, no implicit aggression or recovery");
        Check(!runtime.TryEnableMonsterAi(player, policy) &&
            !runtime.TryEnableMonsterAi(monster, policy with { DecisionIntervalMs = 25 }) &&
            !runtime.TryEnableMonsterAi(monster, policy with { DetectionRange = 33 }) &&
            !runtime.TryEnableMonsterAi(monster, policy with { HealBelowBps = 10001 }), "invalid policy and player AI rejected");
        int enabled = 0;
        Parallel.For(0, 64, _ => { if (runtime.TryEnableMonsterAi(monster, policy)) Interlocked.Increment(ref enabled); });
        Equal(1, enabled, "one concurrent opt-in");
        Advance(100);
        Check(Ai().Mode == WorldMonsterAiMode.Idle && Monster().Health == 40 && Monster().Mana == 2,
            "no unauthorized action on nearby entities");
        Check(!runtime.TryAuthorizeMonsterAiTarget(monster, monster) &&
            !runtime.TrySelectCombatTarget(monster, nearby) && !runtime.ClearCombatTarget(monster) &&
            !runtime.TryStartSkill(monster, nearby, arcane.Id, 1), "AI cannot be bypassed by manual target or sequence entry");
        int authorized = 0;
        Parallel.For(0, 64, _ =>
        {
            if (runtime.TryAuthorizeMonsterAiTarget(monster, player)) Interlocked.Increment(ref authorized);
        });
        Equal(1, authorized, "exactly one concurrent target authorization");
        clock.Advance(100);
        Parallel.For(0, 64, _ => runtime.Tick(token));
        Collect();
        Check(Ai().Target == player && Ai().Mode == WorldMonsterAiMode.Healing &&
            Monster().PendingSkill?.SkillId == heal.Id && Monster().Health == 40, "health priority and deferred execution");
        Equal(1, events.Count(e => e.Caster == monster && e.Stage == WorldSkillStage.Started && e.SkillId == heal.Id),
            "same-timestamp concurrent AI decisions do not issue duplicate sequences");
        Advance(25);
        Equal(70, Monster().Health, "heal through ordinary skill commit");
        Advance(75);
        Check(Ai().Mode == WorldMonsterAiMode.RestoringMana && Monster().PendingSkill?.SkillId == restore.Id,
            "resource recovery before offensive actions");
        Advance(25);
        Equal(12, Monster().Mana, "mana recovered exactly");

        // Navigation has two decisions at normal speed to approach the only
        // authorized player. Wait bounded ticks for actual skill-range reach.
        bool began = false;
        for (int i = 0; i < 16 && !began; i++)
        {
            Advance(25);
            began = Monster().PendingSkill?.SkillId == arcane.Id;
        }
        Check(began && Ai().Target == player && Monster().PendingSkill?.Target == player,
            "pathfinder approaches authorized target and chooses useful typed skill, not stronger immune damage");
        var pending = Monster().PendingSkill.Value;
        Check(runtime.TryAuthorizeMonsterAiTarget(monster, nearby) && Ai().Target == player,
            "new authorization cannot immediately retarget a live pending cast");
        Check(runtime.TryRevokeMonsterAiTarget(monster, player) && !runtime.TryRevokeMonsterAiTarget(monster, player),
            "explicit exact target revocation");
        Check(Monster().PendingSkill == null && Monster().Mana == 12 &&
            runtime.ReadCombatant(player).Value.Health == 500, "revoked pending offense canceled without cost");
        Collect();
        Equal(1, events.Count(e => e.Caster == monster && e.Sequence == pending.Sequence && e.Stage == WorldSkillStage.Canceled),
            "one cancellation event");

        bool completed = false;
        for (int i = 0; i < 24 && !completed; i++)
        {
            Advance(25);
            completed = hits.Any(h => h.Attacker == monster && h.Target == nearby && h.SkillId == arcane.Id);
        }
        Check(completed && runtime.ReadCombatant(nearby).Value.Health == 480 && Monster().Mana == 7 &&
            runtime.ReadCombatant(player).Value.Health == 500, "one authorized arcane hit, exact MP and unaffected revoked target");
        Check(runtime.TryAuthorizeMonsterAiTarget(monster, player), "reauthorize exact living player");
        Advance(25);
        Check(Ai().Target == nearby && hits.All(h => h.Target != player), "sticky valid target");
        Check(!hits.Any(h => h.Attacker == monster && h.SkillId == physical.Id),
            "no skill chosen against typed immunity");
        long last = events.Where(e => e.Caster == monster).Max(e => e.Sequence);
        Check(runtime.TryDisableMonsterAi(monster) && runtime.ReadMonsterAi(monster) == null &&
            !runtime.TryStartSkill(monster, nearby, arcane.Id, last), "disable clears target but cannot reset replay ledger");
        Advance(300);
        Check(runtime.TryStartSkill(monster, nearby, arcane.Id, last + 1) &&
            !runtime.TryEnableMonsterAi(monster, policy), "cannot activate AI with an outstanding manual cast");
        Check(runtime.TryCancelSkill(monster, last + 1), "manual cancel after disable");
        Pass("Foundation 39 opt-in authority, 64-way concurrency, defensive priority, real Pathfinder reach, immunity, revoke and replay");

        Check(runtime.DespawnMonster(EntitySpawn) && runtime.RespawnMonster(EntitySpawn), "replace monster lifetime");
        var freshProfile = profile with { Health = 100, Mana = 20, Range = 4 };
        Check(runtime.TryRegisterCombatant(monsterKey, freshProfile, out var fresh) && fresh != monster &&
            runtime.ReadMonsterAi(fresh) == null &&
            !runtime.TryEnableMonsterAi(monster, policy), "AI and skills do not survive respawn");
        Check(runtime.TryUpdateCombatStats(nearby, immune with { Immunities = WorldCombatImmunity.None }), "target accepts basic damage");
        Check(runtime.TryEnableMonsterAi(fresh, policy with { AllowBasicAttack = false }) &&
            runtime.TryAuthorizeMonsterAiTarget(fresh, player) && runtime.TryAuthorizeMonsterAiTarget(fresh, nearby),
            "skill-only policy with two authorized targets");
        Advance(100);
        Check(runtime.ReadMonsterAi(fresh).Value.Target == nearby, "nearest authorized target selected");
        Equal(480, runtime.ReadCombatant(nearby).Value.Health, "basic fallback disabled");
        Check(runtime.TryDisableMonsterAi(fresh) && runtime.TryEnableMonsterAi(fresh, policy) &&
            runtime.TryAuthorizeMonsterAiTarget(fresh, nearby), "explicit basic fallback");
        Advance(100);
        Equal(473, runtime.ReadCombatant(nearby).Value.Health, "one normal basic hit");
        Check(runtime.TryAuthorizeMonsterAiTarget(fresh, player), "alternate authorized opponent");
        presence.Leave(world, other.CharacterId, otherLease);
        Advance(100);
        Check(runtime.ReadCombatant(nearby) == null && runtime.ReadMonsterAi(fresh).Value.Target == player &&
            runtime.ReadMonsterAi(fresh).Value.AuthorizedTargets == 1, "departed exact target pruned, valid alternative selected");
        var replacement = Guid.NewGuid();
        Check(presence.TryEnter(world, replacement, other), "new lease");
        var replacementFeed = await runtime.SubscribeAsync(presence, world, replacement, other, token, true);
        Check(replacementFeed != null, "new subscription");
        Check(runtime.TryRegisterCombatant(nearby.Key, playerProfile, out var newNearby) && newNearby != nearby,
            "new character generation");
        Check(runtime.TryRevokeMonsterAiTarget(fresh, player), "remove last authorized target");
        Advance(500);
        Check(runtime.ReadMonsterAi(fresh).Value.Mode == WorldMonsterAiMode.Idle &&
            runtime.ReadMonsterAi(fresh).Value.AuthorizedTargets == 0 &&
            runtime.ReadCombatant(newNearby).Value.Health == 500 &&
            !runtime.TryAuthorizeMonsterAiTarget(fresh, nearby), "no retarget of replacement without fresh authorization");
        Check(runtime.TryAuthorizeMonsterAiTarget(fresh, newNearby), "fresh exact generation may be explicitly authorized");
        presence.Leave(world, owner.CharacterId, lease);
        presence.Leave(world, other.CharacterId, replacement);
        Pass("Foundation 39 basic fallback policy, exact death/respawn/leave, target lifecycle and replacement denial");

        await CheckFoundation39RecoveryWithoutTargetAsync(scope, storedOwner, storedOther, token);
        await CheckFoundation39AiBudgetAsync(scope, storedOwner with { MapX = 1, MapY = 1 }, token);
    }

    private static async Task CheckFoundation39RecoveryWithoutTargetAsync(RuntimePersistenceScope scope,
        WorldCharacterBootstrap storedOwner, WorldCharacterBootstrap storedOther, CancellationToken token)
    {
        var world = Guid.NewGuid();
        var clock = new NavigationClock();
        var presence = WorldMapPresence.For(scope);
        var owner = storedOwner with { MapX = 1, MapY = 1 };
        var other = storedOther with { MapX = 4, MapY = 1 };
        var lease = Guid.NewGuid();
        var otherLease = Guid.NewGuid();
        await using var runtime = await WorldMapEntityRuntime.OpenCoreAsync(scope, world, DefinitionKey, clock, false, token, true);
        Check(runtime != null && presence.TryEnter(world, lease, owner) && presence.TryEnter(world, otherLease, other),
            "recovery map and two owners");
        var feed = await runtime.SubscribeAsync(presence, world, lease, owner, token, true);
        var otherFeed = await runtime.SubscribeAsync(presence, world, otherLease, other, token, true);
        Check(feed != null && otherFeed != null, "recovery projections");
        var targetProfile = new WorldCombatProfile(500, 500, 1, 1, 200);
        Check(runtime.TryRegisterCombatant(new(WorldCombatKind.Player, owner.CharacterId), targetProfile, out _),
            "recovery observer");
        Check(runtime.TryRegisterCombatant(new(WorldCombatKind.Player, other.CharacterId), targetProfile, out var target),
            "recovery target");
        Check(runtime.TryRegisterCombatant(new(WorldCombatKind.Monster, EntitySpawn),
            new(40, 100, 7, 1, 200), out var monster), "recovery monster");
        var regeneration = new WorldCombatSkillDefinition(1, WorldSkillKind.Heal, 10, 1, 0, 60000, 0, 0)
            { PulseCount = 3, PulseIntervalMs = 200 };
        Check(runtime.TryAuthorizeSkill(monster, regeneration) &&
            runtime.TryEnableMonsterAi(monster, new(100, 16, 5000, 0, false)) &&
            runtime.TryAuthorizeMonsterAiTarget(monster, target), "recovery AI");

        var events = new List<WorldSkillEvent>();
        void Advance(int ms)
        {
            clock.Advance(ms);
            runtime.Tick(token);
            while (feed.TryRead(out var update))
                if (update.Combat != null) events.AddRange(update.Combat.SkillEvents);
            while (otherFeed.TryRead(out _)) { }
        }

        runtime.Tick(token);
        Advance(25);
        Check(events.Any(e => e.Caster == monster && e.Stage == WorldSkillStage.Completed), "periodic heal committed");
        presence.Leave(world, other.CharacterId, otherLease);
        Advance(100);
        for (int i = 0; i < 3; i++) Advance(200);
        Equal(3, events.Count(e => e.Caster == monster && e.Stage == WorldSkillStage.Pulse), "exact recovery pulse count");
        Equal(70, runtime.ReadCombatant(monster).Value.Health, "all recovery pulses survive losing the only target");
        Check(!events.Any(e => e.Caster == monster && e.Stage == WorldSkillStage.Canceled) &&
            runtime.ReadMonsterAi(monster).Value.Mode == WorldMonsterAiMode.Idle, "idle AI keeps its recovery");
        presence.Leave(world, owner.CharacterId, lease);
        Pass("Foundation 39 periodic recovery survives losing every usable target");
    }

    private static async Task CheckFoundation39AiBudgetAsync(RuntimePersistenceScope scope, WorldCharacterBootstrap owner,
        CancellationToken token)
    {
        const int extra = 260, first = 25700;
        using (var db = CreateSecondaryDefinitionContext())
        {
            db.MapMonster.AddRange(Enumerable.Range(first, extra).Select(id => new MapMonster
            {
                MapMonsterId = id, MapId = DefinitionKey, MonsterVNum = EntityDefinition,
                MapX = 5, MapY = 1, IsMoving = true
            }));
            db.SaveChanges();
        }
        try
        {
            var world = Guid.NewGuid();
            var clock = new NavigationClock();
            var presence = WorldMapPresence.For(scope);
            await using var runtime = await WorldMapEntityRuntime.OpenCoreAsync(scope, world, DefinitionKey, clock, false, token, true);
            Check(runtime != null, "private SQL swarm runtime");
            var lease = Guid.NewGuid();
            Check(presence.TryEnter(world, lease, owner), "target lease");
            var feed = await runtime.SubscribeAsync(presence, world, lease, owner, token, true);
            Check(feed != null, "combat feed");
            Check(runtime.TryRegisterCombatant(new(WorldCombatKind.Player, owner.CharacterId),
                new(10000, 10000, 1, 1, 5000), out var target), "swarm target profile");
            var policy = new WorldMonsterAiPolicy(1000, 16, 0, 0, true);
            var skill = new WorldCombatSkillDefinition(1, WorldSkillKind.Damage, 1, 16, 0, 5000, 0, 0);
            int skillActors = 0, index = 0;
            foreach (int id in Enumerable.Range(first, extra).Prepend(EntitySpawn))
            {
                Check(runtime.TryRegisterCombatant(new(WorldCombatKind.Monster, id),
                    new(100, 100, 1, 16, 5000), out var actor), "SQL-loaded hostile actor");
                if (index++ % 2 == 0)
                {
                    Check(runtime.TryAuthorizeSkill(actor, skill), "generic swarm skill");
                    skillActors++;
                }
                Check(runtime.TryEnableMonsterAi(actor, policy) &&
                    runtime.TryAuthorizeMonsterAiTarget(actor, target), "authorized swarm actor");
                while (feed.TryRead(out _)) { }
            }

            var hits = new List<WorldCombatHit>();
            int decisions = 0, casts = 0, targetChecks = 0, skillChecks = 0;
            double maxMs = 0, totalMs = 0;
            for (int tick = 0; tick < 7; tick++)
            {
                if (tick != 0) clock.Advance(25);
                long begin = Stopwatch.GetTimestamp();
                runtime.Tick(token);
                double elapsed = Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
                maxMs = Math.Max(maxMs, elapsed);
                totalMs += elapsed;
                var metrics = runtime.ReadMonsterAiMetrics();
                Check(metrics.Decisions <= WorldMapEntityRuntime.MaxMonsterAiDecisionsPerTick &&
                    metrics.TargetChecks <= metrics.Decisions * WorldMapEntityRuntime.MaxMonsterAiTargets &&
                    metrics.SkillChecks <= metrics.Decisions * WorldMapEntityRuntime.MaxSkillsPerCombatant,
                    "bounded decisions and catalog/target evaluations");
                if (tick == 0) Equal(64, metrics.Decisions, "hard first-tick AI decision cap");
                decisions += metrics.Decisions;
                casts += metrics.CastsStarted;
                targetChecks += metrics.TargetChecks;
                skillChecks += metrics.SkillChecks;
                while (feed.TryRead(out var update))
                    if (update.Combat?.Change == WorldCombatChange.Hits) hits.AddRange(update.Combat.Hits);
            }
            Equal(261, decisions, "every actor receives one decision without starvation or repeated evaluation");
            Equal(261, targetChecks, "bounded exact target checks");
            Equal(skillActors, skillChecks, "each enrolled skill inspected once");
            Equal(skillActors, casts, "one cast per skill-enabled actor");
            Equal(261, hits.Count, "one hit per actor from skill or basic");
            Equal(261, hits.Select(h => h.Attacker).Distinct().Count(), "no duplicate actors");
            Equal(10000 - 261, runtime.ReadCombatant(target).Value.Health, "exact health conservation across AI budget");
            Console.WriteLine($"[INFO] Foundation 39 private 261-actor AI: decisions={decisions}, targetChecks={targetChecks}, skillChecks={skillChecks}, casts={casts}, totalTickMs={totalMs:F3}, maxTickMs={maxMs:F3}");
            presence.Leave(world, owner.CharacterId, lease);
            Pass("Foundation 39 261 SQL-backed AI actors, 64-decision cap, fair scheduling and one hit per generation");
        }
        finally
        {
            using var db = CreateSecondaryDefinitionContext();
            db.MapMonster.RemoveRange(db.MapMonster.Where(m => m.MapMonsterId >= first && m.MapMonsterId < first + extra &&
                m.MonsterVNum == EntityDefinition));
            db.SaveChanges();
        }
    }
}
#endif
