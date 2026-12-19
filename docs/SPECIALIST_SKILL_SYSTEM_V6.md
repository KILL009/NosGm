# Specialist & Skill System 6.0 — evidence and acceptance

Base: PR #299 commit 62db40d42807c79a4fe74fafc6efd15185fb6c13, 17/17 workflows successful
(22 jobs successful, one conditional failure-report job skipped). PR #299 remains draft;
PR #292 remains independent and paused at a95850eb67263daa90004b67a675ed7a3fbcb4aa.

## Live evidence, 2026-12-18

Joao confirmed in chat that both Pierced Armour (1470, skill 1726) and Fully Pierced
Armour (1471, skill 1729) now appear on a monster in his real client. This is operator
confirmation of visual admission, not an attached packet trace, statistical roll survey,
duration measurement or proof of retail damage parity. Preserve the 5.0 route.

| Finding | Current evidence and action |
| --- | --- |
| 1470 | Direct row 24946, 1726, 25/11, chance 50, card 1470; operator confirms icon. |
| 1471 | Direct row 24957, 1729, 25/11, chance 100, card 1471; operator confirms icon. |
| 118/21 | Audited direct skill modifiers 15/15/25/50 percent; apply once if either armour card is present, including when both coexist. The additional 1471 multiplier is not known. |
| 120/22 | Card 1462 row 30215: cost 250, with card Delay=146, Duration=150 (tenths); Spanish tooltip from the prior audit says after 14.6 seconds. The current code instead debits at successful admission, and 300 threshold/cap is provisional. No unverified expiry/cancellation/re-equip or persistence policy added. |
| 41/32 | Mode.AttackTimeDecreased, Card 6 Rage; prior decoded magnitude 4. No implementation reference beyond enum was found in default-branch search. Distinguish Mode from Casting.AttackSpeedDecreased. Units, affected attack interval, interaction with cooldown and restoration are unverified; missing-handler evidence remains visible. |
| 62/11 | HideBarrelSkill.NoHPConsumption, Card 1473 Draconium Shield; prior duration 20 tenths. BattleEntity.GetDamage already returns zero for this active type/subtype, including the normal damage application path. This is existing broad legacy behavior, not proof of intended retail shield scope. Do not add generic immunity, reclassify whole type 62 or alter SP12's separately consumed 62/21. |
| Blaze Hound 1045 | Previous screenshot showed zero damage with HitMode=1. GodMode (including mate owner) and recent PvP revive are explicit HitMode=1 branches. The old trace only checked monster as attacker, and used a single shared throttle. New trace covers either direction, all explicit zero calculation returns and HP application guards, with independent bounded reason/direction slots and no account or character IDs. Actual cause still requires a live trace. |

## Changes and regression evidence

- `SP_SHARPNESS` now reports requested Gain, actual Credited (after cap), actual Debited,
  Before/After, and the provisional immediate debit policy, sampled under the same
  existing lock. No change to activation, gain, cost, resets, SP12, or timing policy.
- Armour helper applies exactly one evidenced base modifier; test all four combinations
  of 1470/1471 for each distinct audited percent.
- `SP_ZERO_DAMAGE` reports direction, branch reason, skill where known, hit mode when
  available and incoming damage at HP application. 5-second gate per reason/direction,
  fixed-size process-local storage; trace disabled unless NOSGM_SP_TRACE=1.
  Existing damage/protection branches are retained. The compiled 62/11 test checks
  zero applied damage, unchanged HP, then normal damage after removal; this is a
  characterization of the existing guard, not a retail acceptance test.
- TestKit checks credited/debited values, duplicate admission, rejected activation,
  synchronous transition reset, throttle boundary, direction, unrelated monsters
  and concurrency. The legacy compiled fixture checks actual HP mutation.
  Existing SP12 parity/isolation, combat, SQL and security checks remain enabled.
- No original DAT/SQL import or raw export added, no schema changes or #292 merge.

## Security dependency follow-up

Previous Windows job warnings: NU1903 for System.Text.Json 10.0.10 (two advisories),
NU1902 for log4net 2.0.15 in Core, NU1605 for Master Tasks.Extensions preview.
Update the active LogServer package, its .NET Framework dependencies Bcl.AsyncInterfaces,
IO.Pipelines and Text.Encodings.Web to 10.0.16, keep net462-compatible reference paths
and synchronized binding redirects; assert the deployed LogServer assemblies match
the restored packages and expected assembly identities. Align Core log4net with
existing GameObject/Master version 3.3.2 (patched baseline 3.3.0), and Master
Tasks.Extensions with existing 4.6.3 minimum. No NuGet warning suppression or security
guard disabled. The repository has additional historical packages.config files; this
is a targeted fix for the three observed active restore warnings, not a repository-wide
dependency audit. Fresh Windows restore/build, actual SQL and log4net assembly-identity
checks, and local LogServer/World boot are required.

Sources:
- https://github.com/advisories/GHSA-jhxf-6qff-p2jg
- https://github.com/advisories/GHSA-mr7c-36pq-2g89
- https://github.com/advisories/GHSA-4f7c-pmjv-c25w
- https://www.nuget.org/packages/System.Text.Json/10.0.16 (net462 dependency list)

## Real-server acceptance (do not merge until reviewed)

1. Use a test character and comparable durable monsters, record exact commit.
   Launch World from the same PowerShell process with `$env:NOSGM_SP_TRACE = '1'`
   (or set for the service process before start). Restore default trace setting after testing.
2. Repeat 1726 on fresh targets, excluding misses/immune/dead targets; record attempts,
   successful visual applications and expiration. 1729 should apply on eligible surviving
   targets unless regular admission blocks it. Check both effects clear normally.
3. Capture Sharpness before/after accepted casts, threshold, actual admission, elapsed
   time until any point loss and expiry. Include a capped cast, failed buff admission,
   and a rapid specialist switch. Compare 14.6-second tooltip vs immediate current debit:
   test normal expiry, early dispel/unequip, re-equip, concurrent AoE and additional gains
   during buff before deciding on delayed cost semantics. Do not claim the provisional
   300 threshold or UI gauge is retail-verified.
4. For 118/21, record `SP_PINPOINT_DAMAGE` Before/After for no armour/1470/1471/both,
   same skill, target, gear and noncritical hit; compare legitimate client/reference
   evidence before adding a separate multiplier. The current trace measures our own
   implementation and cannot establish an independent retail multiplier.
5. For 41/32 record attack intervals with Rage absent/present/removed, separate normal
   attack interval from skill cooldown and animation. For 62/11 record normal, periodic
   and self-cost HP while 1473 is active and after expiry with matched controls. No
   blanket immunity change until intended scope is established.
6. For Blaze Hound, reproduce with an ordinary non-GM test character, no recent revive,
   and capture the `SP_ZERO_DAMAGE` reason, direction, skill/hit mode and HP. Keep
   legitimate protections enabled; do not bypass GodMode or revive rules. If the guard
   logs no reason, provide the relevant World console/packet snippet (redact identifiers).
7. Repeat SP12 activation/deactivation, medidor and representative skills/buffs;
   compare the current baseline. Verify the LogServer and local server boot without
   assembly load errors. Keep PRs #299 and #292 unmerged while CI and acceptance run.
