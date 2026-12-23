#if NET11_0_OR_GREATER
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NosGm.DAL;
using NosGm.World.Runtime;

internal static partial class TradeSqlIntegration
{
    private static async Task CheckFoundation37CombatStatsAsync(RuntimePersistenceScope scope,
        WorldCharacterBootstrap storedOwner, WorldCharacterBootstrap storedOther, CancellationToken token)
    {
        var physical = new WorldCombatStats(100, 0, 0, 0, WorldDamageKind.Physical, WorldCombatImmunity.None);
        var arcane = physical with { DamageKind = WorldDamageKind.Arcane };
        var defense = physical with { FlatDefense = 20, PhysicalResistanceBps = 2500, ArcaneResistanceBps = -5000 };
        Equal((60, WorldCombatHitOutcome.Damage), WorldCombatRules.ResolveDamage(physical, defense, 1000),
            "flat defense then physical mitigation");
        Equal((120, WorldCombatHitOutcome.Damage), WorldCombatRules.ResolveDamage(arcane, defense, 1000),
            "typed arcane vulnerability");
        Equal((0, WorldCombatHitOutcome.Mitigated), WorldCombatRules.ResolveDamage(physical,
            defense with { PhysicalResistanceBps = 10000 }, 1000), "full resistance");
        Equal((0, WorldCombatHitOutcome.Immune), WorldCombatRules.ResolveDamage(physical,
            defense with { Immunities = WorldCombatImmunity.PhysicalDamage }, 1000), "typed immunity");
        Equal((120, WorldCombatHitOutcome.Damage), WorldCombatRules.ResolveDamage(arcane,
            defense with { Immunities = WorldCombatImmunity.PhysicalDamage }, 1000), "other type remains vulnerable");
        Equal((0, WorldCombatHitOutcome.Mitigated), WorldCombatRules.ResolveDamage(physical,
            defense with { FlatDefense = int.MaxValue }, 1000), "defense cannot heal");
        Equal((int.MaxValue, WorldCombatHitOutcome.Damage), WorldCombatRules.ResolveDamage(
            physical with { AttackPower = int.MaxValue }, defense with { FlatDefense = 0, PhysicalResistanceBps = -10000 },
            int.MaxValue), "wide arithmetic and overkill clamp");
        Check(!new WorldCombatEffect(1, WorldCombatEffectKind.FlatDefense, int.MinValue, 100).IsValid &&
            !new WorldCombatEffect(1, (WorldCombatEffectKind)99, 1, 100).IsValid &&
            !new WorldCombatEffect(1, WorldCombatEffectKind.AttackPower, 1, 24).IsValid &&
            !(physical with { Immunities = (WorldCombatImmunity)128 }).IsValidBase &&
            !(physical with { PhysicalResistanceBps = 10001 }).IsValidBase, "invalid definitions fail closed");
        Pass("Foundation 37 integer damage, typed resistance, vulnerability, immunity and overflow bounds");

        var world = Guid.NewGuid();
        var clock = new NavigationClock();
        var presence = WorldMapPresence.For(scope);
        var owner = storedOwner with { MapX = 1, MapY = 1 };
        var other = storedOther with { MapX = 0, MapY = 1 };
        var lease = Guid.NewGuid();
        var otherLease = Guid.NewGuid();
        var playerKey = new WorldCombatKey(WorldCombatKind.Player, owner.CharacterId);
        var monsterKey = new WorldCombatKey(WorldCombatKind.Monster, EntitySpawn);
        var playerProfile = new WorldCombatProfile(100, 100, 100, 4, 100) { Stats = arcane };
        var monsterStats = new WorldCombatStats(10, 20, 0, 2500, WorldDamageKind.Physical, WorldCombatImmunity.None);
        var monsterProfile = new WorldCombatProfile(1000, 1000, 10, 4, 100) { Stats = monsterStats };
        await using var runtime = await WorldMapEntityRuntime.OpenCoreAsync(scope, world, DefinitionKey, clock, false, token, true);
        Check(runtime != null && presence.TryEnter(world, lease, owner), "isolated SQL map and owner");
        var feed = await runtime.SubscribeAsync(presence, world, lease, owner, token, true);
        Check(feed != null, "combat subscriber");
        Check(!runtime.TryRegisterCombatant(playerKey, playerProfile with { Stats = arcane with { AttackPower = 99 } },
            out _), "contradictory profile rejected");
        Check(runtime.TryRegisterCombatant(playerKey, playerProfile, out var player), "authorized player stats");
        Check(runtime.TryRegisterCombatant(monsterKey, monsterProfile, out var monster), "authorized monster stats");
        Check(runtime.TrySelectCombatTarget(player, monster), "authorized in-range target");

        WorldCombatHit OneHit()
        {
            var hits = new System.Collections.Generic.List<WorldCombatHit>();
            while (feed.TryRead(out var update))
                if (update.Combat?.Change == WorldCombatChange.Hits) hits.AddRange(update.Combat.Hits);
            return hits.Single();
        }

        void NoHits()
        {
            while (feed.TryRead(out var update))
                Check(update.Combat?.Change != WorldCombatChange.Hits, "no unpaced or blocked hit");
        }

        runtime.Tick(token);
        var initialHit = OneHit();
        Check(initialHit.Damage == 60 && initialHit.RemainingHealth == 940 &&
            initialHit.DamageKind == WorldDamageKind.Arcane && initialHit.Outcome == WorldCombatHitOutcome.Damage,
            "authorized typed damage on runtime tick");

        var power = new WorldCombatEffect(1, WorldCombatEffectKind.AttackPower, 40, 300);
        Check(runtime.TryApplyCombatEffect(player, power), "positive power buff");
        Check(runtime.TryApplyCombatEffect(monster, new(2, WorldCombatEffectKind.FlatDefense, -10, 300)),
            "negative defense debuff");
        Check(runtime.TryApplyCombatEffect(monster, new(3, WorldCombatEffectKind.ArcaneResistance, 2500, 300)),
            "resistance buff");
        var oldSnapshot = runtime.ReadCombatant(player).Value;
        Check(oldSnapshot.Stats.AttackPower == 140 && oldSnapshot.Effects.Count == 1, "effective stats and detached effect view");
        Check(presence.TryEnter(world, otherLease, other), "late observer");
        var lateFeed = await runtime.SubscribeAsync(presence, world, otherLease, other, token, true);
        Check(lateFeed != null, "late combat subscription");
        _ = await lateFeed.ReadAsync(token);
        _ = await lateFeed.ReadAsync(token);
        var snapshot = (await lateFeed.ReadAsync(token)).Combat;
        Check(snapshot.Change == WorldCombatChange.Initial &&
            snapshot.Combatants.Single(c => c.Handle == player).Effects.Single() == power,
            "late combat view contains active effects without owner lease");
        presence.Leave(world, other.CharacterId, otherLease);

        clock.Advance(100);
        Check(!runtime.TryApplyCombatEffect(player, power with { Amount = 999, DurationMs = 600 }),
            "duplicate cannot replace or extend an active effect");
        runtime.Tick(token);
        Equal(65, OneHit().Damage, "stacked modifiers before integer damage");
        Equal(875, runtime.ReadCombatant(monster).Value.Health, "exact stack damage");

        clock.Advance(100);
        Check(runtime.TryApplyCombatEffect(monster, new(4, WorldCombatEffectKind.ArcaneImmunity, 1, 100)),
            "temporary damage immunity");
        runtime.Tick(token);
        var immune = OneHit();
        Check(immune.Damage == 0 && immune.Outcome == WorldCombatHitOutcome.Immune &&
            immune.RemainingHealth == 875, "immunity hit is zero and reported");
        clock.Advance(25);
        Check(runtime.TryRemoveCombatEffect(monster, 4), "explicit dispel");
        runtime.Tick(token);
        NoHits(); // Immune hit paid cooldown; removing immunity cannot accelerate.
        clock.Advance(75);
        runtime.Tick(token);
        Equal(60, OneHit().Damage, "expiry at exact boundary restores base stats");
        Check(runtime.ReadCombatant(player).Value.Effects.Count == 0 &&
            oldSnapshot.Effects.Single() == power && oldSnapshot.Stats.AttackPower == 140, "immutable earlier view");
        Equal(815, runtime.ReadCombatant(monster).Value.Health, "health conservation");

        Check(runtime.TryApplyCombatEffect(player, new(5, WorldCombatEffectKind.BlockAttack, 1, 200)),
            "generic attack control");
        Check(runtime.ReadCombatant(player).Value.AttackBlocked, "control published");
        clock.Advance(100);
        runtime.Tick(token);
        NoHits();
        clock.Advance(100);
        runtime.Tick(token);
        Equal(60, OneHit().Damage, "control expires at boundary");
        Check(!runtime.ReadCombatant(player).Value.AttackBlocked, "control cleared");
        Equal(755, runtime.ReadCombatant(monster).Value.Health, "blocked attack did not apply damage");

        Check(runtime.TryApplyCombatEffect(player, new(6, WorldCombatEffectKind.DebuffImmunity, 1, 200)),
            "temporary harmful effect immunity");
        Check(!runtime.TryApplyCombatEffect(player, new(7, WorldCombatEffectKind.AttackPower, -30, 200)) &&
            !runtime.TryApplyCombatEffect(player, new(8, WorldCombatEffectKind.BlockAttack, 1, 200)),
            "debuff immunity denies both hostile modifiers");
        Check(runtime.TryApplyCombatEffect(player, new(9, WorldCombatEffectKind.AttackPower, 10, 200)),
            "beneficial effect still allowed");
        Check(runtime.TryRemoveCombatEffect(player, 6) && runtime.TryRemoveCombatEffect(player, 9),
            "explicit removal");
        Check(runtime.TryUpdateCombatStats(player, arcane with { Immunities = WorldCombatImmunity.Control }),
            "authorized base refresh");
        Check(!runtime.TryApplyCombatEffect(player, new(8, WorldCombatEffectKind.BlockAttack, 1, 200)) &&
            runtime.TryApplyCombatEffect(player, new(7, WorldCombatEffectKind.AttackPower, -30, 200)),
            "control immunity does not block unrelated debuffs");
        Check(runtime.TryUpdateCombatStats(player, arcane with { Immunities = WorldCombatImmunity.Debuff }) &&
            runtime.ReadCombatant(player).Value.Stats.AttackPower == 70, "new immunity blocks new effects, not existing debuffs");
        Check(runtime.TryRemoveCombatEffect(player, 7) && runtime.TryUpdateCombatStats(player, arcane), "clean base");
        Check(runtime.TryUpdateCombatStats(monster, monsterStats) &&
            runtime.ReadCombatant(monster).Value.Health == 755, "base refresh cannot heal");
        Check(runtime.ClearCombatTarget(player), "pause attacks during concurrent effect tests");
        NoHits();
        Pass("Foundation 37 server stats, effect stacking, exact expiry, immunity, dispel and cooldown conservation");

        int accepted = 0;
        var duplicate = new WorldCombatEffect(100, WorldCombatEffectKind.AttackPower, 25, 500);
        Parallel.For(0, 64, _ =>
        {
            if (runtime.TryApplyCombatEffect(player, duplicate)) Interlocked.Increment(ref accepted);
        });
        Equal(1, accepted, "64 concurrent duplicate applications exactly one");
        Equal(125, runtime.ReadCombatant(player).Value.Stats.AttackPower, "no duplicated power");
        int removed = 0;
        Parallel.For(0, 64, _ =>
        {
            if (runtime.TryRemoveCombatEffect(player, duplicate.Id)) Interlocked.Increment(ref removed);
        });
        Equal(1, removed, "64 concurrent dispels exactly one");

        int slots = 0;
        Parallel.For(0, 64, i =>
        {
            if (runtime.TryApplyCombatEffect(player, new(1000 + i, WorldCombatEffectKind.AttackPower, 1, 500)))
                Interlocked.Increment(ref slots);
        });
        Equal(WorldMapEntityRuntime.MaxEffectsPerCombatant, slots, "bounded concurrent distinct effects");
        var capped = runtime.ReadCombatant(player).Value;
        Equal(116, capped.Stats.AttackPower, "exact capped aggregate");
        Equal(16, capped.Effects.Select(e => e.Id).Distinct().Count(), "no duplicate effect identities");
        Check(!runtime.TryApplyCombatEffect(player, new(9999, WorldCombatEffectKind.AttackPower, 1, 500)),
            "capacity rejects next effect without eviction");
        NoHits();
        clock.Advance(500);
        Parallel.For(0, 64, _ =>
        {
            var view = runtime.ReadCombatant(player).Value;
            Check(view.Effects.Count == 0 && view.Stats.AttackPower == 100, "concurrent reads observe exact expiry");
        });
        int expiryUpdates = 0;
        while (feed.TryRead(out var update))
            if (update.Combat?.Change == WorldCombatChange.Upsert &&
                update.Combat.Combatants.Any(c => c.Handle == player && c.Effects.Count == 0))
                expiryUpdates++;
        Equal(1, expiryUpdates, "only one expiration publication");

        Check(runtime.TrySelectCombatTarget(player, monster), "resume authorized combat");
        Parallel.Invoke(
            () => runtime.Tick(token),
            () => Check(runtime.TryUpdateCombatStats(player, arcane with { AttackPower = 200 }), "concurrent stat refresh"));
        Parallel.For(0, 64, _ => runtime.Tick(token));
        var atomic = OneHit();
        Check(atomic.Damage == 60 || atomic.Damage == 135, "one complete before-or-after stat snapshot");
        Equal(755 - atomic.Damage, runtime.ReadCombatant(monster).Value.Health, "one committed attack at same timestamp");
        Pass("Foundation 37 64-way concurrent apply, dispel, cap, expiry, stat update and exactly-once tick");

        // Effect mutation races departure on the same membership lock. It may
        // win before removal, but cannot survive or affect a replacement lease.
        Parallel.Invoke(
            () => presence.Leave(world, owner.CharacterId, lease),
            () => runtime.TryApplyCombatEffect(player, duplicate));
        Check(runtime.ReadCombatant(player) == null &&
            !runtime.TryApplyCombatEffect(player, duplicate) &&
            !runtime.TryUpdateCombatStats(player, arcane) &&
            !runtime.TryRemoveCombatEffect(player, duplicate.Id), "departed handle rejects all mutation");
        var replacement = Guid.NewGuid();
        Check(presence.TryEnter(world, replacement, owner), "fresh owner lease");
        var replacementFeed = await runtime.SubscribeAsync(presence, world, replacement, owner, token, true);
        Check(replacementFeed != null && runtime.TryRegisterCombatant(playerKey, playerProfile, out _), "fresh lifetime");
        // Capture generation through the authoritative upsert.
        WorldCombatHandle fresh = default;
        while (replacementFeed.TryRead(out var update))
            if (update.Combat?.Change == WorldCombatChange.Upsert)
                foreach (var view in update.Combat.Combatants)
                    if (view.Handle.Key == playerKey) fresh = view.Handle;
        Check(fresh != default && fresh != player && runtime.ReadCombatant(fresh).Value.Effects.Count == 0 &&
            runtime.ReadCombatant(fresh).Value.Stats == arcane, "new generation does not inherit effects or stats");
        Check(runtime.TryApplyCombatEffect(fresh, duplicate), "fresh player effect");
        Check(runtime.TryUpdateCombatStats(monster, monsterStats with { AttackPower = 1000 }) &&
            runtime.TrySelectCombatTarget(monster, fresh), "host lethal attack");
        clock.Advance(100);
        runtime.Tick(token);
        var defeated = runtime.ReadCombatant(fresh).Value;
        Check(defeated.Health == 0 && defeated.Effects.Count == 0 &&
            !runtime.TryApplyCombatEffect(fresh, duplicate) && !runtime.TryUpdateCombatStats(fresh, arcane),
            "death clears effects and refuses mutation");
        Check(runtime.TryApplyCombatEffect(monster, duplicate) && runtime.DespawnMonster(EntitySpawn) &&
            runtime.RespawnMonster(EntitySpawn), "monster lifetime replacement");
        Check(runtime.TryRegisterCombatant(monsterKey, monsterProfile, out var freshMonster) &&
            freshMonster != monster && runtime.ReadCombatant(freshMonster).Value.Effects.Count == 0 &&
            !runtime.TryApplyCombatEffect(monster, duplicate), "respawn has fresh base profile and no stale effects");
        presence.Leave(world, owner.CharacterId, replacement);
        using (var db = CreateSecondaryDefinitionContext())
            Equal(storedOwner.Hp, db.Character.Single(c => c.CharacterId == owner.CharacterId).Hp,
                "transient combat never writes SQL health");
        Pass("Foundation 37 departure race, generation isolation, death, respawn and unchanged SQL health");
    }
}
#endif
