# NosGM .NET 11 migration — Foundation 3.0 (opt-in pilot)

## Decision and baseline

The new migration objective is .NET 11; PRs #299 (Specialist/SQL) and #292 (economic persistence) are paused, not merged or imported. Base: main at `4115745e0158e904c7e88bc19d10d189a511a3b1`. Preserve the original master roadmap and .NET 10 migration document as historical references. Microsoft released .NET 11 on November 10, 2026; the current servicing version on December 18 is 11.0.1 (SDK 11.0.101, released December 8), STS supported until November 14, 2028: https://dotnet.microsoft.com/en-us/platform/support/policy and https://dotnet.microsoft.com/en-us/download/dotnet/11.0.

Keep the repository's stable .NET 10 root SDK selection, existing CI, packages, production binaries, SQL and live-client baseline unchanged until each pilot is accepted. Wave 1 adds an actual `net11.0` compilation path, not an SDK-only test. The opt-in property is `NosGmNet11Pilot=true`. It swaps the modern target in eight bridge projects while preserving net481; eleven standalone modern projects opt in; three Web projects inherit their pilot target. Wave 2 adds seven Launcher projects (29 modern targets in all); Wave 3 adds five existing projects, including a deliberately limited Core runtime profile, and one new .NET 11 production-assembly regression project (34 existing modern targets and one dedicated test project). Legacy server executables remain on their current supported targets. The historical inventory in the previous migration document is 56 projects; no repository-wide completion percentage is implied by this pilot.

| Wave | Scope | Acceptance |
| --- | --- | --- |
| 1 | 8 bridges (Domain, Algorithm, ChickenAPI.DAL, Data, Configuration, XMLModel, Cluster.Contracts, Authentication.Client), 7 tools, 4 authentication/TestKit projects, 3 Web projects | Default/pilot/legacy target evaluation, net481 and net11 bridge builds, 22 real modern targets, actual net11 runtime self-tests |
| 2 | Launcher, updater, manifest, Steam/x86 NativeAOT and tests | Audit and align .NET 11 servicing packages/RIDs, verify compiled x86 payload/hash, update packaging/runbooks and Windows client tests |
| 3 | Core, Packets, PathFinder, AI; finish typed gRPC and remove unsafe serialization/remoting | Production dependency graph, deterministic pathfinding/packet/security parity; no unsafe compatibility fallback |
| 4 | EF6/DAL interfaces, DAO, Mapper and Extension | SDK-style conversion and disposable SQL Server integration, rollback/idempotency/Antidupe; no schema or EF Core migration bundled with the runtime port |
| 5 | GameObject, Handler, modules, Plugin, Login, Master, World, Logger, Parser, ServiceManager | Complete graph and regional real-client protocol, gameplay, inventory, GM operations and load parity |
| 6 | Deploy and retire legacy only after owner approval | Security scan, rollback rehearsal, operational/hosting compatibility, verified performance and end-to-end acceptance |

## Reproduction and rollback

CI uses a disposable GitHub checkout, pinned `eng/dotnet11/global.json`, four independent Windows jobs (bridges/auth, tools/web, Launcher and CoreRuntime), and the existing .NET 10 checks still run as before. The pilot selects the exact SDK and a patched .NET 11 runtime, checks evaluated MSBuild target properties, serializes restores/builds, leaves NuGet audit enabled, verifies each runtimeconfig target, and executes compiled self-test DLLs directly. It does not deploy services or access live SQL. For local reproduction, install SDK 11.0.101 and use a **separate clean git worktree**, not the live server checkout:

```powershell
# Run from the repository; replace the destination with an unused path.
git worktree add --detach ../NosGM-net11-pilot HEAD
Push-Location ../NosGM-net11-pilot
Copy-Item eng/dotnet11/global.json global.json -Force
./scripts/verify-dotnet11-pilot.ps1 -Phase All
Pop-Location
```

The temporary worktree has a deliberate uncommitted global.json change. Remove it only after checking that no other work has been created there. Normal builds omit the pilot property; no change to their targets or SDK selector is required. Pilot intermediate and restore paths are both isolated under obj/net11-pilot in early Directory.Build.props; explicitly exclude the entire original obj tree to prevent duplicate generated sources. For legacy, retain the existing path scheme and investigate any remaining MSB3539 separately. No new warning suppressions or gameplay/database changes are introduced.

## Foundation 2.0: Launcher and build reliability

- Seven projects opt into net11.0 / net11.0-windows: Launcher, Updater.Core, ManifestBuilder, SteamAuthStub, Updater.SelfTest, GameforgePipe.SelfTest and SteamClient.SelfTest. Launcher explicitly requests the matching stub TFM and publishes win-x86 NativeAOT with the selected SDK, rather than reusing a net10.0 path.
- Verify the actual NuGet restore graph and require stable serviced NativeAOT packs (10.0.16 or later in .NET 10; 11.0.1 or later in .NET 11). Test rejection of older, preview, wrong-major and unpinned versions. Verify the produced PE is an x86 DLL and the Steam self-test's extracted payload has the same SHA-256. Execute the three existing launcher self-tests on the compiled target. Keep all attribution, trusted-channel, HTTPS, signing, transactional, rollback and pipe safety checks.
- NETSDK1045: the VS2022 compatibility job now propagates NosGmLegacyBuild=true to NuGet discovery, checks all eight bridge evaluations, rejects semantic restore errors even if NuGet returns zero, and restores with the same solution configuration/platform as the build.
- NU1605: align Master's direct System.Threading.Tasks.Extensions reference with Autofac's 4.6.3 requirement. Neither #299 nor #292 is merged.
- MSB3539: align pilot BaseIntermediateOutputPath and MSBuildProjectExtensionsPath before SDK imports, explicitly exclude the full old obj tree, verify the evaluated paths, and fail pilot builds if the warning persists. No blanket MSB3539 suppression.
- Package smoke workflow runs both frameworks independently using ephemeral keys. To manually create a **test** .NET 11 package from a clean checkout, install SDK 11.0.101 and run the existing Launcher/scripts/publish-launcher.ps1 command with the additional -Net11Pilot switch. The script selects eng/dotnet11/global.json via its working directory without altering the tracked root selector; do not use the staged-SDK worktree for packaging. Existing package verification and clean-tree guard remain mandatory. No production signing key is needed in CI.

Official SDK and packages: https://dotnet.microsoft.com/en-us/download/dotnet/11.0 ; https://www.nuget.org/packages/Microsoft.DotNet.ILCompiler/11.0.1 ; https://www.nuget.org/packages/runtime.win-x86.Microsoft.DotNet.ILCompiler/11.0.1 .

## Foundation 3.0: core contracts, packets, navigation and behavior trees

- NosGm.Core opts into a **partial**, explicit-source net11.0 profile: packet serializer/contracts, login/world cryptography, password hashing, localization, logging and selected helpers. The unsupported legacy SCS/remoting network and dispatch implementation, generic object copy/serialization and the legacy Logger executable are not in this profile. The net481 target retains all sources, references, and enforcement. Do not consume the partial profile as a complete World server runtime; typed transport, handler guards and real-client non-ASCII wire encoding must be validated before cutover.
- Packets and PathFinder convert to SDK-style projects, keeping their GUIDs, explicit source list, assembly metadata and legacy output directories. The 343 original Packets compile entries plus the four command source entries in Directory.Build.targets are retained. Their default remains net481, with an opt-in net11.0 target. AI and PathFinderBenchmark also preserve net481 default and select net11.0 only in the pilot. No gameplay formulas or timings change for valid input.
- Align Core log4net to the existing 3.3.2 version used by the server. Replace obsolete PBKDF2 constructors on net11 only with the standard one-shot API; legacy hash format and iteration/salt parameters remain unchanged. Make the invalid MonsterAlgs defense attack-type rejection explicit (CS8509) without inventing a value.
- Align the legacy NosTale.Modules base and extensions paths early, with full obj exclusion, to address its previous MSB3539. Remaining MSB3277 and NU1702 in the legacy EF/DAL and Bazaar dependency graphs need their own evidence-based convergence; no blanket suppression or forced dependency swaps.
- The new CoreRuntime self-test references the real assemblies and checks their TargetFrameworkAttribute at runtime, checks the restored project graph, rejects legacy formatter/remoting/logger dependencies, tests packet round trips and malformed input, staff command authority metadata, ASCII wire encoding, synthetic credential validation, behavior tree semantics, and reuses the TestKit independent pathfinding oracle against the compiled DLL. It also runs the existing benchmark on net11.0. The original TestKit and all baseline security/SQL tests are unchanged. Do not claim performance gains without comparable measurements.

A successful pilot is not a production migration. Remaining legacy servers, live client compatibility, sustained SQL workloads and performance are independent acceptance gates. NativeAOT and package smoke must complete on Windows before Foundation 2.0 is accepted. PR #299 and #292 remain paused.

## Foundation 4.0: isolated persistence profile and live typed transport acceptance

- Keep the classic net481 DAL csproj files, package restore, migrations, solution wiring and output paths unchanged. The modern SDK projects under `Data/NosGm.DAL/Modern` compile the original production interface (72 sources), EF model/context/configuration/interceptor/cache (70 sources), mapper (66 sources) and atomic trade DAO/transaction (3 sources including assembly metadata). This is a **partial production-source profile**, not a replacement for the legacy DAL factory: other DAOs, migration tooling, the global legacy DataAccessHelper and commercial bulk extensions remain legacy. All four modern profiles require the explicit pilot flag and have separate output directories.
- EF6 stays at 6.5.2; use the Microsoft EF6 SQL Server provider 6.5.2 with the patched stable Microsoft.Data.SqlClient 6.1.5. Newtonsoft.Json remains 13.0.4. Do not port EF Core 2.2 design tooling or legacy package hint paths into the modern graph. EF6 itself can still carry a transitive System.Data.SqlClient package; the new production profile cannot reference that client directly. No EF Core rewrite, schema alteration, default provider switch or speculative dependency update in the legacy server.
- The modern context takes an explicit owned SqlConnection, uses the modern provider configuration and existing interceptor, and disables automatic database initialization. The trade DAO requires an explicit context factory; all SQL, idempotency, lock, ownership and error handling in the existing production operation remain shared. No production settings or credentials are accepted by the test.
- The Persistence job builds the actual modern projects with strict restore/compatibility/audit warnings and reuses the *entire* existing TradeSqlIntegration harness and original migration. The same tests cover missing schema, real EF model, atomic writes, rollback via real SQL fault, concurrent duplicate OperationId, independent trades, item/gold/bank conservation and private LocalDB stop/start recovery. The test runs on a newly generated private LocalDB database only, with integrated auth and pooling disabled; certificate trust is test-only on this local instance, not a production default. Cleanup deletes only the unique instance/database/work directory. Baseline Windows SQL tests remain intact.
- GrpcLive runs the existing real HTTP/2 and gRPC-Web mTLS suite (isolated generated role credentials, certificate-role rejection, one-use permits, callback subscriptions, session/reselection) against actual net11.0 server and client/self-test binaries. The optional pilot paths are hosted-CI-only, retain private file-scoped root trust and do not install any root certificate. The .NET 10 paths and default SCS selection remain unchanged; the legacy Master/World server cutover is not enabled.
- PathNode now defines equality operators that match its existing coordinate-only Equals/GetHashCode. The compiled CoreRuntime test includes checks for equality despite different path costs and inequality for different coordinates; no navigation algorithm changes.

Official runtime provider: https://learn.microsoft.com/en-us/ef/ef6/what-is-new/microsoft-ef6-sqlserver ; https://www.nuget.org/packages/Microsoft.EntityFramework.SqlServer/6.5.2 ; https://www.nuget.org/packages/Microsoft.Data.SqlClient/6.1.5 . CI results are required before claiming successful migration. No sustained-load performance or production database equivalence is inferred from these tests. PRs #299 and #292 remain paused.

### Security audit correction

The first Foundation 4.0 Persistence run stopped at restore with NU1902/NU1903: SqlClient transitively resolved System.Security.Cryptography.Pkcs 9.0.11. Pin Pkcs 11.0.1 in the modern EF profile, verify its resolved version, and retain transitive audit as an error. See https://github.com/advisories/GHSA-2fmv-rv2c-59x7 and https://github.com/advisories/GHSA-846f-f764-76mx ; https://www.nuget.org/packages/System.Security.Cryptography.Pkcs/11.0.1 . The original run did not reach SQL execution.

### Validation evidence and compatibility inventory

On commit `f9b72e3`, the Persistence job built the actual net11.0 DAL assemblies, pinned the audited PKCS dependency, and passed every existing SQL trade scenario including real rollback, eight concurrent retries with one durable operation, conserved inventory and wallets, and recovery after LocalDB stop/start. GrpcLive, Launcher and CoreRuntime also passed. The .NET 10 inventory correctly rejected the five newly added project files (expected 57, observed 62); explicitly classify the four modern profiles and new test in addition to CoreRuntime, retain the exact 62-project total and existing .NET 10 / legacy count guards. No tests are omitted or reclassified as .NET 10 builds.


## Foundation 5.0: account, character and gameplay persistence pilot

- Expand the same opt-in modern DAO assembly with eight production source files: AccountDAO, CharacterDAO, ItemInstanceDAO, CharacterSkillDAO, QuicklistEntryDAO, BCardDAO, PenaltyLogDAO and GeneralLogDAO. Every modern instance requires an explicit factory that returns a fresh owned NosGmContext per operation; no dependency on the legacy DataAccessHelper, logger executable, global audit queue, DAOFactory or legacy assembly outputs. Retain the classic parameterless construction and existing legacy paths, except disposing the context in the existing account-name check.
- Modern password upgrades use a serializable SQL transaction and a parameterized primary-key read with update/hold locks; compare the previously verified hash with ordinal semantics before committing exactly one write. Competing upgrades of the same legacy hash cannot both succeed. Retain existing validation, hash format and legacy implementation. Modern AccountDAO diagnostics omit raw exception text/credential values. The modern audit profile writes through its own injected context, not the legacy global queue; enqueue success means durable insert, and monitoring remains active. No claim of batching throughput or complete login-service migration.
- Add integration scenarios in the existing hosted, private LocalDB job: account insert and lookup, concurrent credential upgrade and stale/invalid hash rejection, language idempotency, security audit and penalty read, character async persistence, inventory identity and CRUD on a temporary fixture, skill/quicklist sync and async saves, and BCard field roundtrips. Verify the durable fixture from the restarted process using new DAO instances. All BCard values and IDs are synthetic test fixtures, not verified game balancing or handlers.
- Keep every existing atomic trade, rollback, operation ledger and economic conservation assertion, and repeat the final conservation check after the additional tests. Do not use the ordinary inventory/character CRUD APIs as a substitute for TradeCommitDAO or its atomicity/idempotency controls. No production connection or schema migration; no runtime factory/World/Login cutover; no extra project or CI inventory exception.
- Still pending: global static definition cache lifetime and isolation (Item/Skill/Card/Map DAOs), remaining DAOs and bulk operations, migrations/deployment, full server composition, real-client gameplay and sustained performance validation. SP12, Specialist and the paused PRs #299/#292 are not modified. New CI results are required before accepting Foundation 5.0.


### Foundation 5.0 validation

Commit `3408e8d` passed all 21 PR workflows, including all six .NET 11 pilot matrix jobs. The Persistence job (155888705604) recorded the new credential CAS race, audit/penalty, character/inventory, skill/quicklist, BCard roundtrips and LocalDB stop/start recovery with conserved original trade state. The strict transitive package audit remained a build error gate.

## Foundation 6.0: definition cache scopes and real SQL imports

