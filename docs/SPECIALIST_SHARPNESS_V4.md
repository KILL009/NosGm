# Specialist & Skill System 4.0 — Dragon Knight

Scope: based on merged #298 (6586b67f5834). No changes to SP12 handlers, SQL schema, production data or paused #292.

## Evidence from supplied client DAT, SQL and English translations

- Skill 1721 Lunge +5, 1722 Long Lunge +20, 1724 Lance Dash +30, 1725 Holy Whirlwind +50, 1726 Lance Throw +40, 1727 Triple Lunge +60: type 120/21; all direct rows have zero second/third values and no level flags.
- Card 1462 Sharp Lance: 120/22 FirstData=250, zero other parameters, duration 150 tenths of a second; the client text says 250 points are lost. The original files do not establish activation thresholds. The provisional 300-point activation/cap policy is informed by the community rotation report (https://www.nostar.fr/es/forum/1494740184925995211). Consumption occurs when the buff is successfully admitted; timing, overflow, gain on cast rather than successful hit, and stage transitions need live verification. No claim of complete retail parity. Polished Lance (1460) and Pointed Lance (1461) are not automatically granted.
- Type 118/21: skills 1722, 1724, 1727 and 1731 have base modifiers 15%, 15%, 25%, 50%. Card 1470 is Pierced Armour; 1471 is Fully Pierced Armour. Apply the evidenced base modifier once per impact before mitigation, for either card. The additional fully-pierced multiplier is unknown; do not stack or invent it. The 118/11 and 118/12 marker rows remain visible in diagnostics.
- Type 118/52: direct Lunge row FirstData=1462, SecondData=1472 (Serious Wound). Translation specifies that an attack while the condition is active applies the target effect. Use the existing normal buff admission, not a forced debuff, and only on a resolved positive-damage hit (not miss/immunity), same live target and active Dragon Knight. Atomic per-hit gate; immediate application avoids reusable timer cancellation. Other 118/52 shapes remain pending.
- For exact already-consumed critical/damage and resource rows, classify at dispatch by actual row and caster, rather than suppressing all type 118 or 120 warnings. Startup type-level audit still conservatively reports incomplete families.

## Lifecycle and validation

Independent per-character weakly keyed counter, serialized gain/activation/debit, reset on UseSp/Morph changes. Normal accepted targeted and self-area cast entry points award once, outside target loops. No client gauge packet was guessed. No global cast pipeline redesign; direct scripted or alternative paths and buff cleanup on rapid re-equip need live verification. Ordinary legacy admission/cooldown semantics are preserved. The Sharp Lance buff is added through the standard server buff path and the debit is conditional on successful admission.

TestKit reuses the production counter/rules and tests six gain rows, duplicate rows, wrong IDs, resource cap, buff rejection, threshold/debit, 1,000 concurrent gain attempts, reset, conditional critical/damage/wound row matching and arithmetic limits. Existing tests remain. These tests do not prove live packet or combat behavior; await CI.

## Live console audit

- 41/32 on Card 6 Rage: translation indicates attack time decreases; decoded magnitude 4. Unit and precise application point not established; leave missing-handler diagnostic.
- 62/11 on Card 1473 Draconium Shield: translation indicates no HP consumption. Duration 20 tenths of a second. Cannot infer that it blocks all incoming damage, or which consumption paths it affects. Leave pending; do not grant generic invulnerability.
- Blaze Hound VNum 1045: screenshot had HitMode=1, Damage=0. In current DamageHelper there are two explicit assignments of HitMode=1: recent PvP revive and GodMode (including owner of a mate). This is a hypothesis, not proven root cause. Set NOSGM_SP_TRACE=1 before starting World to enable [SP_ZERO_DAMAGE] reason logs (rate limited, 5 seconds) for this monster, and [SP_SHARPNESS] progress. No damage bypass or GodMode override.
- NosMall configuration and unauthenticated TCP connect/disconnect are outside this PR.

Keep PR draft until CI and live checks. Do not import the supplied SQL; no raw exports are included.

## CI and cast lifecycle follow-up

- Qualify the Blaze Hound logger and runtime type references from the global namespace. Master Library explicitly references the same Grpc.Core.Api 2.80.0 already used by Cluster.Contracts, because ConfigurationServiceClient directly uses RpcException.
- Pet contracts compile through the existing legacy solution build graph with MSBuild 17 and .NET 9 SDK imports; global.json remains .NET 10. Restore PackageReference and packages.config dependencies with MSBuild and retain the tracked Directory.Build props/targets. The separate static pet contract check remains enabled.
- Capture one generation-bound ticket at TargetHit entry and consume it at the existing accepted cast sites. Morph and UseSp transitions mutate identity and invalidate pending tickets under the same per-character lock. Component integration tests exercise the production ticket and counter across concurrent impacts, distinct casts, and rapid transitions. This is not network packet deduplication across independently admitted requests, nor a real World/client replay. Existing buff cleanup and official threshold/overflow uncertainties remain pending.

## LocalDB and legacy restore follow-up

- Infrastructure-only adaptation from #294 (cb989602) and #292 (a95850eb). Their ordinary SQL integration jobs succeeded, although their wider experimental/soak workflows did not all pass. Neither branch is merged here.
- Legacy build inherits NosGmLegacyBuild=true during NuGet graph discovery, checks the eight bridge projects resolve to net481, fails on NETSDK1045 or graph-discovery errors, and performs the authoritative restore with the build platform. Modern .NET 10 jobs remain unchanged.
- The existing ordinary SQL run/verify/cleanup harness uses the same compiled World DLLs on a fresh hosted Windows runner. Private instance registration, semantic command errors, sector geometry, bounded SQL readiness retries, connection-string isolation and cleanup are checked. Private engine logs and matching application events are uploaded on failure. No workload retries, shared instances, production credentials, global registry edits or economic changes. The original C# scenarios and migration list are unchanged; no experimental soak or schema changes from #292/#294 are imported. Startup behavior remains runner-dependent until CI completes.

## Specialist & Skill System 5.0: live armour diagnosis

User's Spanish-client evidence confirms Sharp Lance and Serious Wound visible, 420 periodic damage displayed, and armour debuffs not observed on monster 1045. SQL exports were reopened: BCard 24946 skill 1726 type 25/11, FirstData 50, SecondData 1470; BCard 24957 skill 1729 type 25/11, FirstData 100, SecondData 1471. Both direct CastType=0, no scaling or third data. Card 1470/1471 are negative levels 4/5, duration 100 tenths; rows 30235/30236 are 118/11 and 118/12 markers. Skill export confirms target type 0, morph 45, cooldown 180/300 tenths. Raw DAT files were not recoverable in this session; do not claim independent DAT verification.

Concrete omission: MapMonster filters type Buff out of direct skill BCard dispatch and unlike the player-target route never dispatches the remaining direct skill Buff rows. Restore only the two audited direct rows after positive damage to a surviving monster. Use the same normal registered AddBuffHandler; no forced buffs, no new probability or immunity policy, no invented packet. Hit context identity and per-impact gate prevent duplicate rolls. Existing bf_e broadcast is retained. NOSGM_SP_TRACE=1 emits SP_ARMOUR_ROUTE, SP_ARMOUR_HANDLER, SP_ARMOUR_ADMISSION and SP_PINPOINT_DAMAGE. Tests cover exact row matching, hit eligibility, probability boundaries, compiled monster admission/removal and impact gate using synthetic resolved cards (not full client replay). Further generic missing monster skill buffs are intentionally out of scope.

Sharp Lance timing: Card.sql 1462 Delay=146, Duration=150 (tenths); row 30215 Type120/22 FirstData=250 CastType=0; Spanish tooltip explicitly says after 14.6 seconds. This is evidence of a timing discrepancy, not a complete contract for early removal, re-equip, overflow, reactivation or persistence. Retain immediate debit until those semantics can be verified; no timer invented. SP12, wound dispatch and security unchanged.
