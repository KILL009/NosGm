# Specialist & Skill System 3.0 — verified Pinpoint critical effects

Evidence: user-provided December 13, 2026 static Skill/Card/BCard SQL exports and corresponding client DAT files. SQL was parsed as text, never executed; no raw exports, client data archives or account data are committed.

## Cross-check

The exports contain 1,945 skills, 2,752 cards and 17,225 BCards. For types 118–123 the decoded direct skill and buff rows match the SQL rows exactly, including subtype, FirstData, SecondData, ThirdData, scaling and division flags. Comparison is a multiset, excluding database-generated BCardId. The counts below include item rows that cannot be compared against the supplied DAT files.

| Type | Skill | Buff | Item | Total |
| --- | ---: | ---: | ---: | ---: |
| 118 | 10 | 2 | 0 | 12 |
| 119 | 5 | 3 | 0 | 8 |
| 120 | 17 | 1 | 0 | 18 |
| 121 | 6 | 6 | 0 | 12 |
| 122 | 14 | 1 | 0 | 15 |
| 123 | 2 | 6 | 13 | 21 |
| Total | 54 | 19 | 13 | 86 |

## Implemented in this PR

Dragon Knight (morph 45), active specialist, active Sharp Lance (card 1462):

| Skill | Type/subtype | FirstData | SecondData | Effect |
| --- | --- | ---: | ---: | --- |
| 1729 Armour Demolition | 118/41 | 10 | 1462 | Critical chance +10 percentage points |
| 1731 Piercing Dragon | 118/31 | 50 | 1462 | Critical damage rate +50 percentage points |
| 1731 Piercing Dragon | 118/41 | 50 | 1462 | Critical chance +50 percentage points |

Reference descriptions: https://nosapki.com/en/skills/1729 and https://nosapki.com/en/skills/1731. Community client-export mapping: https://gist.github.com/noszanou/04f87cbde1db24870b72c88048f70bf3.

The production damage formula reads the actual direct skill rows, verifies their shape and buff presence, and applies the bonuses to local per-impact critical values. Duplicate rows cannot stack; values outside 1–100 are ignored for this verified shape. Existing critical resistance, forced/no-critical rules, and magical attack restrictions retain precedence. No new RNG call. No permanent addition to BattleEntity stats. The current BCard dispatch still reports unhandled Type 118 actions; this focused arithmetic patch does not classify every subtype as implemented.

Tests link the production helper: 160 combinations of morph, specialist activation, buff activation and skill; duplicate/malformed rows, buff removal and bounded addition. CI and live client replay remain necessary.

## Remaining mechanics and discovered risk

- Type 118/21: Pinpoint damage versus pierced armour; the exact stronger-armour multiplier needs verification. 118/52: conditional debuff application; do not infer parameter ordering from a rendered tooltip alone.
- Types 120 and 122: Sharpness, heat and gravitation gains/losses are evidenced by the rows, but thresholds, automatic buffs, consumption timing and client gauge packets require verification. Type 119 depends on heating stages. Type 121 has conditional damage/MP/resistance and fuel rules. Type 123 also affects items, not just pet trainer skills.
- Type 124 has 92 rows and 125 has 18 rows in the export. Morphs 51–54 (SP11) share gauge effects with 55–58 (SP12), but SP11 has token spending rather than SP12 timed dimensional synchronization. The existing shared state routes both into synchronization; this is a follow-up risk, not changed in this focused patch. Reference: https://www.nostar.fr/en/faq/specialization.
- The submitted source copies are references, not replacements for the current repository. In particular BCardEvent.cs includes classifier definitions that are split in main. No wholesale source replacement.

PR #297 remains separate. PR #292 remains paused. No SQL execution, schema, persistence, SP12 or workflow modifications.