- Link four additional original production DAOs (MapDAO, ItemDAO, SkillDAO, CardDAO) into the opt-in net11.0 profile, preserving their interfaces, EF DTO mappers, clone behavior and legacy parameterless/static paths. Each modern definition DAO requires its own explicit fixed-database context factory; DefinitionDaoScope owns one of each plus the existing uncached BCardDAO. No global DAOFactory, production World/Login configuration or game-data migration is introduced.
- Four modern caches are instance-owned, with no background timer because definitions have no expiration. The shared cache retains its original default timer and DTO cloning for other callers. A synchronous per-DAO operation lease serializes full loads, misses, writes and publication with disposal/invalidation, preventing stale publication by out-of-order overlapping writes within a scope. Warm full snapshots use cached defensive clones (including map byte arrays). Dispose clears the owned cache, rejects future cached operations and is idempotent. This intentionally favors correctness; no throughput claim or new benchmark result.
- Share one scope per fixed database runtime. Other scopes or external writers are not automatically coherent; explicitly invalidate affected definitions after those writes. Scope-wide invalidation is not a cross-table atomic snapshot. Do not interchange context factories across databases. BCard remains uncached and its existing persistence/interpretation is unchanged.
- Modern Skill/Card list imports use one EF context and one SaveChanges transaction; list failure reaches the caller and the cache is invalidated only after success. Map/Item retain their one-context list insert path and also expose modern bulk failure. The original legacy methods retain their behavior. No balance values, actual map data, effects or skills are modified.
- Extend the existing isolated Windows hosted SQL job with a second database whose only name is the validated run token's original catalog plus `_Definitions`, in the same unique private LocalDB instance; no external input, credentials, attach paths or trust changes. Both token-derived catalogs are cleaned up even if one cleanup fails. Test same definition IDs with different data, eight concurrent cold reads and independent context counters, defensive copies, no warm-query context creation, bulk cache invalidation, real SQL fault rollback of skill/card batches, concurrency ordering, external invalidation, disposal and post-restart recovery in both catalogs. Retain all Foundation 5 and original trade/Antidupe checks and recheck conservation.
- Remaining: other definition/relationship/world DAOs, migration and deployment tooling, server composition/runtime, full client compatibility and sustained benchmarks. SP12 and Specialist logic remain untouched. PRs #299 and #292 remain paused. CI validation of the new commit is required before acceptance.


### Foundation 6.0 validation

Commit `aa4bec2` passed all 21 workflows, including CodeQL C# and the six .NET 11 matrix jobs. Persistence job 155893024737 verified two private SQL catalogs, clone isolation, atomic skill/card import rollback, cache publication, disposal and post-restart recovery while retaining trade conservation. No new packages or warnings exemptions were needed.

## Foundation 7.0: world relationship persistence

- Link eleven original production DAOs into the opt-in modern DAL: NpcMonsterDAO, MapMonsterDAO, MapNpcDAO, NpcMonsterSkillDAO, PortalDAO, DropDAO, MapTypeDAO, MapTypeMapDAO, TeleporterDAO, RespawnMapTypeDAO and RespawnDAO. Expand the existing DefinitionDaoScope with these fixed-database factories. NPC/monster definitions reuse the scoped permanent cache lifetime, defensive DTO clones, serialized publication, explicit invalidation and disposal. Other world relationships and player respawns remain uncached; no shared static database state, global legacy DAOFactory or live runtime cutover.
- Preserve the existing legacy implementation. In the modern profile, surface failures from the existing one-context bulk imports and reject null DTOs before publishing. Fix the missing single-drop DTO mapping and explicitly handle nullable monster IDs in the map-or-monster predicate (no changes to the existing global-drop selection rule). Preserve Teleporter.Type in the modern mapper in both directions. Placement updates on missing records return Error without discarding caller DTOs; deletes return NotFound. No schema or gameplay data change.
- Respawn and RespawnMapType use the existing natural-key lookups within serializable transactions in the modern profile; require a successful mapping/write and commit before reporting success, reject ambiguous duplicate rows instead of selecting one arbitrarily. SQL may reject a competing transaction (reported as Error); no automatic retry or new unique index is introduced. Legacy behavior remains unchanged.
- Extend the existing hosted private two-catalog SQL harness (no new project, packages, or production settings) with same-ID NPC/monster definitions, cache miss concurrency, spawn CRUD, linked skills/BCards, map types and relations, portals, teleporter type, nullable drop selection, single-drop mapping, real FK batch rollback, sync/async respawn identity and failure, and a two-context respawn race. Re-read from both private catalogs after LocalDB restart. All identifiers, positions, effects, rates and stats are synthetic storage fixtures only. Retain all Foundation 5/6 and original Antidupe/trade conservation checks.
- Scope remains a pilot: remaining world/relationship DAO graphs, migration/deployment, full World/Login runtime composition, live gameplay/SP12 and performance validation are independent stages. No changes to PRs #299 or #292, and no gameplay tuning. New CI results required for acceptance.

## Foundation 8.0 — player state and quest persistence (.NET 11 pilot)

Foundation 7.0 checkpoint: commit `568885f0eea50382488f89b3ea477cfaba6eabea` passed all 21 pull-request workflows, including the isolated .NET 11 SQL persistence job (155899524151).

- Compile 11 additional original DAOs (Mate, PartnerSkill, Quest, QuestObjective, QuestReward, CharacterQuest, QuestLog, CharacterRelation, CharacterTitle, StaticBuff, StaticBonus) in the existing net11-only persistence assembly. The EF model, DTOs, interfaces and mappers are reused, with explicit owned context factories and no legacy DLL fallback. `PlayerDaoScope` is an uncached, single-database factory scope, not a production DAOFactory or World/Login switch.
- Modern-only corrections: EF6 tracked removal and SaveChanges replaces CharacterQuest DeleteByKey; quest definition reads preserve CanBeDoneOnlyOnce; failures in bulk quest imports propagate, and failed writes do not report success. The progress, mate and title update paths reject reassignment of an existing identity to a different owner. The existing natural keys of relations, quest logs, static buffs and bonuses use a serializable EF6 transaction; duplicate existing rows are not silently selected. No schema/index migration or new gameplay uniqueness rule is introduced.
- Add real LocalDB test cases to the existing SQL self-test: synthetic quest definitions, objectives, rewards (no granting), character quest progress and log, pet/partner, equipment serial skill association, relations, titles, static buffs/bonus, negative paths, a natural-key race, scoped catalogs, clean restart/fresh process and unchanged trade conservation. All game-data values in the scenarios are synthetic. Partner skill tests assert association and deletion, not a new uniqueness contract.
- No project added, no provider/dependency or workflow changes, no production database access, no merge of #292 or #299, and no claim of SP12 or Specialist behavior delivered from those paused branches. CI results for this commit must be reviewed before considering the new profile validated.


## Foundation 9.0 — commerce and recipe definitions (.NET 11 pilot)

Foundation 8.0 checkpoint: commit `9d54279dc31d0658c09a15baa8eaab48aa01db8d` passed the modern .NET 11 pilot (all six jobs, including Persistence 156277590320). Its SQL log confirms real Foundation 8 scenarios and recovery after LocalDB stop/start with trade conservation intact, zero compiler warnings/errors and strict NuGet audit. Overall 20/21 workflows passed; legacy Windows LocalDB failed to start (SQL Network Interfaces error 50), before the legacy integration scenarios. No infrastructure or security checks changed.

- Link six original DAOs (Shop, ShopItem, ShopSkill, Recipe, RecipeItem, RecipeList) into the existing modern persistence assembly; all use the explicit context factory in DefinitionDaoScope. Recipe reuses the owned cache lifetime, cloned snapshots, serialized writes/publication and explicit invalidation/disposal. No global modern cache or timer.
- Modern-only corrections: truthful missing-row outcomes; explicit duplicate rejection on the existing one-shop-per-NPC insert contract (serializable transaction for single/batch insert and update); atomic shop item/skill imports; propagate failed void imports/recipe updates; materialize shop dependents before atomic deletion. No new SQL schema/indexes, no change to DTO field types. Existing recipe output-item lookup is kept; ambiguous updates fail instead of selecting an arbitrary row.
- Real SQL scenarios exercise two isolated catalogs, shop/catalog relationships, recipe output/ingredients/list links, defensive cache snapshots, failed imports and actual FK rollback, generated IDs, duplicate insert race, dependent removal, fresh scopes and restart recovery. All values are test-only fixtures; purchasing, crafting transactions, currency, real gameplay prices and rewards are not migrated or altered by this phase. Existing Antidupe assertions are executed unchanged.
- No new project, dependency or workflow. Legacy conditional paths remain intact, #292 and #299 stay paused and unmerged; the profile is not a production cutover. CI acceptance for the new commit is pending.


## Foundation 10.0 — social, mail and equipment persistence (.NET 11 pilot)

Foundation 9.0 checkpoint: commit `76b9eebd4362b230caff8caa6816060b0d48d28b` passed 21/21 workflows. Modern Persistence job 156289796378 confirmed all Foundation 9 SQL scenarios, restart recovery and trade conservation with zero compiler warnings/errors.

- Link eight original DAOs in PlayerDaoScope: Family, FamilyCharacter, FamilyLog, Mail, BazaarItem, ShellEffect, CellonOption, RuneEffect. Explicit owned context factory, no shared legacy DLL or global factory. Existing family skill fields 1–7 are mapped both ways in the modern profile; no gameplay semantics inferred.
- Modern mail uses Microsoft.Data.SqlClient and the existing 20260720_MailDeliveryOperation.sql ledger. Tracked delivery fails closed if the ledger is missing; the operation/copy key rejects a conflicting recipient/source, and the ledger survives deletion. Ordinary messages retain the existing path. Materialize mailbox queries before enriching metadata. Claim-marker tests are not end-to-end item grant tests.
- Modern equipment batches use the original mappers and one SQL transaction, with existing identity/serial checks and post-commit DTO publication (sync/async where supported). Do not use the legacy GenericDAO's client-side predicate for RuneEffect. Family member writes enforce one membership per character through a serializable transaction; updates reject ownership reassignment. Bazaar tests cover only projection, dates and identity of listings, not purchases, escrow or transfers.
- Extend the same private LocalDB self-test with synthetic family/membership/log, mail-ledger missing-schema and concurrent replay, consumed-mail retry, claim marker, hydrated bazaar, shell/cellon/rune batch tests and fresh scopes/restart recovery. Keep existing inventory/gold/TradeOperation conservation. No schema changes (reuse existing mail migration), no new package/project/workflow; no production cutover or merge of paused #299/#292. CI acceptance pending.



## Foundation 11.0 — activity, instance and enchantment persistence (.NET 11 pilot)

Foundation 10.0 checkpoint: commit `f1d34a2cb0600c79b0386a5a83d5a2c52625b517` passed all 21 pull-request workflows, including the six .NET 11 jobs. Persistence job 156304804445 verified all Foundation 10 SQL scenarios and clean LocalDB stop/start recovery with unchanged trade conservation, zero build warnings/errors and strict NuGet audit. Launcher job 156304804714 confirmed x86 NativeAOT/ILCompiler 11.0.1 and the launcher/updater regressions.

- Add seven original DAO source links: MinilandObject, MinigameLog, Combo, ScriptedInstance, CharacterTimespaceLog, Raidbox and FairyEnchantment (56 DAO source files including TradeCommitDAO in the modern project). Reuse the existing EF model, interfaces and mappers, with explicit owned context factories in PlayerDaoScope. The legacy implementation stays unchanged; no global legacy factory, GenericDAO, proprietary bulk extension or legacy DLL enters the modern profile.
- Modern-only Miniland writes reject a missing nonzero identity, reassignment to another character or an inventory association belonging to a different character. Keep synchronous and asynchronous saves, truthful failure results and tracked deletion. Minigame log updates similarly retain owner identity; Combo/ScriptedInstance bulk imports use a single SQL SaveChanges and propagate failures. Preserve Combo.LoadById's existing skill lookup contract; no skill values or scripts are interpreted. Raidbox remains a definition repository, not reward generation.
- Correct CharacterTimespaceLogMapper to use LogId instead of CharacterId in both directions. Dispose every modern context. Missing highest score returns null; ties are ordered by persisted ID. The historical upsert includes scripted-instance ID in addition to the existing date/character/score fields, preserves matched row identity and fails on an ambiguous or mismatched supplied key. Explicit Insert remains an append API; no new uniqueness index, scoring rule or historical data rewrite is introduced. Batch upserts use one serializable transaction and publish DTO identities only after commit.
- FairyEnchantment uses original mapper and one serializable transaction for single or batch writes; restrict existing IDs to the selected serial, reject missing/duplicate existing IDs, materialize deletions and publish IDs after commit. No enchantment gameplay values changed.
- Real private LocalDB tests cover Miniland sync/async placement, FK/ownership failures; minigame logs; combo and instance batch FK rollback; time-space per-instance historical keys, append, mismatch, batch rollback through a test-only SQL trigger; raidbox projections; fairy batch serial ownership; catalog isolation, disposed scope, clean restart and unchanged trade conservation. All values are synthetic persistence fixtures, not gameplay data. No dependencies, SQL schema, workflows or production configuration changed, and no live server cutover. CI acceptance pending. PRs #292 and #299 remain untouched/paused.

## Foundation 12.0 — battle pass, fishing, family missions and account daily actions (.NET 11 pilot)

Foundation 11.0 checkpoint: commit `b3e695661e3e5c0bedcc80d04b75486d8ca133a1` passed all 21 PR workflows, including the six .NET 11 pilot jobs. Persistence job 156329622407 passed the new activity SQL scenarios, restart recovery and trade conservation; Launcher job 156329622403 passed NativeAOT x86. No change to the strict dependency gates.

- Link nine original DAO source files into the opt-in modern DAO project (65 DAO source files including TradeCommitDAO). All receive a fixed-database owned context factory through PlayerDaoScope. Reuse EF, original DTOs, interfaces and mappers; no production wiring, new packages or schema change. Existing legacy paths stay available.
- Battle pass logs, quests and progress plus fishing positions, definitions and character fish use an explicit modern-only batch helper with one serializable SQL transaction and post-commit identity publication. Reject stale or repeated nonzero IDs, repeated input objects, and changes to the owner or associated progress/record key. Preserve the existing read and delete key contracts; ambiguous account-log deletes fail rather than deleting an arbitrary row. Battle pass prizes are projection-only; no reward granting, gameplay data, rates, catch rules or entitlement logic changed.
- Family mission upsert uses the existing family/item key within a serializable transaction; reject ambiguous or conflicting identities. DailyReset uses the original reset rule and publishes only after success. No new natural-key constraint or historical data rewrite.
- Daily action claims reuse the existing AccountDailyAction migration, Microsoft.Data.SqlClient provider and primary-key replay protection; retention cleanup is instance-owned per fixed catalog and retries upon failure. Keep monitoring and fail closed on missing storage. No new reward, release protocol or distributed transaction semantics.
- The private hosted SQL self-test adds daily-action missing-table, idempotent migration, eight competing claims, release, two-catalog isolation, battle pass projection/ownership/FK rollback, fishing sync/async and trigger-enforced rollback, family mission reset, disposal and clean restart. Use only synthetic SQL data and the existing private catalog identity checks. Retain all original Antidupe and conservation assertions. CI acceptance is pending.
- Local baseline acceptance (2026-12-20, user-reported): the operator completed the 20/20 manual checklist on the existing local stack. The generated client manifest explicitly requires administrator; the operator launched only the trusted test Launcher elevated, without disabling UAC or changing the client manifest. This is a temporary local workaround, not a production launch design. Master/World/Login still use the legacy runtime, Launcher/portal/auth default to .NET 10; manual results do not establish a full .NET 11 runtime cutover. Local isolated CoreRuntime verification is not yet confirmed. World memory sampled twice in the same PID (working set 1599.72 to 1349.22 MiB; private 1700.25 to 1448.75 MiB); insufficient evidence for a leak or 250-player capacity claim. Full memory profile remains pending.
- PRs #299 and #292 remain paused and unmerged; no SP12 or Specialist data from those branches is incorporated. PR #302 remains a draft, with no production deployment.

