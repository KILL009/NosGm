# NosGM world modes, zero-EXP channel and specialist audit

## What this change adds

Each World Server process can now have an independent gameplay policy:

- a PvE world which blocks open-world player-versus-player damage;
- a PvP world which enables PvP on base maps except configured safe maps;
- a channel with zero normal combat EXP and zero hero EXP;
- optional instanced PvP inside a PvE world;
- a startup audit for specialist cards, specialist skills, BCard handlers and the five +20 elemental buffs.

Job EXP and specialist EXP are intentionally not disabled by the zero-EXP flags. This keeps SP progression available. They can be given separate policy flags later if required.

## Environment variables

| Variable | Default | Purpose |
| --- | --- | --- |
| `NOSGM_SERVER_GROUP` | Existing server group | Separates the worlds shown in the login list |
| `NOSGM_SERVER_NAME` | Existing server name | Reserved per-process display name |
| `NOSGM_WORLD_PORT` | Existing world port | Listening port for the World Server process |
| `NOSGM_WORLD_MODE` | `STANDARD` | Accepts `STANDARD`, `PVE` or `PVP`; STANDARD preserves existing behavior |
| `NOSGM_DISABLE_NORMAL_EXP` | `false` | Disables normal combat/quest EXP |
| `NOSGM_DISABLE_HERO_EXP` | `false` | Disables hero combat/quest EXP |
| `NOSGM_PVE_ALLOW_INSTANCED_PVP` | `true` | Keeps Arena, Ice Breaker, Rainbow Battle and other dedicated PvP instances enabled |
| `NOSGM_PVP_SAFE_MAP_IDS` | `1,145` | Comma-separated safe map IDs in the PvP world |

Boolean values accept `true`, `1`, `yes` or `on`.

## Start a zero-EXP PvE channel

Open a dedicated PowerShell window:

```powershell
$env:NOSGM_SERVER_GROUP = "NosGM-PvE"
$env:NOSGM_WORLD_MODE = "PVE"
$env:NOSGM_WORLD_PORT = "1337"
$env:NOSGM_DISABLE_NORMAL_EXP = "true"
$env:NOSGM_DISABLE_HERO_EXP = "true"
$env:NOSGM_PVE_ALLOW_INSTANCED_PVP = "true"

.\NosGm.World.exe --port 1337
```

The process grants no normal or hero EXP, even when a map has its own positive EXP rate. Job EXP and SP EXP still work.

## Start a separate PvP world

Open a second PowerShell window:

```powershell
$env:NOSGM_SERVER_GROUP = "NosGM-PvP"
$env:NOSGM_WORLD_MODE = "PVP"
$env:NOSGM_WORLD_PORT = "1338"
$env:NOSGM_PVP_SAFE_MAP_IDS = "1,145"

.\NosGm.World.exe --port 1338
```

Add every town or protected map to `NOSGM_PVP_SAFE_MAP_IDS` before opening this world to players.

## Specialist audit

At startup, search the World Server log for:

- `[SP_AUDIT]`: number of loaded specialist cards, morphs, skills and BCard types;
- `Specialist morphs without skills`: a card exists but no character skills were loaded for its morph;
- `Specialist BCard types without active plugin handlers`: the type is not registered as an active handler; some older types are passive and are evaluated directly by combat code;
- `Missing +20 elemental buff cards`: one or more of cards 942–946 are absent;
- `[BCARD_HANDLER_MISSING]`: the first live attempt to execute an unsupported effect;
- `[BCARD_HANDLER_FAILED]`: a handler threw an exception instead of silently failing.

This turns the SP1–SP12 review into a reproducible data-driven check. Run the server with the current client data and SQL database, then use these messages as the repair list.

## Database audit result (20 July 2026)

The supplied SQL snapshot was inspected without executing it and with the analysis restricted to `Item`, `Skill`, `BCard` and `Card`.

- 60 player specialist-card item rows across 52 player morphs;
- 614 specialist skills and 1,672 skill BCards;
- no player specialist morph without skills;
- no specialist BCard references a missing `Card` row;
- all five +20 blessing cards (942–946) are present;
- Achilles (morph 55): 11 skills / 43 BCards;
- Admiral Yi (morph 56): 13 skills / 47 BCards;
- Merlin (morph 57): 11 skills / 44 BCards;
- Thor (morph 58): 11 skills / 39 BCards.

This historical snapshot confirms the presence of SP12 data, not successful execution of every mechanic. At the time of the July audit, modern resource handlers were missing. See the December source review below for the current implementation status; the historical database counts have not been revalidated against a new export.

A full server export also contains account and character data. Future audit exports must contain only `Item`, `Skill`, `BCard` and `Card`, with no account, character, mail or log tables.

## Current official compatibility notes

The July 2026 SP12 set consists of Achilles (Swordsman), Admiral Yi (Archer), Merlin (Mage) and Thor (Martial Artist). The current official patch also caps attack-skill cooldown reset effects at 80%; the combat code now applies that cap.