## Foundation 13.0 — persistent bazaar lifecycle and ledger audit (.NET 11 pilot)

Foundation 12.0 checkpoint: commit `040c6fe4422452bc4302398b130acd1caa19fc5d` passed all 21 workflows and all six .NET 11 jobs. Persistence job 156438300452 passed the four new progress groups and clean LocalDB restart, including one durable daily claim among eight calls and preserved primary trade state. NativeAOT x86 / ILCompiler 11.0.1 passed in Launcher job 156438300192. Existing SP12 isolation, CodeQL and TestKit passed. Legacy compilation still has MSB3277/MSB3270/NU1702/MSB3836 and async warnings; modern core, Launcher and SQL persistence compiled with zero warnings/errors.

- Add five existing production DAO source links (BazaarListingDAO, BazaarPriceChangeDAO, BazaarPurchaseDAO, BazaarRecollectDAO, BazaarAuditDAO; 70 DAO source files including TradeCommitDAO). Use the explicit fixed-catalog PlayerDaoScope context factory and Microsoft.Data.SqlClient. Preserve original tax, price bounds, duration, medal, ownership, wallet and inventory validation rules. Reuse the four existing ledger migrations, no new schema or dependency.
- Modern-only ledger replay verification compares the fields actually persisted by each operation's original ledger, including ownership, listing/item identity, price, quantities, and pre-operation wallet where available. Return StateChanged for a mismatched ledger record or unverified SQL unique-key conflict, rather than claiming success. A subsequent matching retry can verify the durable result. Recover durable payout/balance fields on replay. No full-request fingerprint is claimed: the original schemas do not store all per-slot, serial or payload details. Future production composition must consume authoritative committed state and never blindly apply a transport plan on AlreadyCommitted. Scope does not introduce cross-ledger/global operation-ID uniqueness.
- Publish the generated modern listing ID only after commit, reject missing serials for modern persistent listings and reject null/empty/duplicate item identities in purchase/recollect lists before grouping. Align modern seller/listing lock order for recollection and price change. Do not mutate the legacy behavior or enable new game rules.
- Private hosted SQL scenarios use the already validated secondary catalog only; seed separate synthetic seller/buyer/item records. Verify absent ledgers fail closed, original schema scripts reapply, unrelated real UNIQUE failure rolls back item, tax and ledger without ID publication, concurrent listing and purchase replay, stale/conflicting price/purchase/recollection requests, trigger-forced purchase rollback, audit projections, sale/recollection conservation, serial uniqueness and recovery after LocalDB restart. Original primary trade, Antidupe and all Foundation 5–12 checks are unchanged. No charge, reward, balance or item changes to actual player databases. New CI acceptance pending.
- Deliberately defer BazaarListingLiveStateDAO until its authoritative online-session composition and stale snapshot/concurrency contract can be validated. It may materialize missing rows from trusted online state, which is not covered by this persisted-state fixture. Also defer GM case/sanction, item trace and staff permissions to the next independently tested phase. No production cutover; no claim that bazaar throughput is measured for 250 players. PR #302 remains draft, #299 and #292 paused and unmerged.



## Foundation 14.0 — item integrity and GM persistence (.NET 11 pilot)

Foundation 13.0 checkpoint: commit `f806f2190be53ff78447e930b750d3323c9f54eb` passed all 21 workflows, including six modern jobs. Persistence job 156448577850 recorded 67 SQL PASS lines, including all four Foundation 13 bazaar groups and LocalDB restart with conserved primary trades; Launcher job 156448577656 passed NativeAOT x86 / ILCompiler 11.0.1. ToolsWeb job 156448577966 verified 280400 specialist gauge and 9360 specialist import parity cases, including SP12 isolation. CodeQL, strict NuGet audit and legacy checks passed. Legacy build logs still include 604 warning lines, and BridgesAuth reports one obsolete AccountId property in a contract self-test (CS0612); neither is suppressed by this phase.

- Link three original DAO source files containing five DAO classes (GM cases, case-linked sanctions, item traces, command audit and staff permission profiles). Total modern linked DAO source count is 73 using the previous counting convention; 5 additional DAO classes are accessible through the dedicated StaffDaoScope. Use explicit owned fixed-catalog EF contexts and Microsoft.Data.SqlClient. The separate scope is persistence for already-authorized callers, not an authority check or a new live GM command route. Legacy construction, permission catalog/authority ceiling, legacy profile semantics and existing Discord authorization are unchanged. No schema edits, provider/package updates or new workflows.
- Modern case and note generated IDs are published only after the SQL transaction commits. Existing case priority/status/assignment and note semantics retained. A failed duplicate correlation or invalid note is not reported as success. The modern case/sanction persistence does not itself authorize the caller.
- Sanctions validate action enum, positive account/case/actor IDs, duration and nonblank reason before SQL; use an update lock on the operation ledger within the existing serializable transaction and verify the durable case, action type, target, actor, duration, normalized reason/names and penalty end before reporting AlreadyCompleted. Preserve original penalty state rules and case constraints, and atomically persist penalty/action/note/case changes. The existing ledger omits original IP, start (for non-warning application), and full request fingerprint; no claim of full request equivalence or live authorization. A matching replay returns the historical action, not an instruction to reapply a revoked penalty or a fresh in-memory authorization result.
- Item trace insertion verifies the existing immutable event payload on replay, ignoring generated event ID and timestamp, and returns null on disagreement or unrelated constraint failure. Existing append-only item and serial queries are retained. Trace rows record evidence supplied by already-trusted mutation code; they are not a substitute for the authoritative inventory transaction. Command audit generated identity is published after commit; duplicate correlations are rejected, not silently overwritten.
- Staff permission persistence rejects unknown mask bits and invalid account IDs and returns the committed row from its owned transaction. Modern profile reads return null only for an absent row in an accessible store, throwing on unavailable storage; future authorization composition must deny on storage failure, not treat that condition as a missing or disabled profile. The original legacy permission evaluation and role ceiling remain untouched. No permission escalation or new public endpoint.
- Add private hosted SQL scenarios using the existing secondary catalog and synthetic market identities. Reapply six original migrations; test missing schema, atomic case/note and status rollback, case filters, real penalty/action rollback on note constraint failure, concurrent identical sanction, actor/target/payload mismatch, active sanction rejection, resolved-case reversal, verified trace replay and unrelated primary-key collision, command audit duplicate rejection, valid/invalid/disabled permission profiles, disposed scope, cross-catalog isolation and clean LocalDB restart. Recheck both the original primary trade and Foundation 13 bazaar conservation. CI acceptance pending. No actual player or staff records are used or modified.
- No production runtime wiring or cutover. BazaarListingLiveStateDAO, staff service composition and live permission enforcement still require separate acceptance. PR #302 stays draft; #292 and #299 are paused and unmerged.

Foundation 14.0 compile correction: initial commit `3bb16a4715ca43aba92577a933ddcb219d5a2b68` passed 20/21 workflows (five of six .NET 11 jobs). Persistence job 156454059219 failed before SQL execution with CS0234 for the unconditional legacy `NosGm.DAL.EF.Helpers` import in GmCaseDAO, GmSanctionDAO and ItemTraceDAO; MSB4181 was downstream. Gate these three imports to the legacy target just like Foundation 13; keep all test and audit gates intact. New SQL acceptance is pending the corrected commit. NativeAOT x86 / ILCompiler 11.0.1, SP12 isolation, legacy LocalDB recovery, CodeQL and security checks passed on the initial commit.

Foundation 14.1 execution checkpoint: `8446317657459a1fe3aa881fdf65756b8a8b715b` passed 20/21 workflows. Persistence job 156461759364 compiled with 0 warnings/errors, executed SQL through Foundation 13 and passed the Foundation 14 case/note/rollback group, but failed the concurrent sanction assertion. The output does not identify either individual result or an underlying SQL exception; a deadlock is not established. Foundation 14.2 adds transaction-owned per-operation then per-account application locks using the existing bazaar pattern, retains the serializable SQL transaction and strict ledger replay, retries only SQL deadlock victims (1205) at most twice with fresh contexts, and uses explicit datetime2(3) penalty-end parameters to match ledger precision. Return sanitized SQL numbers/exception categories on modern failures. Strengthen the SQL test: a test-only audit-note trigger must emit 51014 before rollback is accepted; print safe per-call outcomes; verify one penalty/action and concurrent reversal. No test removal, schema migration change, legacy behavior change, permission bypass or dependency update. New CI acceptance pending.

Foundation 14.3 parameter binding correction: Foundation 14.2 commit `5178ff70e30006d3a202c1ddb4e87253ae4e9430` completed 20/21 workflows. Persistence job 156466606252 passed the prior SQL scenarios and Foundation 14 case/note/rollback group, but failed to reach the test-only sanction note trigger: SQL 8178 (missing parameter). The sanction DAO passes constant `(byte)PenaltyType.Muted`, whose value is zero, to a two-argument SqlParameter constructor; overload resolution can interpret zero as SqlDbType instead of a parameter value. Bind all three penalty-family parameters and the inserted penalty explicitly as TinyInt with Value set in both apply and reversal paths. The real SQL rollback trigger and concurrency/replay checks remain mandatory; assert the persisted zero-valued mute before reversal as well as the existing restart check. No changes to sanction values, permission gates, schema, dependencies or retry/locking policy. CI acceptance pending; no runtime cutover or merge.

## Foundation 15.0 — server persistence composition (opt-in)

Acceptance checkpoint: Foundation 14.3 commit `87725876f57daa621980ab47ca4a6de5f8e85047` passed all 21 workflows, including all six pilot jobs. SQL job 156473324705 reached and passed the real sanction/note rollback, concurrent replay and reversal, audit/permissions, and restart/conservation checks. NativeAOT x86 used serviced 11.0.1 packs; SP12 isolation and security gates passed. The new phase starts from this accepted commit.

The Master, Login and World executables still reference the net481-only GameObject, Handler and legacy DAL graph; Master also hosts remaining SCS service endpoints, and Login/World require the legacy NetworkManager and handler dispatch absent from the deliberately partial modern Core profile. Changing three target framework strings would not produce a usable modern server. Stage their shared application persistence boundary first, without attempting an artificial server startup or replacing the client protocol.

- Add a separate opt-in net11.0 NosGm.DAL assembly. Compile the original trade, bazaar price/purchase/recollection and audit, GM case/sanction, item trace and command audit services against the actual modern DAO assemblies. Legacy parameterless singleton composition remains net481-only. Do not introduce a global modern DAOFactory or silently select legacy storage. The new RuntimePersistenceScope binds all of these services plus account, character, inventory, skill/quicklist, penalty/log and definition/player DAO profiles to a caller-owned fixed database factory; construction does not connect, initialize schema or run migrations. It owns the underlying cache/scope lifetime. Drain active callers before disposal; subsequent operations cannot acquire a context.
- This root is for trusted application composition, not a permission or public network boundary. Modern sanction adapters require explicit operation ID and timestamps for stable retry, and modern command audit records only exception category rather than potentially sensitive raw exception text. Keep legacy behavior unchanged. The legacy cached StaffPermissionService, global DAOFactory and BazaarListingLiveStateDAO/BazaarListingService are intentionally not part of this assembly. Live staff authorization, atomic permission updates, authoritative live listing and runtime composition still require validation before any World wiring or cutover; no permission bypass or changes to sanction rules.
- Existing hosted SQL tests retain the original private catalogs, rollback triggers, ownership, conservation, replay and restart assertions. The original trade scenarios and selected Foundation 13/14 success, failure and concurrency cases now reach the actual DAO via the original service adapters; direct DAO validation/recovery cases remain. Additional Foundation 15 checks prove actual net11.0 assembly identity and absence of global singleton entry points, lazy/disposable composition, catalog separation, stable sanctions, durable command redaction, concurrent replay, item evidence replay and unchanged economy after a new process and LocalDB restart. Add the new project to the existing strict audit/restore graph; no new workflow or disabled gate. CI acceptance pending.
- Next: isolate the remaining Master.Library transports and typed client network dispatch, then port GameObject/Handler against the modern service and persistence contracts, Logger/modules, and individual real server hosts. The existing stack startup scripts and tracked SDK selector are intentionally unchanged. Only after actual process/runtime identification and real client acceptance will RAM, CPU, latency and multi-channel load comparisons support a runtime cutover. PR #302 stays draft; #292 and #299 remain paused and unmerged.

Foundation 15.1 inventory correction: commit `362d696a193f38a1a3d5172f0000be20f5864261` completed 20/21 workflows, with all six .NET 11 jobs successful. Persistence job 156497689018 passed the real service assembly, scoped trade/bazaar and sanction replays, catalog isolation, audit redaction and private LocalDB stop/start recovery; NativeAOT x86 11.0.1, SP12 isolation, TestKit, legacy build and security checks also passed. The .NET 10 foundation job 156497689185 stopped in its strict project inventory before the remaining build/self-tests because the new opt-in `Data/NosGm.DAL/Modern/NosGm.DAL/NosGm.DAL.csproj` was not explicitly classified. The current Git tree has exactly 63 csproj files (previously 62) and seven .NET 11-only projects (previously six). Register the exact new path and update the total count, preserving every other expected count and the exception for unknown projects. Do not build the opt-in modern profile under the .NET 10 SDK, change supported targets, or weaken tests or auditing. New CI acceptance pending; no merge or host cutover.

## Foundation 16.0 — typed Master.Library and shared World ingress

Acceptance checkpoint: Foundation 15.1 commit `65c6e3d5bf1e1ce5e3eeaed42828fbe561704cd6` completed all 21 workflows, including all six .NET 11 pilot jobs.

- Add an explicitly inventoried .NET 11-only Master.Library profile. It compiles the existing authoritative Configuration gRPC facade, configuration object, typed event mapper and login packet parser/payload; references the actual Core, Domain, Authentication.Client and Cluster.Contracts projects. Explicit modern facade composition accepts World mTLS options and owns the existing subscriber lifetime; the legacy singleton entry point remains unchanged on net481 and is not exported by the modern profile. No legacy SCS proxies, ticket/permit stores or fallback authority enter this profile. Live configuration facade Get/Update/subscription still need acceptance in a real modern World; existing gRPC transport acceptance remains mandatory.
- Move the existing bounded initial World frame buffering/splitting into a shared transport-independent Core component. The legacy NetworkClient invokes it and retains its existing ordered dispatch, logging and private reflection regression entry point. Preserve the 4096-byte aggregate cap, initial 0x0E terminator search from index 1 and byte-for-byte tail; reject later queued chunks after an oversized initial frame instead of accumulating again on a closing connection. The post-handshake fast path is lock-free and returns a value-type result. Expose the existing connection and handler rate guard and metrics in the modern Core assembly without changing thresholds. The new helper is not a listening TCP host: future socket dispatch must preserve ordered reads, guard checks, session identity and disconnect semantics.
- Extend the existing CoreRuntime self-test against actual DLLs, covering assembly identities and absent legacy dependencies, invalid configuration caller role/options, typed event mapping, synthetic parser and rejection cases, fragmented/coalesced/exact input, receive array ownership, size boundaries, terminal oversized rejection and packet security counters. Retain the legacy frame-tail reflection regression and its source wiring assertions against the extracted shared implementation. Audit the entire modern Core restore graph; inventory now contains 64 projects and eight explicit .NET 11-only profiles. No workflow removed, no framework fallback or new package versions.
- CI acceptance pending. NetworkManager/ClientSession/Handler and Master/World/Login executables are still legacy. No change to SP12, SQL data or runtime cutover; PR #302 remains draft, #299 and #292 stay paused and unmerged.

## Foundation 17.0 — isolated modern TCP network manager

Acceptance checkpoint: Foundation 16.0 commit `c5c0aa8d15fa8319e41802d92cd4821c9b2e5c65` passed 21/21 workflows, all six pilot jobs, real Master.Library assembly and legacy frame-tail regression. SP12 isolation (9,360 parity cases), NativeAOT x86 11.0.1, SQL LocalDB and recovery passed. The old Windows build still has legacy NU1702/MSB3270/MSB3277 and other warnings; CS0612 is an obsolete contract test field. No merge.

- Add a .NET 11-only asynchronous TCP listener and per-connection session boundary inside the actual Core assembly. Restrict binding to loopback, with explicitly supplied connection count, outgoing packet/byte capacity and initial World parameter deadline. Admit only a bounded number of sessions including teardown, assign monotonic IDs, close rejected sockets without constructing a session, await socket workers and invoke owned session cleanup once. No global session singleton or unauthenticated production endpoint.
- Receive ordered raw 4096-byte chunks, apply the existing connection rate guard, and invoke Foundation 16's exact bounded World splitter before dispatching its encrypted tail. Because discarding a TCP byte chunk corrupts the stream, the pilot closes on any rate rejection (stricter than the legacy soft-drop path, with the actual disconnect recorded). It does not invent packet framing after the initial parameter: the future Login/World session must assemble/decrypt/authorize protocol packets and call handler-level guards. The old SCS socket-transfer ping/control path is intentionally not implemented.
- Queue owned encrypted wire bytes with a serialized writer and partial-send completion. Preserve legacy priority boundary (>5 critical), FIFO within each priority, explicit low-priority eviction/clearing and fail-closed critical overflow. Capacity counts the in-flight send as well as queued data. The asynchronous writer is wake-driven rather than the legacy 10 ms batching timer; actual game compatibility, fairness and throughput require real-client acceptance before replacing the legacy channel. Session callbacks must cooperate with cancellation; no claim that arbitrary blocking application code can be forcibly stopped.
- Add real ephemeral loopback socket regressions in CoreRuntime: bind restriction, fragmented and coalesced initial frame plus byte-identical tail, admission cap, reconnect identity, EOF, orderly/idempotent stop and once-only cleanup, outbound priority/buffer ownership/low drop/critical overflow, initial timeout and oversized aggregate rejection, independent next connection, injected session callback fault isolation, forced disconnect telemetry, and 16 concurrent synthetic byte-echo clients. Strict restore/security checks and every previous suite remain unchanged. No new project, dependency or workflow.
- CI acceptance pending. Actual legacy NetworkManager/ClientSession, GameObject/Handler, session authorization, full modern Master/World/Login executables and real load/RAM comparisons remain pending. PR #302 stays draft; #299/#292 stay paused and unmerged.

## Foundation 18.0 — bounded modern World packet ingress

Acceptance checkpoint: Foundation 17.0 commit `4d4a92fbb68e57fa095570b635bb443d69fdac4c` passed 21/21 workflows, including all six .NET 11 pilot jobs and the real loopback sockets/concurrent synthetic client tests. No merge or runtime cutover.

- Extract the existing ushort packet ordering rule to WorldPacketSequence, compiled by both targets; the existing ClientSession calls the same rule, including wraparound and unchanged rejection state. Preserve the legacy entry exchange, handler registration, security/audit policy, and transport behavior.
- Add an opt-in World-mode adapter to the real modern Core listener. The initial World frame continues to use the Foundation 16 splitter and original decoder. The adapter rejects malformed/nonpositive parameters, requires explicit owner acceptance of the parameter (not authentication), then buffers encrypted bytes through the existing decoder's transformed frame delimiter. The 4096-byte cap includes the delimiter, preserves split/coalesced input and closes on missing delimiter at capacity. Every complete frame uses production WorldCryptography and the shared sequence guard before the ordered application callback. Invalid sequences close the connection and do not dispatch later coalesced bytes. Fixed diagnostic categories never include packet payloads or credentials.
- The owner callback is a trusted application integration seam, **not** a replacement for ClientSession, account/ticket authentication, multipart entry handling, handler-level rate limiting, character/authority gates, staff authorization or auditing. No live GameObject handler is registered, no public bind is allowed, and no client or server launch script is changed. Login framing and strict compressed-payload validation are pending; the original decoder is intentionally not rewritten. Synthetic large blocks use the original decoder's literal-block length range; real-client framing and compression parity must be measured before cutover.
- Extend the existing CoreRuntime test against actual production assemblies: all four existing byte transform modes, fragment/tail and multiple-frame ordering over real loopback sockets, maximum-size frame, sequence wrap, malformed/repeated/skipped sequence, owner refusal, invalid parameter, bounded rejection and telemetry, wrong transport mode and once-only cleanup. No new dependency/project/workflow, no changes to persistence or SP12.
- CI acceptance pending. NativeAOT, SQL, security, legacy and every previous workflow remain mandatory. PR #302 stays draft; #299/#292 remain paused and unmerged.

### Follow-on: retire remaining internal SCS RPC after .NET 11 acceptance

Inventory internal SCS service hosts, clients and callbacks, and distinguish them from the external game TCP wire protocol. Migrate each RPC boundary to typed gRPC contracts using the existing authenticated cluster transport and explicit per-service role permissions (mTLS, cancellation/deadlines, bounded retries, replay/idempotence for state-changing operations, event subscription ordering and reconnect). Verify functional parity on actual Master/Login/World hosts, authentication, configuration, inter-server communication, inventory/economy and regression/load tests; retire SCS only after the complete replacement is accepted. Preserve the existing game's client TCP compatibility rather than changing it to gRPC. Do not combine this follow-on cutover with the .NET 11 pilot without explicit approval.

## Foundation 19.0 — explicit World permit admission

Acceptance checkpoint: Foundation 18.0 commit `a5ac2b23c4fa442eb0ce3d0ddc040fb31ebd459a` completed 21/21 workflows, including all six .NET 11 pilot jobs. CoreRuntime job 156940557489 executed the actual World crypto, bounded framed socket ingress, shared sequence, rejection and cleanup tests; SQL recovery and serviced NativeAOT x86 11.0.1 passed.

- Compose the existing authoritative Communication and Authentication gRPC transports with explicit World identity, an owned lifetime and no SCS fallback. The new admission client verifies the exact registered account/session tuple before consuming a single-use permit with the socket peer address, and checks the registration again after consumption. Invalid arguments or non-success results deny entry. RPC errors/cancellation propagate; no consumption retry or fallback. A consumed permit lost to cancellation or a changed registration requires a fresh entry. The separate RPCs are not atomic.
- In the opt-in modern Master.Library, connect the admission boundary to the real modern TCP connection's peer and negotiated session identifier. Keep the original socket peer private and return defensive endpoint copies. Publish the identifier only after the existing bounded parameter was accepted, never while negotiating or after rejection. The value is not proof of identity. The caller must resolve account identity from trusted persistence after assembling the complete entry, check configuration/account state, perform authoritative account binding, enforce handler/staff policy and own cleanup before enabling gameplay. Do not use this service as a game handler or expose a public listener.
- Scope deliberately covers passwordless World permit verification, not classic password login, cross-server entry, full multipart entry assembly, account binding, or character load. Legacy ClientSession/EntryPointPacketHandler and launch scripts are unchanged. Preserve the exact current authority behavior on IP mismatch (the server removes the permit); do not alter expiry or authentication policies.
- Extend the existing live gRPC acceptance against actual mTLS cluster services with missing registration, correct tuple, mismatched session, invalid peer, cancellation, replay, concurrent attempts, wrong peer and revocation; assert exactly one concurrent winner and cleanup the synthetic test account. CoreRuntime tests verify the real modern Master.Library bridge, role rejection before certificate loading, and negotiated-session publication timing. No new project, package, or workflow; retain all legacy, SP12, NativeAOT, SQL and security suites.
- CI acceptance pending. Complete entry assembly, actual account/character composition, Login framing and real server process startup remain pending. Retain the follow-on internal SCS-to-gRPC migration plan from Foundation 18.0. No merge of PR #302, #299 or #292.

## Foundation 20.0 — atomic account-only World admission

Acceptance checkpoint: Foundation 19.0 commit `aae72ca17798de68412ebb1b6dcae52d52a73414` passed 21/21 workflows and all six .NET 11 jobs. GrpcLive job 156951873099 verified live permission, invalid/revoked peer/tuple, replay and concurrent single-winner behavior through both wire modes.

- Add two additive internal v1 gRPC operations, AdmitWorldAccount and ReleaseWorldAccount. Keep existing RPC names and wire field numbers unchanged. For the modern path, validate mTLS role, deadline/replay, registered World ownership (certificate SHA-256 plus validated caller instance ID), exact account/session and registered peer, a free account and channel capacity. Under the existing authority state lock consume the existing one-time permit and bind the account to the registered World and a caller-retained fresh admission ID. No new ticket store, SQL change, SCS fallback, permit issuance or expiry policy. There is no network call inside the state lock. A denied registration/owner/capacity check does not consume a permit. This is atomic within the running in-memory authority only, not a durable cross-process transaction.
- Release requires the exact World, account, session, owner and admission ID; preserve registration only when requested. A rejected/stale release cannot clear a replacement lease. Do not use legacy ConnectAccount, DisconnectAccount, PulseAccount or character mutation operations for a modern lease; they now fail closed for modern leases while legacy account behavior stays unchanged. Login registration replacement and authoritative expiry retain existing semantics. World unregister protects active modern leases from a different registered owner. Identical legacy World registration remains compatible, but does not transfer the modern owner.
- The modern Master.Library bridge can bind against its actual TCP peer/negotiated session without the earlier verification-only RPC sequence. The trusted host must retain a fresh unique admission ID before dispatch and own cleanup, including uncertain responses and closed sockets. A successful result establishes only an account binding; it does not imply live socket, character/handler authorization or gameplay readiness. Do not call VerifyAsync before AdmitAsync. No automatic retries. If an RPC's completion is uncertain, exact release may be attempted and retried with a new request context; the bounded existing registration TTL is the backstop if a late bind occurs or cleanup fails. The new lease has no heartbeat/character callback routes yet, so it is **not** enabled on a live World.
- State tests cover capacity, conservation of denied permits and expiry. Live mTLS tests in both existing wire modes cover missing world/account, wrong certificate role, empty token, wrong World instance, mismatched session/peer, concurrent claims, legacy mutation rejection, stale release, new permit while occupied, reselection and exact cleanup. All previous CI suites and dependencies remain unchanged.
- CI acceptance pending. The remaining phases must assemble the complete existing entry exchange, resolve account identity and account state from trusted persistence, integrate lease-aware pulse/character operations and handler policy, prove cleanup on the real TCP session, port the real hosts and validate end-to-end on Windows. Classic password and cross-server flows remain legacy; do not change production launch scripts. PR #302 remains draft; no merge of #299/#292. Finish .NET 11 before retiring remaining internal SCS.


## Foundation 21.0 — exact-lease heartbeat and character reservation

Acceptance checkpoint: Foundation 20.0 commit `1ef77ffe4a800a3b84044bd63647d1fef32c401b` completed 21/21 workflows after retrying only the failed .NET 11 Persistence job (retry 156977452538, run 50855939334). The first attempt failed during isolated LocalDB provisioning (SQL Network Interfaces error 50); the second passed actual SQL integration, stop/start recovery, trade and bazaar conservation and cleanup of the isolated instance. The original failure's underlying runner cause is not established. No test or database policy was changed to obtain the passing result.

- Add opt-in internal v1 PulseWorldAdmission and BindWorldAdmissionCharacter RPCs, preserving previous wire fields and RPCs. Use existing certificate/World role, deadline and replay checks, and the exact World, owner, account, session and admission ID under the authority lock. Valid heartbeat renews the existing TTL only; stale, expired, wrong-owner and wrong-session requests cannot renew or create a registration. No new timeout or retry policy.
- Character reservation requires a positive ID already authorized against trusted World persistence for the account. The in-memory authority does not query SQL or establish actual character ownership. Permit a single reserved character per admission; the same reservation is idempotent, competing selections and duplicate character identities across modern/legacy registrations fail closed. Reselection uses exact account lease release and a new admission, not an in-place character switch. Release/expiry frees the reservation; stale lease operations cannot mutate the replacement. Neither operation publishes callback routes; integrating lease-aware callback routing is a separate gate.
- Extend the existing transport, WorldPermitAdmissionClient and modern TCP bridge. The host must retain its admission ID, schedule heartbeat, stop on disconnect, handle rejection/ambiguous RPC results, verify account/character persistence and policy, recheck liveness and release the exact lease. These are opt-in building blocks; no gameplay handler dispatch, live character load, public binding, launch changes or SCS fallback are introduced.
- Extend contract validation, deterministic authority state tests (existing TTL boundary and failed-heartbeat nonrenewal, duplicate character with legacy and modern accounts, release and expiry), and actual mTLS acceptance in the existing two wire modes (wrong role and owner, invalid/stale lease, racing character selections, replacement and cleanup). No new dependency, workflow or production SQL change.
- CI acceptance pending for Foundation 21.0. Keep SP12, Antidupe, NativeAOT, SQL and security suites unchanged. Next: complete real entry/account/character persistence gates, lease-aware callback routing, real host composition and Windows real-client verification. Keep #302 draft, #299 and #292 paused/unmerged; defer remaining SCS-to-gRPC cutover until .NET 11 is accepted.


## Foundation 22.0 — scoped account and character identity reads

Acceptance checkpoint: Foundation 21.0 commit `7356699192f85f093eeb549cd176bf8203707b80` completed 21/21 workflows; all six .NET 11 pilot jobs passed. GrpcLive job 156980315925 exercised the exact lease heartbeat, exclusive character reservation, expiry and both HTTP/2 and gRPC-Web. Persistence job 156980316251 passed isolated SQL integration and recovery; CodeQL and the previous mandatory suites passed.

- Compose a read-only WorldEntryIdentityReader in the existing fixed-catalog RuntimePersistenceScope. Use fresh owned EF contexts, bounded two-row projections (ambiguity fails closed), no DTO materialization, global factory, fallback, writes or credentials in results. Resolve canonical account name using the existing database equality semantics and declared 255-character schema bound, or recheck an exact trusted account ID. Return only status and positive identity IDs on success; invalid, missing, ambiguous, ineligible or unavailable reads return no IDs. Do not use the result as a permit or bearer credential.
- Check the existing Login account-ban criterion (banned penalty DateEnd > local DateTime.Now). Conservatively reject negative or unrecognized account authorities; roles never grant staff privileges from the identity read. This does not implement the independent IP-ban, region/prefix, runtime configuration, capacity, password, ticket, staff or handler policies.
- Resolve character slot only against the admitted account and the existing Active character state, with the current account eligibility and ban check in the same SQL projection. Deny duplicate active slot rows and prevent cross-account selection. Reads are point-in-time, not durable authorization locks or distributed transactions; the host still requires the exact modern admission and character reservation plus policy, liveness and cleanup.
- Extend the existing hosted-only SQL integration with synthetic accounts/characters in its secondary isolated catalog; cover blocked/missing/invalid identity, current versus expired bans, fresh account/character state changes, inactive/ambiguous and cross-account slots, catalog isolation, factory failures and disposed lifetime. Reverify after actual LocalDB stop/start and retain all trade/bazaar economy conservation assertions. No schema, production data, dependency, legacy DAO or launcher/script changes.
- CI acceptance pending. The real modern World host must still compose multipart entry, canonical name resolution, independent admission/security checks, this identity reader, exact lease management and character initialization. No live runtime cutover or callback route publication is enabled. #302 stays draft; #299 and #292 remain paused and unmerged. Finish .NET 11 before retiring remaining SCS RPCs.