The +16 to +20 upgrade path now uses fractional rolls and the official success rates (1.2%, 1.0%, 0.8%, 0.6% and 0.4%), validates all gold/material requirements before consuming anything, and consumes one Dragon Card Protection Scroll. The protection scroll converts soul destruction into an ordinary failure, matching the protected upgrade flow.

References:

- https://forum.nostale.gameforge.com/forum/thread/5672-act-10-part-2-sp12-patch-notes/
- https://forum.nostale.gameforge.com/forum/thread/352-sp-upgrade-guide/

## Specialist & Skill System 1.0 (13 December 2026)

Source review based on main after PR #295, independently of the paused PR #292.
This is a source audit, not a new live database audit or official client certification.

| Scope | Existing source evidence | Remaining verification |
| --- | --- | --- |
| SP1–SP9 | Shared character skill, combat, BCard registry and buff systems | Per-card/per-skill live replay; no completeness claim |
| SP10–SP11 | Modern resource type identifiers 118–123 exist; the reviewed source search did not identify dedicated active handlers for them | Establish exact data, subtype semantics and lifecycle before implementing |
| SP12 | Authoritative handlers for 124, 125, 130; synchronized gauge store and selected damage modifiers | Client gauge display, per-cast vs per-hit semantics, every ultimate, summon behavior and individual class balance |

Reviewed modern cases in SESpecialistHandler.cs:

- 124: 41/42, gauge increase/decrease.
- 125: 31, increase on hit, using the existing periodic observation mechanism.
- 130: 21/31/41/51/52, rule configuration and gauge increase.
- Other modern subtype cases remain unverified; registration of a type does not establish all its effects.
- HitRequest.cs consumes selected attack/defence and hero attack modifiers. Hero summon chance configuration alone is not evidence that a summon occurs.

The previous source used Int32 gauge addition and Math.Abs(Int32) on data-driven values. This phase widens deltas and computes a bounded transition in shared ModernSpecialistRules, called by the actual handlers and linked into NosGM.TestKit. Ordinary gauge rollover, maximum level 3 and existing 60/40/15-second durations are retained. No new official gameplay formulas, cooldowns, packet formats or client mechanics are assumed. Existing cast deduplication and hit polling are not redesigned in this phase.

Startup adds [SP_MORPH_AUDIT] for every loaded player morph and [SP_SUBTYPE_AUDIT] for modern item/skill BCard rows. Coverage values distinguish missing handler registration, known source switch case and unverified subtype. These are diagnostic classifications, not proof of runtime correctness. The audit requires a running World with its current data to enumerate actual loaded rows.

Validation added: 280,400 bounded legacy arithmetic comparisons, Int32/Int64 extreme delta cases, existing duration checks and 1,024 subtype classifications. CI and live client replay remain required. No SQL schema, economic persistence, LocalDB/VHDX or global Windows changes; no modification to PR #292.

## Specialist & Skill System 2.0: data integrity and evidence (13 December 2026)

PR #296 was merged after all 13 workflows passed. This independent phase
targets the unresolved families 118–123 without changing SP12, its gauge,
or any economic persistence code.

The community client-export reference
(https://gist.github.com/noszanou/04f87cbde1db24870b72c88048f70bf3)
identifies conditional armor/critical effects (118), heat-dependent
modifiers (119), heat/sharpness/gravity resources (120), conditional
resource effects (121), resource management (122) and pet-related and
other effects (123). These descriptions are evidence of effect families,
not a complete specification of the current client's formulas, IDs,
limits, event phases or lifetimes. The repository's generated English
BCard catalog and a current Skill.dat export were not available during
this review. No speculative combat handler is registered.

The existing ImportSkills BASIC decoder narrowed all three decoded
parameters to Int16 even though BCardDTO and the EF entity use Int32.
For 118–123 only, ModernSkillBCardDecoder now retains decoded Int32
values, safely handles the magnitude of Int32.MinValue, validates subtype
index/byte range and reports malformed numeric fields. The existing
sign, scaling, division and subtype conventions are preserved, including
negative remainder behavior; those conventions require separate client
verification. Other types (including 124/125/130) retain the old decoder.
The importer validates these modern rows against a single in-memory
Skill.dat snapshot before deleting any old skill BCards. This is not
a transaction covering the entire legacy importer; unrelated parse and
DAO failures remain possible. No DB schema change.

The World startup audit emits [SP_MODERN_EVIDENCE] per loaded direct
specialist skill/item BCard row of types 118–123, including morph,
static skill/item/card/row IDs, type/subtype, cast type, all three
parameters and scale/divide flags. It does not log player or account
state, and does not recursively enumerate referenced buff cards.
Use the existing [SP_SUBTYPE_AUDIT] and missing-handler messages alongside
these rows to select actual mechanics for the next implementation.

TestKit links the production decoder and tests 9,360 ordinary decoding
cases across all six families, wide values, malformed rows and SP12
isolation. These are parser regressions, not gameplay certifications.
Build and execution in CI are pending. To obtain evidence without
sharing an entire production DB, start World with your current local
data and share only the [SP_MODERN_EVIDENCE] lines. Alternatively
supply current Skill.dat, Card.dat, BCard.dat and relevant translations;
do not share account, character, mail or log tables.