## Foundation 23.0 — opt-in World session admission coordinator

Acceptance checkpoint: Foundation 22.0 commit `b02fa66b047fe1f02840c0e8de86e067aa05b17f` completed 21/21 workflows after retrying only the failed Persistence job (retry 156991490705, run 50861658332). Initial failure was LocalDB provisioning error 50 / 0x89C5010A; underlying runner cause remains unestablished. Retried build had zero errors and warnings and the actual SQL identity/ownership/eligibility checks and LocalDB stop/start recovery passed. No disabled tests or altered SQL policy.

- Create the opt-in net11.0 NosGm.World.Runtime library (not the legacy World host/executable). Its public session coordinator composes the real fixed-catalog WorldEntryIdentityReader and real ModernWorldPermitAdmission on one ModernTcpConnection and registered World ID. Resolve the canonical account name from SQL, generate and retain a fresh exact admission ID before dispatch, and recheck account eligibility and socket liveness after the RPC. The supplied name must come from a complete trusted entry exchange after independent mode/IP/configuration policy gates; no password/ticket/identity supplied by a packet is trusted by this coordinator alone.
- Serialize account entry, owned character slot selection, lease heartbeat and cleanup. Resolve the character from the admitted account both before and after its asynchronous reservation; a changed, inactive, ambiguous or unowned slot fails closed. Duplicate entry/selection cannot issue a new lease/character reservation. Successful heartbeat uses only the original tuple. The host schedules heartbeats using the existing policy and must recheck liveness before any application dispatch. There is no gameplay or staff authority enabled by a successful result.
- Signal connection closure before waiting on an active mutation. Reject late/canceled success, disconnect on failure, attempt exact release once with the existing RPC deadline independent of the canceled socket token, return explicit cleanup failure, and use the existing bounded authority TTL as a backstop for ambiguous completion. This pilot always deletes the exact registration on release; reselection requires a fresh login/permit. No automatic retries, legacy mutation or fallback. Account/character checks remain point-in-time (not distributed locks); no raw exceptions or identities on failed results.
- Extend the existing Persistence job to build the real modern World runtime, DAL and typed Master.Library/authentication graph and verify their project provenance. Exercise actual isolated SQL identity with an internal controlled authority/socket port for deterministic duplicate entry/selection, denied account/slot, release idempotence, close/cancellation races, ambiguous failure, rejected heartbeat and eligibility/character changes during RPC. The actual gRPC wire and TCP ingress suites remain mandatory independently. This does not assert a full real-client or SQL+gRPC end-to-end run of the new coordinator; the test port is internal and exposed only to the SQL self-test assembly.
- CI acceptance pending. Still required: full multipart entry and policy composition, real TCP owner invoking this coordinator and scheduling heartbeat, lease-aware callback routing, actual character initialization/handler gates, host startup and real Windows client validation. No production launch script, SQL schema, gameplay, SP12, Antidupe or dependency policy changed; #302 stays draft, #299/#292 paused and unmerged. Complete .NET 11 before broad SCS-to-gRPC cutover.


### Foundation 23.1 — strict compatibility inventory correction

Commit `81161b6695374bdc00bdaadbde1fa338d7867481` passed 20/21 PR workflows, including all six .NET 11 pilot jobs. Persistence job 156996251666 built with zero warnings/errors and passed Foundation 23 actual isolated SQL identity and deterministic admission/selection/heartbeat/close coordination, plus Foundation 22 LocalDB stop/start recovery. The only failure was the .NET 10 foundation job 156996246064: its strict inventory rejected the newly added opt-in World.Runtime project before the Tools phase completed. The Git tree contains exactly 65 csproj files instead of 64, with nine .NET 11-only projects instead of eight. Classify only the exact new World.Runtime project, reconcile the documented inventory, and preserve all other counts, unknown-project rejection, SDK/build guards, mandatory tests and security controls. No changes to the coordinator or SQL behavior; full CI acceptance pending this correction.


## Foundation 24.0 — bounded World admission over the modern TCP ingress

Acceptance checkpoint: Foundation 23.1 commit `84ef239650e7db10a8b6b9ab1a8d4c857b95a10c` passed 21/21 workflows including the corrected strict .NET 10 compatibility inventory (run 50886060387) and all six .NET 11 jobs. Persistence job 157069880316 built with zero warnings/errors and passed actual isolated SQL identity, deterministic session coordination and LocalDB stop/start recovery.

- Connect the existing loopback-only ModernTcpServer / ModernWorldIngressSession to ModernWorldSessionAdmission through a fresh per-socket ModernWorldAdmissionSessions factory. Require an explicit trusted per-connection application policy for the complete entry exchange, canonical name/region, authentication mode, IP/configuration and character-slot interpretation. No permissive default, game packet parser, protocol values, public endpoint, legacy fallback or production host launch change.
- Accept the negotiated parameter only as an entry prerequisite; then await complete ordered frames through the existing production decoder and sequence guard. Bound the whole application entry by configured frame count and timeout (including the asynchronous lease admission). A partial, rejected, exhausted, canceled or timed-out entry cannot publish an account. Notify trusted policy only after positive exact-lease and identity results; allow a single owned character reservation. Reject all subsequent packets rather than execute unported gameplay or staff handlers.
- Start one non-overlapping heartbeat per admitted socket using an explicitly supplied operational interval no greater than half of the authority's configured TTL. Stop scheduling on close; an authority denial or worker failure disconnects. Signal closure, cancel workers, await exact coordinator release and worker drain, then report the fixed cleanup result to the policy. No packet payload, secret or raw exception logging. The host must supply its actual authority TTL and a policy that honors cancellation; reservation remains distinct from gameplay authorization.
- Extend the existing Persistence job with actual loopback TCP sockets and isolated SQL identity from Foundation 22; use a controlled authority port only for deterministic lease assertions. Reuse the existing synthetic frame fixtures from CoreRuntime (no game assets or real client credentials). Verify fragmented parameter/entry, coalesced selection, no early admission, exact owned character, no dispatch after reservation, actual peer EOF, entry timeout/frame exhaustion, heartbeat rejection, once-only release, worker drain and unchanged SQL/economy fixtures. Preserve all existing gRPC real-wire, CoreRuntime, SP12, NativeAOT and security tests; no new csproj, workflow or packages.
- CI acceptance pending. The combined new coordinator/ingress still needs a real mTLS authority and SQL end-to-end acceptance run, actual host policy/character load/lease-aware callbacks, production host migration and real Windows client validation. No merge of PRs #302, #299 or #292; complete .NET 11 before broad SCS retirement.


## Foundation 25.0 — combined live World ingress acceptance

Acceptance checkpoint: Foundation 24.0 commit `18127b7d4ea3fb13f19a3d5ffab43f83a9faf5c1` passed 21/21 PR workflows, including all six .NET 11 pilot jobs (Persistence job 157275197707). The isolated SQL and real loopback TCP ingress passed against a controlled authority.

- Extend the existing hosted-only Persistence job to keep the recovered LocalDB catalog available while starting the existing actual .NET 11 authentication/configuration server, with a per-run managed certificate bundle, file-scoped trust and explicit Login/World roles. Run the same combined acceptance under gRPC-Web and native HTTP/2; retain the existing independent live suites, strict dependency audit, and all prior SQL tests. No new workflows, packages or projects.
- Use the production ModernTcpServer, ModernWorldAdmissionSessions factory, fixed-catalog SQL identity reader, and real authenticated World lease bridge. Synthetic ordered frame policy only: register the world at the actual private listener port; deny entry without a permit; issue an actual one-use permit via Login; bind the SQL account and reserve its owned character; reject a legacy character mutation; release the exact live lease at TCP EOF; reject reuse of the spent permit after a new login registration. Verify denial never publishes account/character, close drains connections once, and SQL identity and trade conservation remain intact.
- Scope the child process to the exact generated hosted run token and private binary/manifest, positive loopback HTTPS and explicit wire mode; no machine trust changes or production database configuration. Temporary certificate material is removed with the SQL work directory and the authority is stopped in finally. Only Login and World role credentials are needed by the combined probe.
- CI acceptance pending. These tests do not validate full game-client entry semantics, actual character initialization, long-duration heartbeat/TTL renewal, callback routing or gameplay on the modern host. Those remain migration gates; the prior manual legacy-stack acceptance is not evidence of a .NET 11 World cutover. PR #302 stays draft; #299 and #292 stay paused and unmerged.


## Foundation 26.0 — owned character bootstrap after live reservation

Acceptance checkpoint: Foundation 25.0 commit `80efed26d97b26fde62f1432cee6729bd25ff93a` passed 21/21 PR workflows after re-running the failed Persistence job only (retry job 157316026576, run 50957565659). Both combined real TCP + recovered LocalDB + live mTLS authority tests passed, explicitly under GRPCWEB and HTTP2. Original job 157311904657 failed to provision LocalDB (SQL error 50 / 0x89C5010A) before running the acceptance; underlying runner cause remains unestablished. The SQL test built with zero warnings/errors; authentication build reported two existing CS8632 warnings, not failed security checks.

- Add a detached, immutable-by-construction initial character manifest to the fixed-catalog runtime scope. In one short read-only serializable EF6 transaction, reuse the exact active owned-slot and account eligibility gate and load the character's stored basic fields, inventory locations/quantities/serials, skill rows and quicklist. No credentials, tracked entities, cache fallback, game-derived values, mutations, schema changes or new packages. Inventory location is persisted state, not authorization, and the manifest is intentionally not complete item hydration, stat computation, or gameplay-ready state. No new gameplay balance values.
- After a successful authority character reservation, the per-socket session coordinator loads the manifest and rechecks the exact tuple and socket/cancellation state before publication. A denied or failed load, including a failure after the authority reservation, releases the original lease and disconnects without partial character data. The trusted policy receives the manifest only after preparation, and the ingress still rejects all subsequent frames; no legacy handler or SCS fallback. The local read transaction is not a distributed lock; later gameplay loading/activation requires its own gates and lease supervision.
- Reuse hosted private SQL fixtures and existing deterministically controlled session, actual loopback, and real mTLS acceptance harnesses. Assert exact owner data, absent cross-account data, inactive/ambiguous/reservation mismatch rejection, fresh versus detached reads, denied account, cancellation, disposed scope, missing database, exact release after a post-reservation failure, unchanged economic state and manifest recovery after actual LocalDB stop/start. Exercise the same manifest callback in the actual HTTP2 and GRPCWEB acceptance. All new fixture values are synthetic; preserve prior checks, SP12, security audit, NativeAOT, and compatibility profiles.
- CI acceptance pending. Full character entity and item hydration, definitions, map/world object setup, real host policy, callback authorization, gameplay dispatch and actual Windows client migration remain gates. Review duration/locking/allocations on a realistic isolated load before enabling this path as production. PR #302 remains draft; #299 and #292 stay paused and unmerged.


### Foundation 26.1 — EF6 fixture query translation correction

Foundation 26.0 commit `54657a77a79c9b166230c91662cd51256b082429` passed 20/21 PR workflows; five of six .NET 11 pilot jobs passed. Persistence job 157332373296 (run 50963788293) compiled the modern SQL acceptance binary with zero warnings/errors. LocalDB started and the bootstrap reader successfully reached the live SQL ownership, inactive/ambiguous slot and other-account manifest assertions. The failure was a test-only `NotSupportedException`: EF6 cannot translate the custom `Id(Int32)` CLR method inside `DbSet.Single` predicates. The same predicate in the `finally` block could mask the original assertion path. Precompute the exact synthetic GUID once and use that captured parameter in both the SQL mutation and restoration queries. Keep the same fixture, detached/fresh read assertions, failure/cleanup checks, security controls and all workflows. No production persistence, authority, schema, packages, or gameplay change. CI acceptance pending. Two existing CS8632 warnings in the authentication build are unrelated to this failure. PRs #302, #299 and #292 remain unmerged.

### Foundation 27 — opt-in direct character creation

The modern host may implement IModernJobCreationPolicy at the admitted character screen.
Validate ordered framing before returning the normalized Char_NEW_JOB command.
Job codes 1/2/3/4 select martial artist/swordsman/archer/magician respectively.
The pilot accepts observed slots 0–3. Only martial artists require an existing active
level 81+ character and are limited to one active instance per account in this catalog.
The four supplied samples show level 81, job 80, hero 0, reputation 10000 and gold 0.
The trusted host provides only class, spawn coordinates, map and HP/MP.
Direct creation inserts just the character. Players obtain items and learn skills
in NosVille. No equipment, inventory, skills or shortcuts are granted on creation.
The host owns list refresh after commit and must reconcile uncertain results before retry.
No default profiles, live listener, legacy handler activation or change to Char_NEW.
Keep the feature disabled pending spawn and HP/MP verification, list refresh and real-client acceptance.
A transaction-owned SQL Server application lock serializes pilot creations per catalog
to protect cross-account names and account limits. Other writers must follow the same
protocol before coexistence. Test fixtures are synthetic and isolated.

### Foundation 28 — World definition loading on .NET 11

The reserved character snapshot includes current map metadata plus definitions
for owned items and learned skills. Reads share the existing serializable EF6
transaction and catalog. Each populated family adds one projected SQL query.
Repeated item instances share one immutable definition within a read only.
Empty inventories and skill lists skip those queries and receive no grants.
A missing reference prevents preparation. This path loads neither map grids
nor the entire catalog and does not authorize equipment use or skill execution.

The isolated SQL fixture changes definitions, verifies a fresh read and the old
detached result, then restores the fixture. The same assertions run after recovery
and in both live transport scenarios. Map placement, gameplay dispatch and
real-client validation remain pending. No default runtime switch.

## Foundation 29 — World spawn validation

Creation checks the host profile before inserting the character. Selection
rechecks the saved position after binding, before publishing the snapshot.
Both read the selected map's Data in the existing transaction, including
secondary maps. This adds a full single-map binary read per selection and
creation attempt reaching the check. Measure the cost before rollout.

A missing, malformed, truncated, blocked or out-of-bounds destination yields
MissingProfile on creation or Unavailable on selection. Selection follows
the existing exact lease cleanup path. No automatic relocation or grants.
The isolated SQL scenarios cover immediate cleanup, repeated close and
fresh admission after repair. Live occupancy, client synchronization and
gameplay remain pending.

## Foundation 30 — World map presence

The modern coordinator registers the validated character before the prepared
callback. Share one RuntimePersistenceScope across the host's sockets. Each
(world ID, map ID) identifies one base map in that scope. WorldMapPresence.For(scope)
.Read(worldId, mapId) returns a detached, character-ID-ordered snapshot of
positions. The revision advances across the whole scope, including departures.
It is local to the process and resets with a new scope.

Close and failed heartbeats remove only the matching lease before the release RPC.
The authority remains responsible for cross-host exclusivity and lease expiry.
The SQL scenarios exercise competing selections with a controlled authority.
The loopback transport scenarios check membership and EOF with real RPCs.
This does not yet create private instances, broadcast packets or enable movement.

## Foundation 31 — Initial peer view and ordered membership changes

For mutually visible base maps the host may implement IModernWorldMapEncoder
on its per-socket policy. After CharacterPreparedAsync, enrollment captures
other enrolled peers and enables ordered enter/leave updates under the same
lock. Initial excludes self. Membership revisions can skip values because
the scope serves more than one map. Socket writes and encoding run outside
the registry lock. A feed holds at most 256 pending updates. Overflow ends
the stream and forces reconnect instead of continuing with missing deltas.

The encoder supplies a nonempty, fully framed wire batch per update.
Policies without an encoder stay outside peer broadcasts. The loopback test
uses synthetic frames and two SQL identities, plus a separate 250-member
in-memory fanout test. This is not a 250-client network benchmark.
Real-client encoding, invisibility rules, private instances and movement
still require host integration and acceptance testing.

## Foundation 32 — Opt-in base-map movement

Use IModernWorldMovementPolicy only on mutually visible maps whose encoders
handle Move (all enrolled peers including self) and Correction (mover only).
Supply a thread-safe server speed, zero when movement is disabled. The ordered
walk frame supplies only a destination. Its reported speed never sets timing.
One worker per opted-in connection advances one tile per interval, using
max(25, 200 - 5 * speed) milliseconds. A single pending destination replaces
older requests without restarting the timer.

The selected map definition retains its private terrain bytes for the session.
Each step checks ownership, bounds, terrain and both diagonal neighbors under
the map lock. The direct route stops at obstructions. There is no automatic
detour, map transfer, dynamic obstacle handling or position save in this pilot.
Measure terrain memory and update fanout before production. The two-socket
fixture uses synthetic wire encoding. Real-client acceptance remains pending.

## Foundation 33 — Bounded path search and detours

The modern PathFinder project adds A* and an independent strict-corner jump
point search candidate over the same terrain predicate. Both return adjacent
cells, exclude the origin, include the destination, and report budget
exhaustion separately from unreachable destinations. Search caps are
100,000 terrain checks, 4,096 expanded nodes and 512 output cells per request.
The existing net481 A* and tests remain in place.

The World pilot uses bounded A* for distances below 16 cells; longer requests use strict JPS with bounded A* fallback on any unsuccessful result. Worst-case terrain work is 200,000 checks. One planned route is followed
at the existing server-controlled step interval and replanned on retarget.
Every executed cell is revalidated against the lease and terrain. The
per-host cache is LRU, limited to 128 entries, scoped by world, map ID,
exact terrain SHA256 and endpoints; at most eight searches run concurrently.
The grid remains immutable during a session. No cache entry survives a
different terrain version. No SQL queries or host callbacks occur inside
the map membership lock.

The SQL fixture compares both strategies with the classic A* on 500 seeded
small maps, and logs A*, JPS and hybrid p50/p95/p99, requests/sec, CPU time, allocations and
working-set change on 250 identical seeded route requests. These are
in-process search measurements, not a full game server load test.
The two TCP peers exercise legal detours, blocked targets and speed pacing. A separate 250-member map scenario exercises plans, concurrent steps and per-peer fanout.
NosCoreIO/NosCore.PathFinder (f9ea5dac38b4ac5ad7498457946f213932b53eb3)
was reviewed as an architectural reference; the strict-collision implementation
does not import that library or its cache. Real-client acceptance and
position checkpoints are covered below.

### Durable position checkpoints

Only opt-in movement changes the session's dirty coordinates. At most one
checkpoint is attempted on a heartbeat after five seconds, plus a final
dirty checkpoint during orderly close. The same private catalog is used.
The SQL writer holds an exclusive character-row lock on the clustered index during the expected
old-position CAS, fresh map terrain check and exact authority lease confirmation.
A competing bootstrap waits on that lock. Only MapX/MapY are written.
An interrupted or rejected confirmation rolls back, and ambiguous outcomes
are not retried. Local membership is removed before final checkpoint and
release. A local socket close racing a heartbeat still attempts the bounded
final checkpoint; explicit authority rejection does not. An already-started
checkpoint finishes within its own five-second deadline despite socket EOF. A closing socket cannot acquire a new lease for saving.

The bounded confirmation/SQL transaction deliberately includes one authority
RPC; measure lock duration under real latency. A process crash may lose
movement after the last confirmed checkpoint. No schema changes, private
instance positions, or map transfers are included. The fixture checks SQL
recovery, stale coordinates, wrong ownership, blocked terrain, failed
confirmation, concurrent bootstrap and EOF over both live RPC transports.

## Foundation 34 — Shared navigation and AI movement pilot

The net11-only BoundedFlowField computes reverse Dijkstra distances and
adjacent next steps with the strict diagonal policy from Foundation 33.
It uses a 32-cell path-cost radius, at most 4,096 settled cells and 100,000
terrain checks; only settled entries can be used even on budget exhaustion.
The kernel is independent of NosCore code and leaves classic BrushFire intact.

A trusted World host may own a WorldMapNavigation for one base map and
dispose it on map unload. Register only monsters or already-authorized pets
and partners. The host assigns eligible monster targets, effective speeds,
and published packets; the pilot does not spawn real SQL monsters, grant
mate ownership, calculate damage, or implement packet encoding. It follows
the exact currently enrolled character lease and terrain version. Movement
commits only adjacent legal cells; target movement or disconnect invalidates
the capture before commit. Monsters outside their chase leash return to
spawn. Pets and partners stop near the owner and are removed on lease loss.

One immutable field per target cell is reused by the group and retained in
a 16-entry map-local LRU. There are at most 1,024 actors, 256 decisions,
4 field builds, and 8 individual hybrid fallback searches per tick; a
round-robin cursor defers excess work. Movement follows the existing server
speed interval with a 25ms floor, charged from decision completion so a
slow field build cannot shorten the interval before the next step. The host supplies the tick schedule, so
this adds no global timer or background task. On partial tick cancellation
already committed deltas are returned with Interrupted=true.

The isolated test compares 1,000 field observations against A*, benchmarks
500 distinct reachable actors pursuing one goal (one sequential strategy
per sample, cold shared build included in total), and exercises 500 spawned
synthetic monsters, pets and partners through actual World presence, target
changes, stale leases, terrain revisions, fallback fairness and LRU capacity.
The benchmark is CPU navigation work, not a full live server benchmark.
Classic gameplay, real monster hydration, map instancing, combat and
client encoding remain separate acceptance work.


## Foundation 35 — Fixed-catalog entity lifecycle and map synchronization

An opted-in host opens a WorldMapEntityRuntime with its existing
RuntimePersistenceScope, world ID and base map ID, then resolves that
runtime via IModernWorldEntityPolicy after exact character reservation.
The runtime loads one read-only map manifest and at most 1,024 enabled SQL
spawns with their definition speeds and hostility; unknown/blocked terrain
or capacity violations reject activation. The serial 25ms timer delegates
to Foundation 34's bounded scheduler. Dynamic monster removal and
reappearance are explicit host calls and never rewrite the SQL spawn.
Only the host assigns eligible attack targets or effective speeds.

The selected account/slot/character is checked again in the fixed SQL
catalog when loading its currently active living companion roster (at
most one pet and one partner). No client-supplied mate IDs, ownership
grants, stored private-area coordinates, equipment grants or writes are
accepted. Companions appear at the live owner's cell and retain its exact
lease internally. Failed publication rolls back the new registrations.
Departure removes owned entities from the view before authority release;
reconnect prunes stale actors and cannot resurrect their old lease.

A single per-map projection generation shares the membership lock with
the existing ordered bounded feed. Entity-enabled peers receive the
ordinary map initial view followed by an entity initial batch, then
upsert/despawn deltas. Each tick's successful changes are sent as one
batch; stale companion changes are filtered without suppressing other
movement. The feed never exposes leases or account IDs. Slow or closed
peers fail closed rather than missing a delta. Existing policies do not
receive entity batches. Dispose the runtime and await its timer before
disposing the persistence scope; a stopped projection completes its
entity feeds. No global scheduler, schema migration or classic listener
change is needed.

Tests use invented private SQL entity fixtures and the actual modern
loopback transport, with controlled authority and an explicitly synthetic
encoder. Existing real mTLS tests remain separate. Production host
wiring and the authorized wire codec, combat, runtime companion roster
refresh, private instances, map transfers and live capacity acceptance
remain separate work. No automatic aggro or combat activation.


## Foundation 36 — Opt-in generic PvE combat and navigation integration

The modern host may explicitly open a base map with OpenCombatAsync and
use IModernWorldCombatPolicy to opt a prepared session into the ordered
combat stream. Ordinary OpenAsync, entity-only encoders and classic
listeners are unchanged. The host enrolls currently present combatants
with immutable effective health, damage, range and cooldown profiles.
The generic transient ledger is not the production skill/BCard/damage
engine. No packet accepts attack commands; the host alone selects and
clears targets. There is no automatic aggression or PvP. A monster may
initiate only if its stored definition is hostile. A companion requires a
living, opted-in, enrolled owner.

Per-life handles include a unique non-authority generation. Exact
world/map/terrain and owner lease, active projection membership, living
participants and opposing sides are checked on selection and again at
damage commit. The combat gate serializes position/lease checks with
player movement/leave; no host callback, socket I/O or SQL executes
under that gate. Euclidean reach is bounded to 1–16 cells; symmetric
supercover line of sight checks traversed tiles and both diagonal corner
cells. Ranged creatures stop at legal reach rather than walking to melee.
Companions can pursue a registered monster, then return to owner-follow
on target loss. Monsters can pursue a registered player or companion
within their existing spawn leash. Player movement remains independent.

The existing 25ms scheduler owns both navigation and combat. At most
1,280 combatants and 128 attack attempts per combat tick; round robin
defers excess work. Cooldowns are charged from completion of committed
hits using a monotonic clock, never cleared on target change. Hit damage
is clamped to current health. An earlier defeat prevents later hits in
the same batch. A batched ordered hit view precedes despawn of defeated
creatures; a defeated player remains at zero health and cannot attack
or be selected. Player death also invalidates companion combat.
Reappearance requires explicit host lifecycle authorization, a fresh
registration and a new generation. Detach removes the exact lease's
combat projections before release; the scheduler prunes stale handles.
The old generation cannot retarget after a reconnect. Entity-only
consumers never receive combat batches.

Tests reuse the private SQL fixtures and real loopback transport with
a controlled authority and synthetic encoder. A 261-creature scenario
checks the 128-attempt bound, round-robin fairness, no duplicated damage
and cooldown conservation. Range, walls, corner rules, creature movement,
target changes, death, respawn, exact lease cleanup and forged socket
command rejection are covered. All profiles are original synthetic
fixtures, not production balance settings. No HP writes, rewards, drops,
revival, effects, production stat sourcing, production host/codec wiring,
player movement lockout on death or live server capacity are implied.


## Foundation 37 — Authorized generic stats and bounded temporary effects

The opt-in combat runtime accepts a validated immutable generic stat
snapshot from the trusted host. Profiles without stats remain compatible
with Foundation 36: the original damage is physical attack power, no
defense, resistance or immunity. Explicit profiles must agree with the
legacy damage field at enrollment. An authorized base-stat refresh checks
the exact current combatant generation, retains HP, cooldown and existing
effects, and does not touch SQL. No client command or production balance
data is accepted.

Damage uses original deterministic integer rules: subtract flat defense
from effective attack power, floor at zero, multiply by the corresponding
physical or arcane resistance factor (basis points, -10000 to +10000),
round down once and clamp to live target HP. Wide intermediates prevent
overflow and underflow. Typed immunity and full mitigation produce zero
damage with explicit outcome, and still spend cooldown. Attack-blocked
combatants skip attacks entirely. Movement/range and existing cooldown
remain unchanged.

A maximum of 16 active effects per current combatant generation is
enforced. Positive/negative flat power, flat defense and typed resistance
modifiers, attack blocking, typed damage immunity, debuff immunity and
control immunity are supported. Effects have a host-assigned positive ID
and duration from 25ms to 600,000ms. A duplicate live ID cannot replace,
stack or refresh; a different ID can stack within the cap. Aggregate
modifiers in wide integers then clamp once, independent of insertion
order. New harmful effects are rejected by debuff immunity (or control
immunity for attack blocking). Acquiring immunity does not cleanse
existing effects; the host may explicitly dispel them. Expiry uses a
monotonic timestamp, at the exact duration boundary, and batches changed
views before hit resolution. There is no periodic catch-up damage. The
published effect definition duration is not remaining lifetime; ordered
upserts are authoritative and late subscribers receive current effects.

The map runtime serializes stat refresh, effect mutation and attack ticks;
the presence lock rechecks projection, exact owner lease and living
generation at commit. Concurrent duplicate applications, removals and
expiration cannot apply a modifier twice. Death clears the target's
effects before the final health snapshot. Despawn/logout removes the
projection, and a new generation cannot inherit stale effects or stats.
Effect snapshots are immutable and sent through the existing combat-only
feed. No authority lease is published.

Private SQL-backed regression scenarios cover numeric bounds, typed
damage, stacked modifiers, expiry, immunity, cooldown, detached views,
64-way concurrent operations, simultaneous stat update and same-timestamp
ticks, departure races and unchanged SQL health. The existing real
loopback fixture also checks ordered effect delivery via its synthetic
encoder. Classic runtime, skills/BCard, actual production statistic
sourcing, equipment formulas, timed damage/healing, movement control,
persistent HP, production client encoding and live acceptance remain
separate work. No new production data, migrations or dependencies.


## Foundation 38 — Authorized generic skill lifecycle

The same opt-in modern combat runtime now has an append-only host catalog
of at most 16 original skill definitions per living combatant generation.
There is no trusted client skill identifier, packet handler or production
skill-table mapping. Existing profile constructors remain unchanged; MP
starts at zero unless the trusted profile specifies Mana and MaxMana.
Each definition specifies server-owned power, range (1–16), nonnegative
HP/MP costs, cast duration (0–60s), cooldown (100ms–60s), optional pulse
count (1–32) and interval (100ms–60s). Generic damage (physical/arcane),
healing and MP recovery are supported. Skill power is fixed by the
definition; current target defense, typed resistance and immunity use
Foundation 37 damage rules. Recovery clamps to authorized maximums.

The trusted host supplies a positive, strictly increasing sequence per
generation. An accepted sequence is permanently retired in that lifetime
even if canceled or invalidated. Rejected requests do not retire a
sequence. Only one pending cast and one periodic sequence per skill ID
are allowed; no unbounded receipt ledger. Costs are validated both at
start and commit; HP costs must leave at least one HP. A cast costs
nothing until successful completion, even for an out-of-range or
controlled caster. Successful zero-damage casts still pay costs and
cooldown; active periodic cancellation never refunds. Cooldown begins
at commitment, not at request or initial pulse. Basic attacks pause
during pending casts and do not overlap successful cast completion
in the same tick. Zero-cast skills execute on the next paced tick.

The presence gate validates exact map, terrain, generation, owner lease,
opposing/friendly sides, leash and line of sight/range at start and
completion. Pulses revalidate these at execution and stop on invalid
membership, distance, or death; they use current mitigation. Already
committed pulses are not paused by subsequent attack blocking. Death
or departure retires pending and periodic references before the next
action; a replacement generation cannot inherit any skill state.
At most 128 cast/pulse actions are serviced per 25ms combat tick, with
rotating bounded work and no burst catch-up after a scheduler delay.
Skill events and resource/pending/pulse views are read-only projections
on the existing opt-in combat feed. The legacy synthetic wire encoder
remains unchanged; the host-only view does not imply production protocol
support.

Private SQL-backed acceptance scenarios exercise exact resource/cooldown
boundaries, 64-way catalog enrollment, repeated start/cancel/commit,
cancel versus commit races, typed immunity, capped recovery, periodic
pacing, range revalidation, departure/death and replacement isolation.
HP and MP remain transient and the SQL character row must be unchanged.
No production balance values, migrations, dependencies, client handlers,
reward/drop behavior, or live server performance claims are added.


## Foundation 39 — Opt-in generic monster combat AI

The modern runtime now offers an explicit in-process host policy for
a living, registered hostile monster generation. Nothing is enabled by
default. Only exact opposing combat handles expressly authorized by the
host may be considered (up to 16 per monster). Policy validation
requires a 100–5000ms monotonic decision interval, a 16–32 cell detection
radius, optional integer health/MP thresholds in basis points (zero
disables), and an explicit basic-attack fallback flag. Acquisition is
nearest authorized living target, with deterministic kind/ID tie-break;
a still-valid selected target is retained to avoid constant retargeting.
Same-world/map/terrain, exact membership/lease, spawn leash and living
generation are revalidated. No player AI or automatic global aggro.

The decision takes place after the existing combat skill commit and
before the ordinary basic-attack pass. It prefers useful self-recovery
of health below its threshold, then useful mana recovery below its
threshold, then a ready and affordable damage skill whose actual
range/line of sight is legal. Skill ranking uses current typed mitigation,
never choosing an immune or fully mitigated hit; higher useful damage,
shorter cast, then smaller skill ID break ties. A periodic skill is
ranked by one pulse rather than assuming future hits. Recovery must
produce a positive net resource benefit and no duplicate recovery pulse.
When a useful ready skill is out of reach, its reach directs the existing
bounded navigation engine. If no ready offensive skill is usable, the
policy may use the existing basic attack or wait. Attack blocking still
prevents new attacks, and this policy does not freeze movement.
Movement constraints, skill costs, cooldowns, hit checks, pulse pacing,
cancellation and death continue to be committed by Foundation 35–38
authoritative mechanisms. Zero-cast AI skills execute on the next
paced tick, not in the decision itself.

While AI is enabled, direct manual combat targeting/starting a cast on
that monster is rejected; the host can still authorize skills, cancel
and revoke targets, or disable AI. The automatic sequence uses the
existing per-generation monotonic ledger; disable/re-enable cannot reset
sequence, cooldown or spent resources. Disable cancels outstanding cast
and pulses, revoke cancels actions against the revoked exact target (and
all remaining actions if the last authorization is removed). Neither
refunds committed costs. Removed/dead targets cannot be struck, and a
replacement generation is never authorized by an old numeric ID.
A new monster generation starts disabled with no prior AI policy.
Losing every usable target cancels only a pending offensive cast.
Recovery already started continues. Committed damage pulses still
validate range and leash independently.

At most 64 AI decisions per 25ms combat tick, using the existing map
serialization and a separate rotating cursor. No extra actor tasks,
network handlers, SQL queries per decision or new production
dependencies. Each decision evaluates at most 16 exact targets and 16
authorized skills. Host-only diagnostics report last decision mode,
selected handle, authorization count, and last tick's decision, target,
skill and start counters; no new client encoding is introduced.

Private SQL-backed regression covers default-off/host-only activation,
64-way duplicate authorization and tick concurrency, recovery priority,
typed immunity, navigation, cooldown and replay, revocation, nearest and
sticky targets, fallback policy, departure/respawn and replacement.
A 261-actor synthetic SQL fixture mixes basic and skill-enabled actors
and checks the 64-decision cap, exact hit conservation, bounded
evaluations and service of every actor. The test prints elapsed time
for seven local ticks; this is a fixture observation, not a live
250-player capacity claim. Real production AI mapping, client protocol,
threat tables, PvP, group tactics and live server acceptance remain
separate work.

## Foundation 40.0 — isolated World process acceptance

The hosted .NET 11 Persistence probe starts a separate instance of its
executable in explicit host40 mode. It requires the existing per-run
LocalDB token, hosted runner guard, redirected configuration pipes,
private World mTLS identity and loopback authority. No production host,
launcher or database configuration changes. No combat or entity runtime.

Reuse 23–25 for live admission and TCP, 26–29 for existing character
bootstrap and validated map data (no creation), 30–33 for presence,
ordered updates, walks and durable close. Keep 34–39 independently tested.
The parent retains Login and passes three random one-use fixture tickets
through stdin. These synthetic frames exercise real World permits and
SQL ownership, not launcher credentials or retail client compatibility.

In both wire modes verify invalid input, one then two TCP clients, ordered
moves, reset, release, replay denial with a fresh permit, reconnection,
departure, stop with an active client, process exit and fresh SQL reads
before restoring the isolated fixture. Failure cleanup terminates the child.
Load measurements and representative multi-channel capacity remain open.

## Foundation 40.1 — optional local World host

Windows prerequisites are PowerShell 7.2+, the Windows PKI module, SQL Server
LocalDB (SqlLocalDB.exe), the SDK pinned in eng/dotnet11/global.json and
the Windows .NET 11 runtime. From the repository root, as a regular user:

```powershell
pwsh -NoProfile -File ./scripts/start-local-world.ps1 -Connections 6 -Mode check
pwsh -NoProfile -File ./scripts/start-local-world.ps1 -Connections 10 -Mode hold -Wire HTTP2
```

The second command holds two connected synthetic peers until Enter. The
2–250 setting bounds sockets, registered capacity and synthetic accounts.
It does not request that many clients. The default transport is GRPCWEB.
The script publishes the authority, NosGm.World.LocalHost and the separate
NosGM.LocalWorld.Probe under a unique temp directory. It does not replace
NosGm.World, change global.json or enable the hosted TestKit locally.
Local certificate generation uses the existing Windows certificate helper
without installing a trusted root. CI uses the managed bundle when hosted.
The private authority uses a 15-second World permit lifetime for this test.

Only loopback is used. The script creates a new GUID-named LocalDB instance.
World accepts a run identifier, limit and supervised pipes, never a database
connection string. It creates a random fresh catalog and deletes only that
catalog after reporting saved positions. The script removes its own instance
and temporary files on normal exit and handled failures. Hard termination
can leave disposable resources behind. Do not point this at production.
The host has only the World client role. The probe uses AuthBridge and Login
to request real tickets for invented identities and issue World permits.
No password or retail Launcher exchange is exercised.

The check requires refusal with missing configuration, unknown ticket denial,
session retention on second ticket consumption, refusal of missing, expired
and spent permits after real login registration, successful fresh permits,
two ordered peers, reset, reconnection with persistent position, SQL readback
and release on shutdown. Entry uses a synthetic account hint and slot zero.
Only the real authority and SQL ownership can grant access. The same World
entry frames are used on both sides of each permit check. No local ticket
ledger, combat, public listener or load claim. Foundation 40.2 will measure
10/50/250 synthetic clients separately from representative server acceptance.

## Foundation 40.2-A — ten active synthetic clients

Run from a Windows checkout with the prerequisites of 40.1:

```powershell
pwsh -NoProfile -File ./scripts/start-local-world.ps1 -Connections 10 -Mode load
```

Only load mode requires exactly ten slots. The original check and hold modes
remain independent. The real Login and World authority admit ten synthetic
accounts in sequence. Each round writes ten one-cell walks and requires each
socket to observe all ten exact moves in identical order. A slow round delays
the next one. Target one round per second for at least 300 seconds, with a
minimum of 270 complete rounds and no missed or duplicated frames. Four
different clients reset near minutes 1–4, await release, authenticate again
and rejoin at a nonzero position. Extra steps before resets and shutdown
ensure that stale spawn coordinates cannot satisfy the checkpoint check.
Require all ten SQL positions after drain and all fourteen exact releases.

Reports survive temporary database cleanup under $HOME/NosGM-Reports/<run>/.
summary.json includes nearest-rank p50/p95/p99 and maximum in milliseconds.
Login includes ticket binding, second consumption, registration and permit.
Entry includes TCP connect through arrival at all peers. Full round measures
the ten writes through validation of all 100 deliveries, not individual
packet latency. Reconnect includes departure, release, login and entry.
resources.csv contains per-interval CPU normalized to logical CPUs, working
set and private bytes for World, probe, authority and the SQL process identified
by the private catalog. Sampling is per round, not continuous. World allocation
and collection deltas cover the movement window. Partial failures inside the
run write passed=false. Startup failures or forced exits may leave no report.
The outer script must also exit successfully for cleanup to be confirmed.
These are single-map loopback regression observations without combat, not
production capacity evidence. 50, 100 and 250 clients are separate future runs.

## Foundation 40.2-A.1 — latency attribution for the ten-client run

Use the same load command and collect rounds.csv alongside summary.json
and resources.csv. The probe retains its existing delivery, SQL, release
and pacing assertions. It requires a complete trace, including exactly ten
accepted movement targets and broadcasts per round and sufficient TCP sends.
The host records only numeric timings and process counters in a bounded
262144-slot buffer enabled at the load handshake. No packet contents,
identities or credentials are recorded. A temporary binary trace is written
only after drain under the disposable executable directory. Overflow fails
the run. The extra buffer and timing work affect memory and CPU comparisons.

The probe joins the two Windows processes using Stopwatch timestamps.
Offsets are milliseconds from the start of a round except start_s (seconds
since the first round). write_ms includes packet preparation. first_read_ms
and last_read_ms mark probe observations after writes. world_first_rx_ms
and world_last_rx_ms are socket receive completions. world_last_send_ms is
the last observed socket send completion inside the window, possibly blank.
These are process observations, not isolated network propagation times.
reset_before_ms describes the preceding reconnection outside the round.

Stage columns are maximum event overlaps with the round in ms and must
not be summed. InputQueue includes pacing. RouteGate and StepGate measure
session semaphore waits. Route includes planning, MapLock the step lock,
Fanout projection publication, FeedQueue the map channel, Encode formatting,
OutputQueue the TCP queue, Send the socket write. Checkpoint includes EF,
SQL and authority confirmation. Heartbeat covers the lease RPC. Overlap
does not prove that a specific session waited on that particular save.
World GC pauses are observed between in-window samples at receive, send
and checkpoint completion. Worker availability and pending work are sampled,
not continuous. Probe GC is measured separately. The 100 ms slow flag is
diagnostic, not a new pass threshold. Compare slow windows with and without
checkpoints before changing scheduling, locking or durability.

## Foundation 40.2-A.2 — position checkpoint outside the session gate

The ten-peer trace showed every round above 100 ms waiting on the session
gate during a periodic checkpoint. Coordinates are now captured under the
gate and written outside it. Only one save is pending per session. Release
awaits it before the final save and before releasing the exact lease. A
rejected or failed save still closes the session. The SQL row lock, CAS and
authority confirmation are unchanged. Re-run the ten-peer load to measure
the effect; no improvement is claimed until then.

## Foundation 40.2-B — fifty synthetic clients

```powershell
pwsh -NoProfile -File ./scripts/start-local-world.ps1 -Connections 50 -Mode load
```

Load mode accepts 10 or 50. CI stays at 10. The timing buffer is sized from
the connection limit; at 50 it adds well over 100 MB to World memory, so do
not compare its memory figures with untraced runs. summary.json reports full
checkpoint, authority confirmation and remaining (EF/SQL) durations. The
per-round stage columns are still overlaps clipped to each round. No 50-peer
result is claimed until a report exists.

checkpointSqlMs is a residual including EF and commit overhead, not a SQL-only measurement. It has no independent timeline and is excluded from rounds.csv.

## Foundation 40.2-C — checkpoint SQL A/B

```powershell
pwsh -NoProfile -File ./scripts/start-local-world.ps1 -Connections 50 -Mode load
pwsh -NoProfile -File ./scripts/start-local-world.ps1 -Connections 50 -Mode load -SqlPooling
```

In 40.2-C the default was unpooled. See 40.2-D for current commands. summary.json
records sqlPooling, full open-and-begin and commit durations. Query and write
time is the unreported remainder; percentiles must not be subtracted. Pooled
SqlClient connections can keep the SERIALIZABLE isolation level of an earlier
transaction, so pooling is a lab measurement, not a production setting yet.

The probe checks the host pooling flag at the measurement handshake. Each run uses a fresh isolated catalog. The
open metric covers BeginTransaction including implicit connection opening.
Compare repeated runs in alternating order with the same client count.

## Foundation 40.2-D — pooled session isolation in the lab host

The 50-peer A/B pair showed checkpoint p50 falling from 61.7 to 3.2 ms with
pooling (one run each). The lab host now pools by default and restores READ
COMMITTED on every open, covering all SERIALIZABLE readers and writers.
Use -NoSqlPooling to compare. The previous -SqlPooling flag remains valid.
Both runs reset runtime isolation. Fixture setup and verification stay unpooled.
The dedicated regression reuses one private SQL session across commit,
rollback and explicit isolation changes. The base harness remains unpooled.

```powershell
pwsh -NoProfile -File ./scripts/start-local-world.ps1 -Connections 50 -Mode load -NoSqlPooling
pwsh -NoProfile -File ./scripts/start-local-world.ps1 -Connections 50 -Mode load
```

 CheckpointOpen includes the extra reset round
trip. Production World configuration is unchanged.

## Foundation 40.2-E — 100 local peers

```powershell
pwsh -NoProfile -File ./scripts/start-local-world.ps1 -Connections 100 -Mode load
```

Load accepts 10, 50 or 100. Persistence runs 10 and 100 separately on fresh
private instances. At 100 only, allow 128 queued packets per socket for the
100-message burst, retaining the 65536-byte cap. Each round checks 10000
ordered deliveries. Four reconnects require 104 releases and 100 final positions.
The private binary trace stores ordinary intervals in 17 bytes and telemetry
intervals in 37 bytes. Both buffers reject overflow. Export order groups by
record format, and the probe joins by timestamp. traceBytes and traceCounts
describe the exported file. Compare world_last_send_ms and last_read_ms
as separate observations, not a network latency estimate.
sqlWaitMs is the private instance delta for WRITELOG, LCK_M_* and PAGEIOLATCH_*
across measurement, excluding drain. Waits can overlap and include background
work. Counters are never cleared. This synthetic test does not establish
production capacity.

## Foundation 40.2-F — three channels on one SQL instance

```powershell
pwsh -NoProfile -File ./scripts/start-local-world.ps1 -Connections 10 -Mode load -Channels 3
pwsh -NoProfile -File ./scripts/start-local-world.ps1 -Connections 84 -Mode load -Channels 3
```

Run the 10-peer smoke first. Each channel is its own host process, database and
report folder (channel-1..3); LocalDB and the authority are shared. Separate
databases mean separate transaction logs, unlike one shared game database.
LocalDB has Express limits. sqlWaitMs, LocalDB and Authority figures are
instance- or process-wide and repeat in every report: do not add them up.
Persistence runs both three-channel cases after the single-channel checks.
Connections is per channel. The larger case exercises 252 synthetic clients.
Account, character and session ranges are disjoint per channel. cluster.json
sums channel deliveries, saved positions and releases only after checking at
least 295 seconds of common measurement time. Channel numbers are lab indices.
This does not exercise cross-channel transfers or shared-catalog contention.

Multichannel hosts pulse every 1750 ms instead of 1000 ms. At 252 clients
the former 1 s cadence alone would require 10080 entries per 40 s replay
window before checkpoint confirmations and logins. The authority retains
its 10000-entry bound and all validation. Checkpoint eligibility is still
evaluated on pulses so save cadence can differ from a single channel.

## Foundation 40.2-G.1 — local storage and worker diagnostics

Repeat the 3 x 84 load command from 40.2-F. Keep cluster.json plus
summary.json, rounds.csv, resources.csv and timeline.csv from each channel.
Only load mode measures these signals. Gameplay, SQL isolation, commit
durability and heartbeat timing are unchanged.

* sqlFiles uses database-local deltas from sys.dm_io_virtual_file_stats
  around measurement before drain. Each entry reports the drive prefix
  (or ?), type, writes, bytes, stallMs, meanWriteMs (null if no writes)
  and net size change in KiB. The drive letter does not identify hardware.
  A net size change does not count individual file growth events.
  sqlWaitMs remains instance-wide. Never sum it across channels.
* A dedicated thread submits one worker callback 100 ms after the previous
  callback completes. workerDispatchMs measures enqueue to callback, including
  scheduling effects. It can miss short stalls. An overlap does not prove cause.
* timeline.csv lists full intervals starting within the measured rounds,
  relative to the first round of that channel. CheckpointCommit is nested in
  Checkpoint. peakCheckpointStarts100ms uses fixed bins from the same origin.
  Per-round maxima are clipped to round boundaries. Zero dispatch overlaps
  means no sample intersected that round. firstWorldReceiveMs includes client
  scheduling and transport. The probe rejects missing worker, data or log
  coverage. No SQL counters are cleared and no full paths are exported.
* storage.json maps drive letters to Windows disk number, model and bus when available, without serial numbers.

## Foundation 40.2-G.2 — paced periodic positions (load only)

The private load host enables a budget per persistence scope before accepting
connections. Six slots bound concurrent periodic writes including synchronous
EF commits. A serialized starter targets an 8 ms gap between admissions
(timer resolution varies). These are experimental settings. Three hosts
can still have 18 periodic writes in progress against the same LocalDB.
No transaction or SQL timeout starts while waiting for a slot.

Each session still captures one position under its gate and owns the queued
task through completion. Closing waits for that task before the final dirty
write and exact release. Final saves bypass pacing. Row locks, lease checks,
rollback, failure handling and durability are unchanged. Queueing can delay
the next heartbeat and reduce checkpoint frequency. Monitor both before
considering wider use.

Repeat the G.1 command and compare checkpointQueueMs (also CheckpointQueue in
timeline.csv), checkpoint count, commit and dispatch tails, full rounds and
successful drain. Queue time is separate from checkpointMs. A short run with
fewer stalls does not establish causality or production capacity.

## Foundation 40.2-G.3 — continuous local soak

In PowerShell 7 on Windows with the same isolated LocalDB prerequisites:

```powershell
pwsh -NoProfile -File .\scripts\start-local-world.ps1 -Mode load -Channels 3 -Connections 84 -Soak
```

Only this topology accepts -Soak. Without it, load stays at five minutes.
The lab keeps the same authority, private databases and hosts for 1800 s.
Every minute except the last boundary, one peer per channel disconnects
abruptly and reconnects. Expect 29 reconnects, 113 releases and 84 verified
final SQL positions per channel. Require >=1795 s overlap and >=1620 rounds
per channel. The probe has 35 minutes and the supervisor 36 including drain.
CI keeps short runs and checks compact trace accounting in the 10-peer probe.

Keep cluster.json, storage.json and all channel reports. diagnostics.periods
groups rounds by start relative to the first round into six five-minute bins.
Any final position round belongs to the last bin. Input queue figures use
the maximum overlap per round. Pending work items are ThreadPool samples,
not a count of all Tasks. resources windows use the probe clock and include
private memory and OS thread changes. Shared processes must not be summed.
saves.csv uses anonymous ordinals in first-save order across reconnects.
Intervals span consecutive successful position saves inside the measured
round range, excluding drain. Idle or unchanged positions can widen gaps.

Soak retains the five-minute trace capacity. For Send, Encode, FeedQueue
and OutputQueue only, keep all events >=5 ms and every sixteenth faster
event. traceCounts includes omittedFastEvents. Delivery totals and ordering
are checked independently for every frame. Last send, GC observations and
delivery stage maxima are sampled in soak mode. InputQueue is fully recorded.
Overflow fails the run. Short runs retain all events. This is synthetic
loopback traffic with separate catalogs, not a production capacity test.

## Foundation 40.2-H — opt-in shared catalog

Run on Windows with the same private LocalDB prerequisites. Start with
the smoke test, then repeat with 84 peers per channel before adding -Soak.

```powershell
pwsh -NoProfile -File .\scripts\start-local-world.ps1 -Mode load -Channels 3 -Connections 10 -SharedCatalog
pwsh -NoProfile -File .\scripts\start-local-world.ps1 -Mode load -Channels 3 -Connections 84 -SharedCatalog
```

The switch requires three channels. The first host creates a fresh catalog
in the run-specific LocalDB instance and seeds all three disjoint account
and character batches. Followers wait for completed fixtures and require
the same catalog and row counts. Each host reads back only its own final
positions. The creator waits for both follower pools to clear before drop.
Without the switch the databases remain separate. No external SQL target
or database name is accepted.

Before measurement each host uses the authenticated World client against
another registered World ID and a live session. Require Conflict on a second
admission, a foreign lease confirmation inside the production row-locked
writer, and a foreign release. Verify unchanged SQL coordinates and then
exercise the original session. Only the local redirected pipe carries the
session to the checker. This probes ownership of an existing registration,
not replacement login policy or live channel transfer.

Check sharedCatalog in cluster.json and every summary. File I/O, wait deltas,
deadlocks and LocalDB metrics now cover a shared database or instance. Do
not sum them across hosts. Lock waits are cumulative worker time. A positive
deadlock delta fails the load. Null means the SQL performance counter was
unavailable or reset. These snapshots cover measurement before drain.
Independently, the creator starts an event_counter target on the private
instance before opening the fixture barrier. It checks a positive control
batch and counts xml_deadlock_report through all drains. Missing coverage,
dropped events or a nonzero cluster.json deadlocks count fail the run.
No event payload is exported. CI adds a five-minute 3 x 10 run.

### Foundation 40.3-A — single-character local handoff

Run `pwsh -NoProfile -File ./scripts/start-local-world.ps1 -Connections 6 -Mode transfer`
on Windows. The probe uses one synthetic character, two distinct loopback TCP
World registrations in one host process, one authority and a fresh private LocalDB.
The source seals after its first entry. Under the admission gate, transfer detaches
presence, drains any checkpoint, saves the last step and releases the exact lease
while retaining Login. Ordinary close still removes Login. Only after a successful
release and independent SQL readback does the destination open a 15-second,
single-claim window for that name and session. It requires a fresh authority
permit and checks the bootstrap before map subscription. The probe checks
source denial, replay denial, movement, final SQL position and session cleanup.

The local window remains an extra check in this scenario. Since 40.3-B the
authority also scopes the permit. A failed local claim is spent.

### Foundation 40.3-B — cross-process channel transfer and destination loss

```powershell
pwsh -NoProfile -File .\scripts\start-local-world.ps1 -Connections 6 -Mode handoff
```

This opt-in Windows check runs two loopback World processes with separate
caller instance IDs, one private authority and one disposable LocalDB catalog.
The supervisor starts the follower after the creator reports readiness. Only
the creator seeds and drops the schema. The connection limit is six per host.
Three synthetic characters participate. No client packet requests a transfer.

After the source detaches presence and confirms its last SQL write, the new
World-only BeginWorldTransfer RPC checks the exact lease, authenticated owner,
selected character and a different registered World in the same group. An
older authority cannot silently fall back to a generic preserved release.
Deploy the authority first. On failure or an ambiguous RPC the source stays
closed and waits for expiry where needed. There is no distributed transaction
between SQL and the authority.

The authority retains the character reservation for up to 15 seconds and
binds a new Login permit to that specific transfer and World registration.
A wrong destination or unscoped verification cannot consume it. Admission
claims the permit under the existing authority lock. The original character
must pass SQL ownership checks and exact binding again. Modern leases and
pending transfers reject replacement logins until release or expiry. Ordinary
legacy registrations keep their existing replacement policy.

The test transfers three accounts concurrently, admits two, confirms a new
position through an independent SQL connection and kills only its destination
child while the third handoff is pending. It checks denial of early takeover,
expiry of both kinds of ownership, automatic retirement by the authority,
fresh authentication, visible positions and final drain. The disposable
authority uses a 30-second session TTL for this scenario only (default 300).
The state tests also cover competing releases and claims, channel re-registration,
wrong group, stale owner and exact expiry using a controlled clock.

Recovery needs a new login and restores the last committed coordinates.
Movement after the last commit can be lost. The lab shares a World-role
certificate across processes. Caller IDs distinguish instances but do not
isolate a compromised role credential.

### Foundation 40.3-C — opt-in World heartbeat and automatic retirement

Run the same `-Connections 6 -Mode handoff` check as above. The two process
hosts opt in through RegisterLeasedWorld. The authenticated World owner
renews via PulseWorldServer every two seconds, even with zero players. A
single authority timer checks every second and authority calls enforce the
same monotonic eight-second deadline before accepting work. A local host
starts draining on rejection or after six seconds without a confirmed renewal.
These are pilot settings. A long machine pause can also expire a healthy host.

Retirement removes the channel from Login and fences the old World ID.
No admission, position confirmation, renewal or late unregister can use
that dead generation. Its characters remain reserved until the independent
session or pending transfer timeout, preventing early takeover. Recovery
requires fresh authentication. The authority keeps up to 65,536 leased
boot IDs in memory per lifetime and refuses additional leased generations
at the bound. Restarted processes must generate a new World ID. There is
no durable fencing across an authority restart. Deploy the authority first.
Legacy hosts keep permanent registration and callback routing. Leased hosts
use the modern admission path exclusively and do not publish callback routes.

The probe times removal through the Login list, transfer and live-session
expiry, and successful re-entry with movement. It starts a replacement on
the released channel, rejects stale calls and interrupts only the new
child's loopback TCP link to the authority. TLS remains end to end. After a
short cut an idle World must reconnect and survive a full lease. A sustained
cut must drain the child (expected exit 3) and remove it without a supervisor
unregister. The healthy source stays listed. These are synthetic checks on
one Windows runner. Authority restart, multi-machine partitions, real client
behavior and full server capacity remain unverified.

### Foundation 40.3-D — private authority restart with active players

On Windows with LocalDB, run `pwsh -NoProfile -File ./scripts/start-local-world.ps1 -Connections 6 -Mode authority`.
This opt-in scenario uses six synthetic fixtures, two leased World processes
with two active players each, and the same disposable SQL catalog across
the restart. A separate non-listening owner keeps the schema alive and
reads back positions independently. The .NET 11 Persistence job runs it
after the channel handoff check.

The supervisor starts one authority with a per-run Windows named object.
A second authority in the same scope must exit with code 4 even on a
different port. The authority publishes its random callback boot ID on
its private startup pipe. The supervisor passes that ID to the lab clients.
Authentication and ClusterCommunication check the optional RequestContext
field `authority_generation_id` after certificate and role validation.
In recovery mode a missing, malformed or stale ID yields Conflict before
state changes. Outside this mode, callers that omit the field remain
compatible. Deploy the updated authority first. The ID is a freshness
check, never a credential. mTLS, request replay protection, ticket binding,
one-use World permits and the existing checkpoint confirmation still apply.

The probe checks both movements in SQL, leaves a pending ticket and permit,
then requests abrupt termination of the owned authority only. Its replacement
reuses the endpoint and certificates with a fresh generation and empty
volatile state. New connections carrying the old generation must fail.
Both original Worlds must stop themselves with exit 3. The supervisor waits
for both exits and compares all stored positions before launching fresh
World IDs. It checks rejection of an old session and signs in one player at
a time with new credentials. Each observer verifies the restored position
and the next move. Shutdown checks final SQL, an empty channel list and
released sessions before removing the private database.

The three elapsed times start at the restart request. `readyMs` records
the new authority signal, `drainedMs` the observed two-process exit barrier
after rejection checks, and `reentryMs` the verification of all four fresh
sessions and movement. Only committed positions are guaranteed by the
test. The exclusion mechanism covers cooperating processes in this lab on
one Windows machine. It provides no distributed election or durable SQL
fence against independent supervisors. This scenario does not establish
production failover, client compatibility or player capacity.

### Foundation 40.3-E — three-channel recovery during a blocked SQL checkpoint

Use PowerShell 7 on Windows with the pinned SDK and LocalDB. The original
six-fixture authority check remains in Persistence. The GrpcLive job runs
the following additional checks in order, each with its own temporary
instance, certificates, catalog, authority and three leased Worlds.

```powershell
foreach ($clients in 10,50,252) {
    pwsh -NoProfile -File ./scripts/start-local-world.ps1 -Mode authority -Connections $clients
    if ($LASTEXITCODE -ne 0) { throw "Recovery failed at $clients" }
}
```

For these three cases the number is the total across all channels.
The probe submits every player to one queue with at most 12 sign-ins in
flight. Each lab World admits up to two concurrent account and character
preparations behind its TCP cap (at most 84 sockets per channel). Admission
waits expire after ten seconds. Selection and early closure return a slot
once. Drain verifies all slots returned. There is no retry of an uncertain
mutation and these controls do not change the default game hosts.

The independent catalog owner checks every player at (1,0), locks a row
in the private fixture and waits for SQL Server to report the real checkpoint
query blocked by that session after movement to (2,0). Only then does the
supervisor kill its authority and start a fresh generation. The catalog
releases its lock, all former Worlds must exit with code 3, and no position
may have changed. The probe checks every former session is absent and
tries a stale login on each replacement. Fresh sessions must see every
other character on their own map at (1,0) exactly once. A second channel
cannot admit a connected account. All peers check ordered movement to
(0,0), followed by full SQL readback, release and process cleanup.

Each successful wave prints a metric and writes `recovery.json` under
the displayed report directory. Times use the nearest-rank percentiles
already used by the load probe. `reentryMs` spans the restart request
through the first map frame for each client, including drain, checks and
new process startup. `queueMs` starts when the fresh wave is enqueued.
`serviceMs` starts at dispatch and ends at the first map frame.
`readyMs` and `drainedMs` use the restart request as their origin.
CPU milliseconds and sampled working set and private memory peaks cover
the fresh admission wave through membership and registration checks.
Samples include both endpoints and a 250 ms timer. Short peaks can be missed.
The data describes one synthetic recovery per size on one machine. It does
not measure steady capacity, independent client retries, distributed
failover, a crash after lease confirmation, or the complete game server.

## Foundation 41.0 — private TCP Login to World

This opt-in first-entry test puts a separate Login process between the
synthetic client and the existing authority. No public listener, default
launch path, production account, SCS endpoint or configuration change.
Use Windows, PowerShell 7.2+, the pinned SDK and SQL Server LocalDB, as in
40.1. Each execution owns a fresh three-account fixture and a private CA.

~~~powershell
foreach ($wire in "GRPCWEB","HTTP2") {
    pwsh -NoProfile -File ./scripts/start-local-world.ps1 -Mode login -Connections 3 -Wire $wire
    if ($LASTEXITCODE -ne 0) { throw "TCP Login failed on $wire" }
}
~~~

* CoreRuntime checks every split of a synthetic NoS0577 packet, size and
  format rejection, the one-request boundary, timeout and the critical
  write result. The shared LoadTest client codec sends no delimiter. The
  complete final 32-character field ends the frame. A second request in
  the same buffer is rejected. A later request cannot be dispatched.
* GrpcLive runs both wire modes. The supervisor supplies World fixture
  names and IDs through a private pipe and denies one fixture by policy.
  Only the Login child gets the Login role among its own credentials.
  The probe issues an invented AuthBridge ticket and observes the registry.
  It never registers the account or issues a World permit for this route.
* Login checks the version and first ticket consumption, applies the
  fixture policy and uses the authenticated channel list. The real
  WorldChannelList formatter supplies the slot pairs and padding. A
  failed local reply triggers bounded, exact-session compensation.
  A successful write means the socket accepted the bytes, not that
  the player has read them. An unreachable authority still has its TTLs.
* The client reads the endpoint and session from NsTeST. World uses the
  existing synthetic enter/select protocol with SQL ownership and a real
  one-use permit. Two peers verify movement and reentry after disconnect.
  Check unknown/duplicate tickets, wrong version, a denied fixture, a live
  account and loss of the private Login authority link. Verify final SQL
  position, exact session releases and both child exits.

This only accepts fresh NoS0577 tickets on loopback. It does not replace
the retail launcher, password flow, stable-ticket reselection, account
and penalty DAO policy, public Login executable or full game World.
The preceding recovery and load suites retain their original scope.
