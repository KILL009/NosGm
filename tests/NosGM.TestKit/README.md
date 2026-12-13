# NosGM TestKit (phases 1–5)

A standalone .NET 10 executable for repeatable, offline regression scenarios.
It compiles the existing production ticket store, permit store and parser
sources directly. No changes to the legacy solution, runtime routing, SQL
Server, SCS, gRPC, or client protocol are required. No third-party package or
game asset is introduced.

## Run

From the repository root, with the stable SDK specified in global.json:

    dotnet run --project tests/NosGM.TestKit/NosGM.TestKit.csproj -c Release

The same scenario runs twice, with singleton stores cleared between runs.
Both must match the committed semantic transcript. A failed assertion or
transcript mismatch exits nonzero. Synthetic account and token values are
never written to the transcript. The scenario uses the production wall clock
and a generous two-minute lease, not a virtual clock; expiry timing is not
tested here.

## What is covered

- Stable session ID across five modern ticket entries.
- One-use World permits, duplicate issue and invalid session rejection.
- Fresh permits for reselection, revoke/reissue and IP binding.
- 32 competing consume requests: exactly one can succeed.
- Cleanup of outstanding permits.

These are component-level scenarios of the legacy store implementation,
not end-to-end character reselection, socket reconnect, gRPC/SCS parity,
or production-capacity claims. They run in an isolated process; never
clear singleton stores in a running game server.

## Phase 2: packet replay (initial Login slice)

The same command now also runs the versioned
`Scenarios/login-packet-replay.json` fixture. The replay engine invokes the
linked production Login parser for NoS0576/NoS0577, comparing parsed
non-secret metadata or rejection codes against explicitly reviewed expected
results. It runs every case in both forward and reverse order, checks the
synthetic token and installation binding, and fails on the first mismatch.

The 36 cases include the terminal/embedded control-character regressions
from `scripts/verify-gameforge-login-parser-runtime.ps1`, malformed fields,
size and spacing boundaries, both supported headers, and all ten modern
parser country mappings. Existing production assembly checks remain in
place. The fixture is bounded and rejects unknown JSON properties,
duplicate IDs and unknown transformations.

Fixtures store named synthetic transformations only, not raw packet dumps.
No sockets, credentials, database, or server process are required. This is
parser-level replay, not encrypted TCP framing, world packet dispatch,
session replay, or a live client compatibility test.

## Phase 2B: World wire replay

The versioned `Scenarios/world-packet-replay.json` contains 15 synthetic
fixtures for the five requested packet families. Server output (c_info,
st, finit) runs through the linked production WorldCryptography.Encrypt
and the existing LoadTest World packet reader. The expected wire bytes
are committed independently as hex based on the length-prefixed,
complemented-byte framing contract. Every possible two-part split,
coalesced frames, bytewise delivery, and malformed reader framing are
checked. Client input (ncif and walk) uses the existing LoadTest encoder
and production WorldCryptography.Decrypt across all four session modes.
Production declarations for ncif and walk are checked for header, field
indexes and types.

The layouts follow Character.GenerateCInfo, Character.GenerateStatInfo,
Character.GenerateFinit, NcifPacketHandler, NcifPacket and WalkPacket.
The c_info and st field layouts are also guarded by the existing
scripts/verify-modern-official-packets.ps1; names and IDs in the new
fixtures are synthetic. finit is a friend-list packet used during world
startup, not proof that all map-entry packets arrived.

This is wire/component replay and declaration coverage. It does not
invoke live Character serializers, PacketFactory, movement, entity
lookup, database-backed friend lists or World handlers; those require
further integration scenarios. The legacy runtime remains untouched.

## Phase 3: World and channel scenarios

TestKit reuses the existing world-channel and client-region fixtures without
duplicating them. The Master packet formatter was extracted into the
dependency-free WorldChannelList class and is linked directly into TestKit.
The Master authorization check, lazy character DAO query, exact World ID
occupancy lookup and bounded logging remain in CommunicationService.
The original sort, hidden ACT4 channel 51, load formula and packet layout
are retained, including the fixed session offset and terminal sentinel.

Tests cover six existing fixtures in both orders, all 50 combinations of
ten regions and five character counts, and five visibility/load snapshots.
The actual ClientRegionMap is linked from Language.cs; the only test shim
is the unused Language singleton configuration value. No localization
singleton or server is initialized. Modern country mappings and alias
case/region binding are cross-checked against the production parser.
The snapshots do not exercise real registration, disconnect, database,
client delivery or the Login transport's mode-field formatting.
Existing session and packet replay tests continue to run.

## Phase 4: Movement and pathfinding

TestKit links the seven existing production Pathfinder source files, with
no runtime/project-target changes. The legacy PathFinderBenchmark also
uses the shared PathValidation helper to validate route endpoints, bounds,
adjacency, walkability, corner cutting and cycles, in addition to its
existing nonempty checks and diagnostics. Its measured concurrent elapsed
time now includes validation work; allocated bytes are measured before
validation. The moving-target measurement retains 20 route references
until validation. Treat these measurements as diagnostics, not historical
performance comparisons or hard latency gates.

The deterministic suite checks all 256 terrain values, 80 small seeded
forward/reverse cases against an independent Dijkstra oracle, 64 parallel
searches, 20 same-thread map changes, buffer growth, blocked and invalid
destinations, walk-packet target coordinates, diagonal corner rules, and
the legacy BestFirstSearch and BrushFire APIs. It compares shortest-path
cost rather than exact tie-breaking. BrushFire has different diagonal
semantics; this phase tests its current cost/trace contract, not A* parity.
The legacy benchmark retains its 100/500-agent batches and .NET Framework
production assembly reference.

These are isolated algorithm and route-following checks. They do not
execute WalkPacketHandler, Map.GetNextStep, actual movement ticks,
map transitions, live monster AI or anti-cheat. No claim is made that
player movement rejects intermediate walls; the current handler checks
the requested destination and advances via Map.GetNextStep. That needs
separate integration coverage. No game assets, dependencies or production
movement changes are introduced.

## Phase 5: Combat and BCard component scenarios

The existing primary and secondary damage tables are compiled directly.
Five playable classes and all 99 levels are checked against 990 closed-form
primary/secondary reference values, with 40 fixed golden values at four
levels. The independent oracle counts ten-level progressions directly
rather than reusing the production recurrence. Archer/Martial Artist
secondary bonuses occur at indices 4, 7, 11, 14, 17, 21, and so on;
indices 1 and positive multiples of ten do not grant that extra point. CombatRules extracts existing arithmetic
from DamageHelper and BattleEntity and the strict deadline comparison
used by Skill and CharacterSkill. The same code is linked in TestKit.
Tests cover player/nonplayer critical multipliers (including the existing
discontinuity at 100), monster level bonuses, BCard level scaling and
integer division, zero-divisor rejection, and fixed-clock skill/buff
deadline comparisons. BuffHelper classifications and the real
BCardPipelineMonitor counters are also checked, with isolated reset and
64 parallel writers.

This is an initial component slice, not a complete combat simulator.
It does not run CalculateDamage end-to-end, random hit/critical selection,
elemental resistance, skill dispatch, MP consumption, BCard handlers,
buff scheduling or PvP/monster AI. Existing arithmetic and wall-clock
semantics are retained; no balance changes are intended. Full combat
and virtual-time integration scenarios remain a separate follow-up.

## Phase 5B: Combat v2 component scenarios

TestKit exercises the production elemental advantage matrix, staged integer
truncation, resistance and fairy damage arithmetic, explicit probability
rolls (without changing the live RNG), MP discounts and debit semantics,
and the MPReduced handler's one-MP floor and retained periodic bonus.
The production buff-expiration callback is scheduled through the existing
Rx timer in World; the isolated test supplies a manual scheduler, checks
cancellation, removal-before-followup and guarded expiration, and uses
synthetic buff state. BCard classification is moved unchanged into its own
source file. The real dispatch helper invokes test callbacks and records
success, failure and missing-passive counters. Actual registry lookup,
missing-handler deduplication and logging remain in PluginFacility.

No game balance or security policy is intentionally changed. The existing
RNG draw order and probability comparisons are retained. This is component
coverage, not an end-to-end battle: live entity eligibility, MP shield/HP
conversion, all real BCard handler lifecycles, Rx cancellation in a live
server, buff stacking, network output and PvP/PvE remain integration work.

## Phase 5C: Combat v3 integration slice

The .NET 10 TestKit exercises the production PvE-world player-combat gate
for every declared map type and the shared HP/MP shield arithmetic,
including fractional shield conversion, notification counts and a composed
HP/MP consumption scenario. The existing safe-zone, faction, ownership,
map and session checks remain in BattleEntity.

The existing Windows solution-build job also runs
`scripts/verify-combat-integration-runtime.ps1` against the actual compiled
.NET Framework World assemblies. It constructs two synthetic MapMonster
objects and their real BattleEntity wrappers, calls damage/MP methods,
checks dead/self rejection, exercises HPMPHandler and Skill.CanBeUsed,
checks shared cast/per-target hit state, real AddBuff/GetBuff/RemoveBuff,
replacement timer disposal, and 64 concurrent invocations of the existing
persistent-effect last-trigger gate. It never starts World or a map, or
loads a database. The fixture supplies a resolved monster template/card;
empty buff cards are applied before adding passive entries for aggregation,
so no real asynchronous BCard dispatch is started by that test.

The legacy PvP world-mode predicate and shield operations are extracted
without intentionally changing behavior, including existing fractional
shield truncation. Live player-vs-player eligibility beyond that gate,
positive PvE attack selection and full CalculateDamage, packet handlers,
actual player-session shield notifications, asynchronous buff expiration
races, global handler registry and other executable BCard effects remain
integration gaps. The trigger gate rejects only the last trigger ID;
this is not a general replay cache or a claim of exactly-once delivery.

## Phase 6: Inventory and persistence, initial regression slice

TestKit links the real transaction outcome enum and the completion helper
used by TradeCommitDAO, checking all five results plus write/commit exception
propagation. The DAO retains its serializable transaction, application lock,
schema and ownership checks, operation ledger and disposal behavior.

The Windows build runs `scripts/verify-inventory-persistence-runtime.ps1`
against compiled game objects and mappers: duplicate UUID/slot rejection,
split/partial merge/full move, 64 competing inserts into one slot, real
trade planning with overflow stacks and gold/bank conservation, invalid
offers and full-inventory rejection without mutating live state, and
item/character DTO-to-EF-to-DTO round trips. The trade planner takes
characters and the configured gold limit instead of sessions; the live
caller still supplies the original values. Direct insertion now holds the
inventory monitor across the duplicate checks and insertion, and does not
mutate an existing item on a rejected insert. Packet notification stays
outside that newly introduced critical section.

No SQL server is contacted. The rollback tests cover rejected in-memory
plans and transaction completion decisions, not database durability or
actual SQL rollback, cross-process idempotency, crash recovery, or the
entire network exchange/character save pipeline. Direct concurrent
insertion is covered; general multi-operation inventory races remain
separate work. Only selected persisted fields are checked.

## Phase 6B: SQL Server trade integration

The existing Windows CI job runs `scripts/verify-trade-sql-integration.ps1`
against a new private SQL Server LocalDB instance and a fresh database.
The script requires a GitHub-hosted ephemeral runner, generates both names
from a GUID, copies only compiled DLLs into a temporary directory, and
writes a separate configuration using Windows integrated authentication.
The standalone .NET Framework harness rejects any connection that is not
exactly the generated LocalDB instance/database. It creates the production
EF model, seeds synthetic data and applies the existing TradeOperation
migration. It never starts World or uses server settings, secrets, or
player data. Cleanup drops only the generated database/instance.

The actual TradeCommitDAO is exercised for missing migration, ownership
conflict, atomic item insert/update/delete and wallet/bank writes,
same-operation retries, rollback on a SQL trigger fault at ledger insert
(after SaveChanges), eight concurrent calls sharing one OperationId, two
concurrent disjoint exchanges with bounded retries, and persistence after
stopping/restarting LocalDB and launching a new test process. Independent
ADO.NET reads verify exact rows, balances, conservation, audit entries and
the generated serial. No production DAO or transaction logic is changed.

Scope: LocalDB is the actual SQL Server engine but not a production
multi-channel topology. This tests the trade DAO, not full packet handling,
different OperationIds competing for the same inventory snapshot,
character-save races, distributed recovery, server crash at arbitrary
instructions, or 250-player performance. Restart is controlled, not a
forced crash. CI must actually run the suite; static review is not proof
of a successful SQL transaction test.

## Phase 6C: overlapping trades, character saves and abrupt client death

The Windows SQL harness first completes all Phase 6B checks, including the
controlled LocalDB restart, then runs five independent Phase 6C scenarios.
Each creates a fresh production EF schema and synthetic fixture in the
same validated, randomly named private LocalDB database. Failures are
collected across scenarios and make the job fail; they are not skipped
or converted into successes.

- Two distinct OperationIds attempt to split the same 100-unit stack
  into different recipients (60 and 70 units). Only one may commit.
  A stale retry must return Conflict; exact wallets, items and ledger
  cardinality are checked.
- Actual CharacterDAO.LoadById and InsertOrUpdateAsync are exercised
  with a fresh-save control, a concurrent trade/save race and a
  deterministic stale save after a trade. Accepted HP changes must not
  overwrite committed gold or bank balances; a rejected save must not
  partially update HP.
- Before commit, a test-only SQL trigger holds a transaction-owned
  application lock after item/wallet writes and ledger insertion. A
  separate connection observes the gate and the parent terminates only
  its own child process. The original state must recover and a retry
  must commit exactly once.
- After commit, the parent terminates its child after a local checkpoint
  but before the child returns. A retry must preserve the ledger,
  balances, items and generated serial.

These are strict regression tests, not fixes to the production DAO.
The current DAO does not compare all before-state fields and stale
character writes may overwrite balances; the corresponding checks may
intentionally expose real failures. A green run is required before
merging. A generic save Error with no mutation is treated as a rejected
save, not evidence of an explicit optimistic concurrency protocol.
Process termination is abrupt client death, not a SQL engine crash,
power loss or full server/network recovery. No production settings,
migrations, packages, real data or security guards are modified.

### Phase 6C remediation and remaining compatibility gates

Trade commits now lock both character rows in ID order, validate durable
before-wallet and item identity/quantity/type/slot/serial snapshots, reject
duplicate rows and occupied destinations, and conserve item amounts by VNum
and both currency totals. Only an operation ledger hit establishes an
idempotent result. Character DAO saves use a serializable transaction and
the same row-lock protocol with the last persisted wallet baseline carried
on CharacterDTO. A stale wallet write is rejected; an untracked existing
DTO can only save an unchanged wallet. Successful normal saves advance the
baseline, as do the reviewed atomic trade and bazaar apply paths. Additional
fixtures cover legitimate repeated wallet updates and invalid trade plans.

Audit limitations: the game server currently also mutates gold and items
in memory before a periodic save. Strict trade validation can reject a
legitimate but not-yet-persisted snapshot; do not bypass validation or
blindly flush stale inventories to solve this. BazaarListingLiveStateDAO
intentionally accepts a live gold snapshot that may differ from SQL; its
cross-process contract needs a separately designed compare-and-swap
protocol. The periodic inventory save is not one transaction with the
character save and may still race a successful exchange. Baselines compare
values, not a monotonic row version, so ABA and distributed session races
are not fully addressed. Mixed-version serialization, full gameplay,
inventory autosave overlap and remote bazaar listing require separate
integration coverage before release. The PR remains draft until these
compatibility gates and CI have been evaluated. No real database or data
migration is used for testing.

### Phase 6C compatibility gate (PR #292 follow-up)

The SQL runner preserves the original seven advanced scenarios and adds
four independent fixtures with the original bazaar listing migration and
production DAO/service binaries:

- A pending reward/stack increase is rejected as an unverified trade
  snapshot, then the actual character/item DAOs persist the legitimate
  changes on a fresh single-writer fixture and the same trade succeeds.
  This proves a controlled checkpoint sequence, **not** automatic
  reconciliation of pending World inventory changes.
- A deterministic periodic-save interleaving takes detached character
  and inventory snapshots, commits an item-only trade, then invokes the
  real character save and inventory bulk upsert. The exact durable
  state must survive. This is a strict regression gate for stale
  inventory replay; it may fail until the runtime save protocol is fixed.
- JSON-round-tripped listing plans exercise the same BazaarListingService
  used by the remote handler. Stale gold, missing source, changed stack
  quantity and distinct stale operations must be rejected. A legitimate
  durable listing preserves its original serial and is idempotent.
  The production live-state DAO now checks the durable row and wallet
  under its transaction and no longer materializes a missing item.
  This is a service/DTO test, not an end-to-end HTTP/cache/World test.
- Two separate private worker processes race distinct operation IDs
  using a start gate and the real TradeCommitDAO. Exactly one commits;
  the ledger, wallets and all items must match the winner. These workers
  emulate independent channels sharing SQL; they are not full World hosts.

Do not merge based only on successful synthetic DAO tests. Remaining
release blockers: a versioned authoritative checkpoint protocol for
unpersisted gains/spends/items, atomic periodic inventory and wallet
save including deletions and account warehouse ownership, and end-to-end
remote bazaar/World/channel tests. In particular the stricter listing
DAO rejects unpersisted sources until a safe checkpoint is available.
Do not bypass durable checks or reload a stale session as a fresh
baseline. The complete fix requires coordination of other inventory
writers (gift, shops, warehouse, item creation/deletion and bazaar).
No real SQL server or production data is used. New scenario failures
are aggregated and fail the existing Windows workflow.

### Phase 6C atomic checkpoint remediation (PR #292)

The stale periodic-write regression in the preceding run found the
persisted source stack restored from 90 to 100 after a completed trade.
This follow-up adds:

- An ID-bound SHA-256 optimistic comparison token over mapped persisted
  item fields. The mapper captures it when loading SQL rows; live DTO
  constructors retain it. Bulk and direct upserts compare it under
  serializable transactions and update locks. A loaded deleted identity
  cannot be reinserted by a stale DTO. Existing identical snapshots may
  be saved without changing economic values. The token is a content
  fingerprint, **not** a monotonic SQL rowversion or a session fence.
- CharacterDAO.SaveEconomyAsync atomically writes character/wallet,
  inventory rows and explicit versioned deletions, locking the account,
  its character rows and affected item keys. It rejects foreign account
  warehouse rows, stale ownership and occupied ordinary/warehouse slots.
- World captures the baseline on LoadInventory without deleting other
  characters' shared warehouse rows. Periodic save uses the checkpoint
  and no longer derives deletions from a fresh query of all SQL IDs.
  Exchange, modular bazaar and MVE2 use the checkpoint before committing
  or acknowledging a move. Successful trade and bazaar responses carry
  durable item versions; live baselines are updated only after success.
  An incomplete AlreadyCommitted response is not reapplied to memory.
- Parcel claim validates owner/template, serializes inventory access
  with the checkpoint and registers a durably saved parcel item before
  consuming mail. SQL tests retain the earlier 11 scenarios and add
  checkpoint/rollback/resurrection and shared-account warehouse tests.

Writer audit (source search and review, not proof of every runtime path):
periodic save, CharacterDAO, bulk/single item upserts, atomic trade and
modular bazaar DAOs, MVE2, gift claim, starter inventory creation,
family deposit/leadership transfer, shell/equipment options and legacy
bazaar handlers were inspected. The old OpenNos CBuy/CReg/CScalc handlers
are not included in the current Handler project. Active family warehouse
deposit and family leadership transfer still use separately authorized
direct writes; their complete source/destination and family-state
transaction remains an outstanding release gate. Legacy ID-only delete
APIs are not used by the new checkpoint; they are not versioned.
Equipment option tables and mail claim/cleanup are not included in the
wallet/item transaction.

Remaining limitations: content tokens cannot detect ABA with identical
state, legacy callers without a token and distributed session ownership
need a monotonic durable version/fencing protocol, and live gameplay
mutators do not all honor the same inventory monitor. Checkpointing all
live items before a trade/bazaar operation adds SQL work; measure latency,
deadlock retry behavior, large inventories and 250-player load before
release. These are not end-to-end World/channel/remote HTTP or family
warehouse tests. No production migration or actual database is used.
All earlier tests remain in place; keep the PR draft until the complete
suite and the outstanding compatibility/security gates are addressed.

### Phase 6D SQL rowversion, session fencing and family warehouse

Apply `Database/Migrations/20261212_EconomicConcurrency.sql` **only during
a coordinated maintenance window** after backup and with all World,
Master, and Bazaar writers stopped. The new EF model requires the
additive item rowversion and account generation columns. Do not run old
and new writers together; old code does not honor the fence. No automatic
migration, real server, or real data is used by this test suite.

The item snapshot token now includes SQL Server's generated rowversion.
A loaded token must match even if the item's mapped content is identical
again (ABA). Untracked legacy identical-content updates are not accepted
for existing rows belonging to an activated account. Legacy ID-only
deletes reject activated accounts and protected warehouse/bazaar types.
New identity insertion through the legacy starter-inventory API remains
a separate trust boundary and is not a fully fenced issuance protocol.

Account-scoped SQL epochs are incremented on authenticated character
selection. A newer selection fences checkpoints, wallet writes, trades,
modular listing/purchase/recollection/price changes, and family deposit
or leadership operations from the earlier session. Generic DTO loads
do not acquire epochs. Epoch zero is permitted only for accounts never
activated by a fenced World. An epoch is a concurrency token, not a
secret or substitute for the authenticated internal transport.
This is not a complete distributed lease or logout/reconnect protocol:
the prior session can remain connected and make in-memory changes; its
covered persistence operations are rejected. An abandoned selection
can supersede the old session before World initialization finishes.
Wallet value comparisons within the same epoch still need a dedicated
monotonic wallet revision; item rowversion does not solve wallet ABA.
Offline/admin wallet writers and creation/recovery paths need explicit
authority contracts before production rollout.

Family deposit locks the durable family row, checks membership/permission,
source identity, tradability, binding, expiration and available stash
slot, and atomically transfers or splits the source into an empty family
slot. Occupied-slot merging, withdrawal, family disband and all live
cache behavior remain release gates. Leadership transfer writes both
roles and every existing warehouse owner in one transaction. Generic
family-head changes and generic item mutations of family rows cannot
bypass these operations. Cross-channel family refresh follows commit;
it is not part of the database transaction.

The 13 existing advanced SQL scenarios are retained. Four additional
scenarios exercise rowversion ABA and migration reapplication, session
rollover in an independent worker process (including fenced legacy
writes and valid new-session trade), family deposit and leadership
rollback, and checkpoint latency at 3/40/100 rows. Each performance
size includes a warm-up and eight measured samples with median and
maximum logged in milliseconds. This does not establish a production
latency SLA or capacity for 250 players. The checkpoint still locks,
loads and reloads rows individually, so SQL round trips grow with
inventory size. Measure contention, deadlocks and remote database
latency under full World load before tuning.

Remaining mandatory gates before merge: validate the new CI run, test
migration against a copy of the pre-change schema, cover full World
session acquisition/disconnect/reconnect and authenticated remote HTTP
calls, complete wallet revision/issuance/warehouse withdrawal and
disband semantics, verify legacy/admin compatibility and run sustained
multichannel load tests. No test is removed or weakened. Keep PR #292
draft until the outstanding gates are explicitly resolved.

### Hosted LocalDB sector-size preflight

The Windows runner previously failed to initialize SQL Server 2019
LocalDB with error 5178 (4 KiB master/log files on an 8 KiB volume).
The isolated harness now queries real Windows storage geometry through
a directory handle before creating the private instance. The classifier
accepts only 512- or 4096-byte logical, atomicity, performance and
effective sectors, and self-tests those cases plus rejection of 8192
and unknown sizes. A compatible native instance directory is unchanged.

On incompatible storage, the harness allocates a fresh token-scoped
directory on compatible runner temporary storage, or a disposable
4 GiB virtual disk when necessary. The VHDX explicitly requests 512-byte
logical and 4096-byte physical sectors; an OS-native classic VHD
creation fallback is available if Hyper-V creation is unavailable.
It validates the exact newly mounted image, refuses preexisting,
boot/system or non-RAW disks, formats only that private disk, and checks
the resulting volume geometry. A junction redirects only the randomly
named private LocalDB directory; the directory handle is checked again
to prove that the redirection actually reaches compatible storage.

Every startup/recovery still requires a real SQL connection to master
and IsLocalDB=1. System database file directories and SQL default
data/log directories must also pass geometry validation. Existing
connection-string checks, three bounded startup attempts, process
restart, run/verify/advanced probes and synthetic database checks remain.
The failure path must not skip tests, switch to a shared/default server,
or delete/mount any existing disk. Cleanup removes the private instance,
then only its own junction/image/directory; it refuses to detach storage
if the private instance survives. No registry or host driver changes,
reboot, production data, or real server credentials are used.
The fallback depends on runner privileges and support for private
virtual disks/junctions; failure is explicit, not a passing check.
A compatible-runner pass alone does not prove the 8 KiB redirection path.

Reference: https://learn.microsoft.com/en-us/troubleshoot/sql/database-engine/database-file-operations/troubleshoot-os-4kb-disk-sector-size

### Economic persistence optimization

Checkpoint item reads/locks and post-save durable reads are chunked at
256 IDs. Every supplied baseline is still checked under the serializable
transaction, including unchanged rows. Identical mapped content with a
valid serial is not rewritten. Missing identities and stale deletes
continue to fail closed. The final tracked EF writes remain individual
changed-row writes rather than a new bulk SQL mutation implementation.
This changes query shape, not transaction isolation or durability.

Apply the new additive `Database/Migrations/20261212_WalletRevision.sql`
after the economic concurrency migration and before deploying updated
binaries. It installs a database-managed bigint revision on Character
that advances when Gold or GoldBank changes, including raw SQL writers.
Loaded character checkpoints compare the revision and publish the actual
committed value. Fenced trade/bazaar plans carry before/after revisions.
Legacy epoch-zero plan compatibility still accepts absent revisions;
this is not a substitute for completing legacy writer authorization.
The private fixture applies the wallet migration and tests ABA,
reapplication, and unchanged inventory versions.

The family DAO supports version-checked withdrawal into a validated
empty base-inventory slot. The existing f_withdraw and f_deposit packet
handlers are disabled stubs; do not activate them without validating
client interaction authorization, capacity, packet responses and
multichannel cache refresh. Family dismissal now requires the current
head and an empty warehouse and performs membership/departure and
family/log deletion in one transaction. Generic family/head deletion
cannot bypass the new route. Occupied-slot stacking, complete withdrawal
packet integration, family gameplay compatibility and real World
multichannel tests remain release gates.

All 17 advanced scenarios remain, plus three additional cases:
wallet ABA, differential no-op rowversion preservation, and concurrent
checkpoint conservation. The family scenario retains earlier assertions
and adds partial/full withdrawal, denial cases and empty dismissal.
The single-worker benchmark retains 3/40/100 rows, 8 measured iterations
each, and logs the comparison against historical LocalDB medians
28.93/186.68/550.87 ms. A new 4-worker, 40-row, 8-iteration fixture
reports 32 commits, median, p95, maximum and throughput, and verifies
gold/quantity conservation. Runner hardware can differ; these comparisons
are indicative, not a controlled same-runner A/B or a 250-player test.
The actual new measurements must be read from CI before asserting
speedups. Keep the PR draft and do not deploy until validated.

### Economic persistence concurrency 2.0

The previous optimized run passed 19/20 advanced cases and reduced
single-worker medians to 22.26/33.71/47.58 ms at 3/40/100 rows. Three
workers failed in the four-worker case. The prior logs recorded only
SaveResult.Error, not the SQL exception, so the historical root cause
is unconfirmed; broad serializable scans and inconsistent acquisition
order are investigated, not assumed proven.

Apply `Database/Migrations/20261212_EconomyLockIndexes.sql` after the
economic concurrency and wallet revision migrations before deploying.
The two additive, nonunique indexes support account-scoped character
range locks and owner/type/slot covering seeks. The checkpoint now uses
bounded tracked primary-key seeks for items, indexed slot checks and
bounded nontracking durable reads. Account locks precede character
locks; two-party trades acquire accounts and characters in sorted order.
The session fence revalidates account ownership after locking. The
existing serializable isolation, missing-key protection, item/wallet
versions, slot collision checks and family protections remain unchanged.

Only SQL error 1205 before commit is automatically retried: the database
has chosen a deadlock victim and rolled its transaction back. Up to five
attempts use a fresh context and transaction, the original snapshots,
and bounded exponential delay with jitter. Validation failures, SQL
timeouts, network/connection errors, other SQL errors, exceptions during
commit or after commit never cause automatic replay. No rebase on a
fresh wallet or item version is permitted. This retry policy applies to
the atomic checkpoint; other writers retain their existing policies.
All failures report the checkpoint phase and SQL number through the
production logger. The private fixture now configures that logger.

The fixture retains all 20 scenarios and adds a real two-connection
deadlock test: a low-priority checkpoint victim must retry and commit
its wallet and item delta exactly once; a private Extended Events
session must capture the actual deadlock graph. The concurrent scenario
now uses 4/8/16/32 independent synthetic accounts, 40 rows per worker,
8 commits per worker (480 measured checkpoints if every scale succeeds).
It verifies per-owner inventory and wallet totals, unchanged bank,
global conservation, p50/p95/max, throughput, and bounded lock-wait
sampling. Deadlock events are collected only on the disposable LocalDB
instance. Failed levels fail CI rather than dropping samples or relaxing
the assertions. Earlier 3/40/100 single-worker benchmark is retained.
New metrics must be obtained from the exact commit's CI logs; different
hosted runners and fixture sizes limit comparability. These are not
full World server or 250-player load tests. Other legacy writers still
require integration/ordering review. Keep draft until all gates pass.

### Economic persistence optimization 3.0

The previous 2.0 CI run passed 21/21 advanced SQL scenarios and all 480
concurrent checkpoints. At 4/8/16/32 workers the p95 was
93.91/233.75/439.65/903.64 ms and observed throughput was
53.31/55.83/61.97/56.67 TPS. The 32-worker run sampled up to 29 blocked
requests. Single-worker medians were 20.14/29.42/47.11 ms for 3/40/100
items. Retain these as historical, not controlled same-host A/B results.

The production atomic checkpoint now acquires a FIFO, process-local
adaptive permit **before** opening its SQL context. The initial limit
is four, with a minimum of two and a hard ceiling of eight. Service
latency and observed deadlocks/lock timeouts reduce the ceiling;
24 healthy completions under demand can increase it by one. The
100 ms service target is an initial tuning hypothesis, not an SLA.
No queued checkpoint is accepted as committed, dropped, or rebased.
Waiters retain their original snapshots; the existing database
session fence, wallet/item revisions, serializable transaction and
1205-only precommit retry policy still decide correctness. A permit
is retained through retries; no uncertain commit is replayed.
Queue length, wait/service times and adaptive limit are observable;
aggregate production logs contain no balances or connection strings.

World retains its two-minute periodic save timer but spreads a sweep
in waves of at most eight across a 30-second window with a small
channel phase offset. Overlapping periodic ticks coalesce while an
existing sweep is active; explicit sweeps wait and run without
staggering. Shutdown skips pacing delays. Disconnect events retain
their direct save route. Full-character ancillary saves have a
separate eight-permit cap and fixed account-stripe serialization;
there is no recursive acquisition of the atomic checkpoint gate.
An event failure does not stop dispatch of later sweep waves.
A coalesced timer tick is not a guarantee of persistence for every
live mutation; failed saves and disconnect behavior remain release
gates, as do equipment option, mail, and family packet integration.

The initial locked account query now checks the session generation
and wallet-revision trigger together. The existing locked account-owner
range and character association validation remain, avoiding the
duplicate session lookup without weakening the fence. No production
pool settings, credentials or connection lifetimes are changed:
contexts still open/dispose per attempt. The private SQL harness keeps
pooling disabled, so its observed sessions cannot size a live pool.
Admission is per process, not a cluster-wide capacity guarantee.

All 21 prior advanced cases remain, including the unpaced 4/8/16/32
worker scenario (now subject to production admission). Two new cases
exercise the actual adaptive gate and shared stagger math, and
run 64/128/250 distinct fenced synthetic SQL accounts with 40 objects
each. Each level performs an initial burst plus three staggered
rounds using an accelerated 15-second interval: 256/512/1000 commits,
1768 total if all complete, approximately one minute per level.
Per-player wallets, wallet revisions, bank balances, item identities,
quantities and global totals are asserted. The fixture reports
submit-to-commit p50/p95/p99/max, due-to-commit p95/p99, wall-clock TPS
(including scheduled idle time), EF command count and commands per
commit, admission wait, limit changes, pressure events, sampled
active/queued requests and SQL sessions/locks. Diagnostic collection
runs only on the disposable instance. These are synthetic checkpoint
workloads, not 250 connected World clients or a long-duration soak.

No additional database migration is required by 3.0. The three
previous economic migrations are still required. CI must validate
all new and retained tests before the draft can be considered for
merge; evaluate the gate's effects on the intentionally unpaced
benchmarks and actual multi-channel workloads before tuning.
Full World, real pool/network, family operations, failure recovery,
and longer 250-player mixed workload remain release gates.

### Economic persistence optimization 4.0

The 3.0 CI run passed 23 advanced cases and 2,248 load checkpoints.
The 128-player submit-to-commit p99 was 2,234.25 ms; the 250-player
due-to-commit p99 was 6,426.44 ms. The old fixture started each async
delegate while enumerating the remaining delegates; synchronous EF
work could therefore delay later submissions. The controller also
remained at two permits during the sustained scenarios. These are
plausible contributors, not a proven attribution of the historical
outliers. Re-measure using the actual start barrier and phase metrics.
Comparisons across hosted runners are indicative, not controlled
same-host experiments.

The adaptive gate retains FIFO, the 2/4/8 min/initial/max limits and
the 1205-only safe retry policy. It now responds immediately to
explicit SQL pressure, dampens isolated slow successes, applies
completion-count hysteresis and can recover on healthy saturation
even without an accumulated queue. A fully drained gate idle for
five seconds can restore its baseline four permits and reset the
latency estimator. No SQL locks, monotonic revisions, item snapshot
validation, or commit-acknowledgement rules are relaxed.

The retained 64/128/250-player test now registers all delegates behind
an asynchronous start barrier. Per-checkpoint p50/p95/p99/max timings
separate scheduled-to-submit dispatch delay, FIFO admission wait,
admission continuation overhead, context opening (including beginning
the transaction), SQL transaction duration, cumulative attempt
duration and retry-inclusive service, plus submit/due-to-commit.
Failed attempts include rollback/disposal overhead where applicable;
the intervals are not mutually exclusive and must not be summed.
This is not a guarantee of simultaneous CPU execution.

The ordinary unpooled SQL suite retains all 23 cases and adds a 24th
mixed-cycle smoke test on four real synthetic accounts. New
`MixedEconomySoak.cs` exercises 250 fenced accounts (125 independent
pairs), 40 objects per player, and 30-second staggered cycles. Each
pair commits both players' checkpoints, with rotating trade and
complete bazaar listing/purchase/recollection cycles. Synthetic
reward faucets (+1000 gold and one item per checkpoint) and standard
bazaar tax sinks (500 listing + 10 sale) are accounted for explicitly.
Every wallet, bank balance, revision, item identity, quantity,
serial, rowversion, operation ledger and absence of orphan bazaar
rows is verified. No test retries ambiguous failures or silently
skips a scheduled operation. Market operations use real production
DAOs, capped at two concurrent pair cycles in the harness; this cap
does not change production trade/bazaar behavior.

Windows build retains every earlier check. After it passes, four
independent GitHub-hosted jobs use the exact compiled DLL artifact:
5 min unpooled, 5 min pooled, 15 min pooled and 30 min pooled. They run
actual timed windows (10/30/60 rounds, respectively), then drain and
verify. The five-minute jobs are comparable workloads on separate
runners, not a controlled same-host A/B test. The longer pooled jobs
are soak tests, not a comparison with unpooled at each duration.
Only PR #292 and manual workflow dispatch run the expensive jobs.
The regular 15-minute SQL step remains unchanged in timeout and
pooling policy; long jobs have separate timeouts.

The harness only accepts the existing random GUID LocalDB instance
and database, integrated authentication, and explicit soak modes.
Pooling is opt-in only for these modes, min 0/max 16, 30-second
connection timeout. The standard suite remains unpooled. Cleanup
uses an unpooled master connection and clears pools only in its own
private executable process. No production configuration changes.
Reports include EF opens, distinct observed client connection IDs
(not guaranteed physical connection counts), SQL sessions/lock
samples, commands/operation, TPS, per-operation latencies,
checkpoint retry counts and gate changes. Each long job runs on a
separate disposable runner and cleans its own instance.

No new migrations are needed; existing economic migrations and
production bazaar ledgers are used. All new metrics and correctness
claims require actual CI logs. This workload is DAO-level synthetic
traffic, not 250 connected World clients, live HTTP bazaar or a
distributed production SQL pool. Full World/multichannel, family
packets, failure recovery, production deployment and real-client
load remain release gates. Do not merge until reviewed.


#### CI evidence: 250-player mixed economy, December 12, 2026

Source commit: `f2f55def5a8ad3e518a2e14de397efd35a093950`.
[Windows CI run 49053847432](https://github.com/KILL009/NosGm/actions/runs/49053847432)
passed all 24 advanced SQL scenarios and both bridge builds. Three
independent mixed workload jobs passed exact conservation; the 5-minute
pooled job failed before workload startup, after LocalDB creation/start
failed on a runner with 8192-byte native sectors. This is not an economic
failure, nor does it count as a successful run.

| Workload (250 accounts) | Checkpoints | Trades | Listings | Purchases | Recollections | Total | TPS |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| [5 min unpooled](https://github.com/KILL009/NosGm/actions/runs/49053847432/job/150891774093) | 2500 | 125 | 125 | 125 | 125 | 3000 | 10.00 |
| [15 min pooled](https://github.com/KILL009/NosGm/actions/runs/49053847432/job/150891774117) | 7500 | 375 | 375 | 375 | 375 | 9000 | 10.00 |
| [30 min pooled](https://github.com/KILL009/NosGm/actions/runs/49053847432/job/150891774137) | 15000 | 750 | 750 | 750 | 750 | 18000 | 10.00 |
| Total across successful jobs | 25000 | 1250 | 1250 | 1250 | 1250 | 30000 | N/A |

| Metric (ms unless count) | 5 min unpooled | 15 min pooled | 30 min pooled |
| --- | ---: | ---: | ---: |
| Submit-to-commit p50 | 16.16 | 26.96 | 24.48 |
| Submit-to-commit p95 | 43.01 | 69.83 | 61.87 |
| Submit-to-commit p99 | 547.08 | 144.71 | 77.52 |
| Due-to-commit p99 | 885.66 | 220.41 | 142.92 |
| Admission p99 | 188.86 | 0.01 | 0.01 |
| Context open p99 | 3.12 | 1.17 | 1.15 |
| SQL transaction p99 | 200.02 | 78.37 | 68.45 |
| Maximum queued | 7 | 8 | 5 |
| Maximum blocked SQL requests | 2 | 2 | 1 |
| EF opens | 3500 | 10500 | 21000 |
| Distinct observed client connection IDs | 3500 | 3 | 3 |
| SQL commands | 37250 | 111750 | 223500 |
| Deadlock graphs / error 1205 | 0 / 0 | 0 / 0 | 0 / 0 |

All successful jobs passed exact per-owner and global gold, bank, item,
revision and ledger conservation, including the explicit faucet/sink
accounting. No orphan bazaar rows or extra operations were accepted.
The observed p99 difference (547.08 to 77.52 ms, 85.83% lower) is
descriptive, not a controlled pooling experiment: runner and duration
differ. Ten TPS is the configured workload rate, not maximum capacity.
The 30-minute job measured 1800.01 seconds, 15000 checkpoint attempts
for 15000 commits and a maximum submit-to-commit latency of 1362.51 ms.
No claim of production World capacity follows from these DAO tests.

[Failed 5-minute pooled job](https://github.com/KILL009/NosGm/actions/runs/49053847432/job/150891774124):
the compatible-storage junction pointed to a generic leaf named
`instance`, and LocalDB printed that name instead of the expected
private token. This is a suspected contributor, not a proven engine
root cause. The staged infrastructure correction
(`eebad9a2ea14b7e4a0bd8dcd0ccb20cd3cb38626`) preserves the private name
on redirected storage, checks registration and junction identity,
adds bounded startup/readiness/cleanup retries and private diagnostics.
It never recreates a database during recovery or retries economic
failures. A fresh full PR run must pass all 24 advanced cases and all
four soak jobs, especially the 5-minute pooled case. Validation of
the redirected-storage path itself requires a runner that actually
uses it; a native-storage pass alone does not prove that path fixed.
Keep the PR draft and unmerged pending review.


#### LocalDB infrastructure reliability 2.0

The [new 5-minute unpooled job](https://github.com/KILL009/NosGm/actions/runs/49059594632/job/150910731719)
and [5-minute pooled job](https://github.com/KILL009/NosGm/actions/runs/49059594632/job/150910731728)
on commit `cb989602f9c27ca2c14032cebc6df7171e8eb4f5` each completed
2,500 checkpoints and 125 of each trade/listing/purchase/recollection,
3,000 operations per job, at 10.00 TPS with exact economic conservation.
Including the previous 30,000, the five verified successful jobs total
36,000 operations (30,000 checkpoints, 1,500 each of the four market
operations), 60 minutes of independent 250-account workloads. The
intentional deadlock in the separate rollback scenario is not counted
as a soak failure; all five successful soaks reported zero deadlock
graphs and zero SQL error 1205 events.

| Metric | New 5 min unpooled | New 5 min pooled |
| --- | ---: | ---: |
| Submit-to-commit p50 / p95 / p99 (ms) | 25.18 / 63.52 / 390.92 | 18.05 / 52.91 / 834.23 |
| Dispatch p99 (ms) | 184.36 | 540.53 |
| Admission p99 (ms) | 81.28 | 597.54 |
| Admission continuation p99 (ms) | 0.05 | 0.04 |
| Context-open p99 (ms) | 4.54 | 1.33 |
| SQL transaction p99 (ms) | 216.26 | 302.15 |
| Due-to-commit p99 (ms) | 535.57 | 1128.85 |
| Max queued / active / SQL sessions | 6 / 2 / 3 | 9 / 2 / 3 |
| EF opens / distinct client connection IDs | 3500 / 3500 | 3500 / 3 |
| Max blocked SQL requests | 1 | 2 |

The pooled run had lower typical latency and connection-open p99, but
higher tail latency. Both runs observed one gate decrease and no
increases. The high dispatch and admission percentiles and the
two-active-permit peak suggest scheduling/admission pressure and slow
SQL operations, not connection opening alone. Percentiles describe
different samples and cannot be added or attributed causally. Runners
differ. The earlier 15/30-minute pooled p99 values of 144.71/77.52 ms
show the tail is variable. New post-run round summaries and top ten
submit-tail samples correlate existing dispatch, admission, context,
transaction, and service timings without changing workload, production
gate behavior, or retry policies.

The [failed 15-minute job](https://github.com/KILL009/NosGm/actions/runs/49059594632/job/150910731702)
now reports the correct private name and 4 KB redirected geometry, but
the engine logs prove SQL errors 17204/5120 and OS error 5 (Access is
denied) opening both master.mdf and mastlog.ldf on the runner temp
volume. The engine log itself was writable. The exact underlying
ACL/filesystem reason is not yet proven. Four startup attempts failed
before any workload. The original native user-profile default paths
also remain unsuitable on an 8 KB runner.

Reliability 2.0 selects an exclusively owned private NTFS VHDX (or the
existing guarded private VHD fallback when Hyper-V creation is
unavailable) for incompatible native storage, with validated sector
geometry and disk identity. Explicit access for the current LocalDB
owner SID is scoped to the newly created backing directory and known
system files only; never grant permissions on shared directories,
modify a global registry key, or touch a physical disk. Probe actual
read/write access and collect private ACL/attribute diagnostics. Only
before the economic database exists and after verified private stop
may known system-file access be repaired; failed probes remain failed.

The harness now obtains the verified private master directory from
SQL and independently validates it before explicitly creating the
synthetic database data/log files there. The EF6 production store
model still generates all schema DDL; all migrations, 24 advanced
scenarios, mixed soak modes, conservation checks, and production
Antidupe safeguards are retained. Default paths are still measured;
in the redirected case they are not used for fixture creation. Verify
exact physical placement of both created files. No production SQL
configuration, pool sizing, adaptive gate or checkpoint scheduling
changes. No real database is involved. A native 4 KB pass does not
prove the 8 KB redirection path; require evidence from an incompatible
runner and fail closed if private storage or access cannot be verified.


#### Second 30-minute pooled soak: cumulative evidence

The [second 30-minute pooled job](https://github.com/KILL009/NosGm/actions/runs/49059594632/job/150910731676)
on commit `cb989602f9c27ca2c14032cebc6df7171e8eb4f5` completed 250
synthetic accounts, 60 rounds, 1800.00 seconds, 15,000 checkpoints and
750 each of trades, listings, purchases and recollections: 18,000
operations at 10.00 TPS with exact economic conservation. The runner
used native compatible 4 KB storage, not the new private disk path.

| Metric | First 30 min pooled | Second 30 min pooled |
| --- | ---: | ---: |
| Submit-to-commit p50 (ms) | 24.48 | 25.20 |
| Submit-to-commit p95 (ms) | 61.87 | 68.45 |
| Submit-to-commit p99 (ms) | 77.52 | 84.12 |
| Submit-to-commit max (ms) | 1362.51 | 1343.47 |
| Due-to-commit p99 (ms) | 142.92 | 157.70 |
| Dispatch p99 (ms) | 75.58 | 81.76 |
| Admission p99 (ms) | 0.01 | 0.00 |
| Admission max (ms) | 1252.26 | 1254.09 |
| Context-open p99 (ms) | 1.15 | 1.05 |
| SQL transaction p99 (ms) | 68.45 | 76.34 |
| Max queued / active / SQL sessions | 5 / 2 / 3 | 7 / 2 / 3 |
| EF opens / distinct observed client IDs | 21000 / 3 | 21000 / 3 |
| SQL commands | 223500 | 223500 |
| Checkpoint attempts / commits | 15000 / 15000 | 15000 / 15000 |
| Deadlock graphs / SQL 1205 | 0 / 0 | 0 / 0 |

Across six successful independent soaks on the two earlier commits:
54,000 economic operations, 45,000 checkpoints and 2,250 each of
trades, listings, purchases and recollections, representing 90
cumulative minutes of 250-account workloads, all passing exact
conservation. Failed startup jobs are excluded, not counted as
successful tests. The two 30-minute runs alone account for 36,000
operations. These observations support repeatability of the economic
workload, not an SLA or proof of maximum production capacity; there
are still occasional >1 second outliers. The previous PR matrix
failed overall due to the 15-minute LocalDB infrastructure failure,
even though the duplicate non-soak Windows workflow passed.

The Reliability 2.0 patch must pass the full PR matrix again. Require
actual evidence of successful redirected private-disk startup,
system and fixture file placement and cleanup on an incompatible
8192-byte runner; native 4 KB passes cannot certify that path. Review
the new round/tail correlation logs before changing production
admission or checkpoint limits. Keep draft and do not merge.


#### Reliability 2.0 CI evidence and controlled VHDX gate

Commit `2aa0f62720981528e9fd0a20de9ad94a5441d43a` passed all 15
workflows, including both legacy and modern bridge compilation, and
all 24 retained advanced SQL scenarios in
[Windows run 49063595043](https://github.com/KILL009/NosGm/actions/runs/49063595043).
The full four-job matrix passed, with explicit private data/log
placement, production EF6 DDL and exact conservation in every job.

| 250-account soak | Operations | Submit p50 / p95 / p99 (ms) | Admission p99 (ms) | SQL transaction p99 (ms) |
| --- | ---: | ---: | ---: | ---: |
| [5 min unpooled](https://github.com/KILL009/NosGm/actions/runs/49063595043/job/150923190036) | 3000 | 31.89 / 60.37 / 214.48 | 0.60 | 88.13 |
| [5 min pooled](https://github.com/KILL009/NosGm/actions/runs/49063595043/job/150923190090) | 3000 | 25.97 / 64.94 / 237.29 | 19.81 | 153.79 |
| [15 min pooled](https://github.com/KILL009/NosGm/actions/runs/49063595043/job/150923190086) | 9000 | 26.60 / 62.68 / 71.95 | 0.01 | 68.82 |
| [30 min pooled](https://github.com/KILL009/NosGm/actions/runs/49063595043/job/150923190083) | 18000 | 26.58 / 66.52 / 141.79 | 0.01 | 76.22 |

Each job maintained 10.00 scheduled TPS, exact conservation and zero
deadlock graphs or SQL 1205 events. The 33,000 new operations bring
the ten successful independent soaks across three commits to 87,000
operations (72,500 checkpoints and 3,625 each of trades, listings,
purchases and recollections) over 145 cumulative minutes. Failed
startup jobs and deliberately induced rollback/deadlock tests are
excluded from these soak totals. No live-server capacity claim follows.

Compared with the preceding 5-minute pooled job, submit p99 decreased
from 834.23 to 237.29 ms (71.56%) and admission p99 from 597.54 to
19.81 ms (96.68%). Different runner conditions prevent causal
attribution. In the latest 30-minute soak, gate limit remained two
after one decrease, maximum sampled queue was nine, maximum blocked
SQL requests one, and there were no failed checkpoints or extra
attempts. Round 17 submit p99 was 1901.60 ms versus 223.39 and
140.51 ms in rounds 16 and 18. Correlated samples:

| Round 17 pair / sequence | Submit (ms) | Admission (ms) | SQL transaction (ms) | Dispatch (ms) |
| --- | ---: | ---: | ---: | ---: |
| 101 / 1 | 1969.39 | 1219.37 | 747.22 | 687.19 |
| 104 / 0 | 1960.96 | 1682.23 | 271.52 | 8.68 |
| 102 / 1 | 1901.60 | 1862.12 | 36.91 | 554.43 |
| 100 / 1 | 1770.25 | 787.60 | 980.39 | 880.70 |

The 102/1 sample in particular spent almost all submit latency waiting
for admission, not opening SQL (0.70 ms). Slow transactions in other
samples and queued work under a two-permit gate are plausible
contributors, but no direct causal proof of the engine or scheduler
stall is available. Round 12/13 also contain tail samples. Dispatch
includes the sequential second checkpoint's offset from the pair's
scheduled time, not just OS scheduling delay. The new post-run
per-round pressure summaries report admission, dispatch and
transaction p99/max plus counts exceeding 1 second without changing
the workload, pacing, SQL retries, or the production adaptive gate.
Do not increase permits or change pooling based on these outliers alone.

All four successful matrix jobs used native compatible storage.
Therefore they do not validate the redirected VHDX path. The additional
required Windows job `LocalDB controlled private VHDX` uses the same
compiled DLL artifact and `-ForcePrivateVhdx` even on compatible
4 KB hosts. It runs the retained SQL integration/recovery and 24
advanced cases, then a separate 5-minute pooled 250-account soak.
The four original matrix jobs remain unchanged. The forced mode
requires an actual new .vhdx file (New-VHD or DiskPart VHDX creation),
verified 512/4096 geometry, private disk identity, correct junction,
private ACLs, SQL file placement and complete instance/image cleanup.
It must not silently fall back to native storage or classic VHD.
No registry changes, global ACL changes, feature installs, physical
disk formatting or real database access. The job must fail if
the private lifecycle is not established or cleanup fails. A
controlled 4 KB-host redirection success validates the route but
does not fully reproduce a native 8192-byte host; retain that
separate limitation. All new claims require logs on the exact new
commit; keep draft and unmerged.


#### Reliability 3.0 and Economic Latency Diagnostics 5.0

Commit `96e12706fc5bf3f8a4b538f3be6fab384e068cbd` completed 14/15
workflows in [Windows run 49067673151](https://github.com/KILL009/NosGm/actions/runs/49067673151).
Both builds, all 24 ordinary SQL advanced scenarios and the original
four 250-account soaks passed. The new controlled VHDX job failed;
its five-minute pooled step was skipped, not counted as successful.

| Soak | Operations | Submit p50/p95/p99 (ms) | Admission p99 (ms) | Max submit (ms) |
| --- | ---: | ---: | ---: | ---: |
| [5 min unpooled](https://github.com/KILL009/NosGm/actions/runs/49067673151/job/150936118928) | 3000 | 22.85/53.52/159.79 | 0.00 | 624.79 |
| [5 min pooled](https://github.com/KILL009/NosGm/actions/runs/49067673151/job/150936118873) | 3000 | 25.66/42.37/74.29 | 0.00 | 397.62 |
| [15 min pooled](https://github.com/KILL009/NosGm/actions/runs/49067673151/job/150936118914) | 9000 | 26.17/67.24/81.32 | 0.01 | 1453.38 |
| [30 min pooled](https://github.com/KILL009/NosGm/actions/runs/49067673151/job/150936118891) | 18000 | 26.82/70.43/85.64 | 0.01 | 5623.96 |

All four reported 10.00 scheduled TPS, exact conservation, zero
deadlock graphs and SQL error 1205 events. Across 14 independent
successful soaks: 120,000 economic operations, 100,000 checkpoints,
5,000 each of trades, listings, purchases and recollections, and
200 cumulative minutes with 250 synthetic accounts. Failed startup
jobs and intentionally injected rollback/deadlock cases excluded.
This is not a real-client World capacity certification.

The [controlled VHDX job 150936118850](https://github.com/KILL009/NosGm/actions/runs/49067673151/job/150936118850)
proved the problem is reproducible on a compatible 4 KB native host.
The VHDX was mounted as a 512-logical/4096-physical private volume;
the directory junction resolved to compatible storage; read/write
access to six system database files was verified after private stop.
Four LocalDB startup attempts still failed before any economic
operation. No private engine error log was printed in this run,
so neither the earlier OS error 5 nor a specific new engine error
can be claimed as its confirmed cause. Private cleanup succeeded.

Microsoft's documented LocalDB instance API/utility does not expose
a supported create-time system-file-directory argument:
https://learn.microsoft.com/en-us/sql/tools/sqllocaldb-utility
and https://learn.microsoft.com/en-us/sql/relational-databases/express-localdb-instance-apis/localdbstartinstance-function.
Reliability 3.0 tests a distinct redirection strategy: mount the
owned NTFS virtual volume directly at the exact unique LocalDB
instance directory rather than a directory-to-directory junction.
The partition is reached only through the newly attached image,
verified against its volume GUID and access paths, then unmounted
by exact partition/access path before detaching the image. Native
compatible mode stays unchanged. For the redirected path only,
system files must resolve to the exact instance directory or
verified private drive root. Explicit fixture file placement still
uses verified master; a root path additionally requires the
random private-volume marker, matching process environment and
private instance identity. No registry edits, shared-profile
redirection, global ACL changes, physical-disk changes or alternate
database engine. The existing mandatory controlled VHDX job and
four original soak jobs remain. Mount-point compatibility with
LocalDB is a hypothesis until tested, not a certified fix.

Startup diagnostics now include private volume GUID/access paths,
private file inventory, exact instance info, scoped Application
events referencing the token, and provider/ID/time only for
unattributed LocalDB API events. Engine logs retain their actual
startup parameter lines when available. Missing evidence is not
treated as successful readiness.

Round 39 of the last 30-minute run contained two concurrent slow
transactions with zero admission wait: pair 74 took 5620.34 ms
(SQL transaction) and pair 75 took 5386.39 ms. Pair 76 then waited
5141.48 ms for admission despite only 27.49 ms SQL transaction
duration. Round 39 had admission p99 4699.30 ms, 21 submissions
over one second and 19 admission waits over one second. The
run's sampled queue peaked at 22 and its whole-run submit p99
was 85.64 ms. These observations support queue amplification
after slow transactions but do not prove the original stall's
cause. A sampled maximum of one blocked request does not exclude
transient lock waits or IO/scheduling pauses.

Diagnostics 5.0 adds EF6 command execution duration by kind
(reader/scalar/nonquery), aggregate p50/p95/p99/max and counts
of commands at least 250 ms, with bounded slow samples. Reader
timing excludes later enumeration; transaction commit is not an
EF command. No SQL text, parameters, connection strings or
economic values are logged. Existing command count is cross-checked.
The existing approximately one-second monitor additionally samples
private-database request wait types and wait duration, SQL file
read/write counts, bytes and stall counters (database aggregate),
ThreadPool worker/IO usage and gate limit/active/waiting. Ranked
pressure and IO windows are emitted after the run. These sampled
deltas and cumulative file counters are not per-command causal
traces, nor proof of physical disk device latency. Monitor overhead
can affect comparisons; compare on matched runners before changing
production admission limits. No production DAO or gate change.
Keep the PR draft and unmerged pending full new CI evidence.


#### Reliability 3.0 validation and profile-isolation experiment

Commit `95e25abfdf936ed4a09190e91142cc3a57936fbf` passed 14 of 15
workflows in [Windows run 49120755518](https://github.com/KILL009/NosGm/actions/runs/49120755518).
Both builds, the ordinary SQL integration suite and all four original
soaks passed. The mandatory controlled VHDX job failed before
its SQL workloads; its additional pooled soak was skipped.

| 250-account soak | Operations | Submit p50/p95/p99 (ms) | Admission p99 (ms) |
| --- | ---: | ---: | ---: |
| [5 min unpooled](https://github.com/KILL009/NosGm/actions/runs/49120755518/job/151104546884) | 3000 | 22.94/61.85/442.00 | 156.39 |
| [5 min pooled](https://github.com/KILL009/NosGm/actions/runs/49120755518/job/151104546675) | 3000 | 20.70/49.63/115.50 | 0.00 |
| [15 min pooled](https://github.com/KILL009/NosGm/actions/runs/49120755518/job/151104546603) | 9000 | 17.85/45.20/146.11 | 0.01 |
| [30 min pooled](https://github.com/KILL009/NosGm/actions/runs/49120755518/job/151104546659) | 18000 | 24.09/61.66/132.26 | 0.01 |

All four reported 10.00 scheduled TPS, exact conservation and zero
deadlock graphs or SQL 1205 events. The additional 33,000 operations
bring the historical total to 153,000 across 18 successful independent
soaks, 255 cumulative minutes, 127,500 checkpoints and 6,375 each of
trades, listings, purchases and recollections. No actual World-server
capacity certification is implied.

In the 30-minute job, Diagnostics 5.0 recorded 200,250 EF readers
(p99 4.42 ms, max 579.45 ms), 23,250 nonqueries (p99 14.05 ms,
max 146.27 ms), and zero command errors. Round 53 had two SQL
transactions lasting 4180.34 and 3945.74 ms with zero admission
wait. Two consecutive sampled windows had both permits occupied,
10 then 14 queued, WRITELOG:2, no blocked requests, and request
wait maxima of 2687 and 3694 ms. Max admission was 3696.73 ms.
This is direct sampled evidence of transaction log flush waits
coinciding with queue amplification, not proof of the underlying
physical disk cause. In the same run maximum sampled worker usage
was four and IO completion worker usage zero; sampled observations
cannot rule out brief scheduler pauses. File IO write-stall counters
are cumulative across database files and requests, not wall-clock
time. Do not relax durability or Antidupe, or alter gate limits on
this basis.

[Controlled VHDX job 151104546645](https://github.com/KILL009/NosGm/actions/runs/49120755518/job/151104546645)
confirmed successful private volume mount, 512/4096 sector geometry,
and exact volume GUID/access paths, but SqlLocalDB create reported
the automatic name MSSQLLocalDB instead of the requested private
name. Exact registration failed on all four attempts. No command
was explicitly directed at the automatic instance; do not infer
that the native API had no side effects merely from its message.
No economic workload ran. Private storage cleanup reported success.

The next experiment avoids junctions and volume-root mounts:
create an ordinary, unique profile-shaped directory on the owned
VHDX and set USERPROFILE and LOCALAPPDATA for the test process
only, restoring both in finally. This is an experimental environment
override, not a supported LocalDB system-file relocation API.
Microsoft documents named instances and user-profile storage:
https://learn.microsoft.com/en-us/sql/database-engine/configure-windows/sql-server-express-localdb.
LocalDB may use known-folder APIs that ignore environment overrides;
if it does, the required controlled job must fail, not fall back
to native storage. Verify the exact named instance and its actual
private directory before starting, reject any native-path
registration, and verify all system files through SQL before
allowing fixture creation. Abort immediately when create returns
a different instance name or an unexpected registration. Never
start, stop, delete or connect to the default alias. If identity is
ambiguous, leave the owned image for ephemeral runner teardown rather
than detach storage from an unidentified process. Check the original
profile for leftover private registration before releasing storage.
Retain all
existing test scenarios and the controlled VHDX job. No global
environment or registry edits, no shared profile movement, no
production code changes. Validation remains pending on Windows;
a successful forced 4 KB run would still not certify an 8 KB host.


#### Reliability 4.0 successful validation and Economic Persistence Optimization 5.0

Commit `5b0751f50aced26265ee7ce10e21e91040456105` passed all 15
workflows in [Windows run 49130892441](https://github.com/KILL009/NosGm/actions/runs/49130892441).
All 24 advanced SQL scenarios passed both in the ordinary native
[build job](https://github.com/KILL009/NosGm/actions/runs/49130892441/job/151133471893)
and in the mandatory [controlled VHDX job](https://github.com/KILL009/NosGm/actions/runs/49130892441/job/151136797368).
The latter verified two distinct private instance lifecycles, first
for integration/recovery and advanced tests, then for the additional
pooled soak. Both created the exact randomized name and reached SQL
readiness at attempt 1/probe 1. System files and fixture data/log
files were verified inside the profile on the owned 512-logical/
4096-physical VHDX. Restart, deletion and storage release succeeded.
The native runner was compatible (4 KB) in both forced invocations;
actual native 8192-byte host validation remains outstanding.

| 250-account soak | Operations | Submit p50/p95/p99 (ms) | Max submit (ms) | Admission p99 (ms) |
| --- | ---: | ---: | ---: | ---: |
| [5 min unpooled](https://github.com/KILL009/NosGm/actions/runs/49130892441/job/151136797383) | 3000 | 24.53/46.68/64.08 | 429.61 | 0.01 |
| [5 min pooled](https://github.com/KILL009/NosGm/actions/runs/49130892441/job/151136797413) | 3000 | 28.10/51.44/76.07 | 464.49 | 0.00 |
| [15 min pooled](https://github.com/KILL009/NosGm/actions/runs/49130892441/job/151136797356) | 9000 | 21.49/80.03/347.11 | 1407.29 | 68.83 |
| [30 min pooled](https://github.com/KILL009/NosGm/actions/runs/49130892441/job/151136797432) | 18000 | 30.62/89.45/178.41 | 626.99 | 0.01 |
| [5 min VHDX pooled](https://github.com/KILL009/NosGm/actions/runs/49130892441/job/151136797368) | 3000 | 24.00/47.29/135.92 | 2622.19 | 0.03 |

All five soaks maintained 10.00 scheduled TPS, exact conservation,
zero deadlock graphs and zero SQL 1205 events. Their 36,000 operations
bring the cumulative evidence to 189,000 operations, 315 minutes
(23 successful independent soaks), 157,500 checkpoints and 7,875
each of trades, listings, purchases and recollections. Deliberate
deadlock/rollback scenarios and failed startup jobs are excluded.
This is not a certification of real-client World-server capacity.

The successful process-local USERPROFILE/LOCALAPPDATA approach is
retained unchanged. Do not reintroduce the failed junction or
volume-root mount strategy. The forced VHDX job remains mandatory
and exact SQL instance/file placement plus fail-closed cleanup
remain required. No global environment or registry changes.

The VHDX soak had a 2619.69 ms SQL transaction maximum, 2137.63 ms
admission maximum and eight queued operations. Round 3 sampled
two WRITELOG requests for consecutive intervals, reaching 2266 ms
wait with both permits occupied and no sampled blocked request.
The previous native pooled five-minute job had a p99 of 76.07 ms
versus VHDX 135.92 ms, but these were different runner instances,
not a paired comparison. Database aggregate write-stall deltas
were 127023 ms / 4409 writes (native) and 10016 ms / 4499 writes
(VHDX); such aggregate counters mix data and log files and cannot
explain the individual outlier or prove VHDX superiority.

Optimization 5.0 introduces read-only diagnostics: EF6 transaction
commit callbacks with separate p50/p95/p99/max, count of callbacks,
errors and bounded timestamped slow commits. This covers EF-mediated
commits, not arbitrary direct ADO.NET commits. Zero callback coverage
is explicitly reported, not inferred from operation count. The
existing monitor also samples log-file-specific writes, bytes and
write stalls, data/log allocated pages, configured growth units,
used log bytes and delayed durability. Sampled size changes identify
growth windows but not exact autogrowth event duration; aggregate
I/O stall per completed write is not a percentile or device latency.
The test asserts delayed durability DISABLED and monotonic log
counters; no recovery model, durability, growth configuration,
production SQL code, gate limit or pooling parameters are changed.
See EF6 IDbTransactionInterceptor and SQL file IO documentation:
https://learn.microsoft.com/en-us/dotnet/api/system.data.entity.infrastructure.interception.idbtransactioninterceptor?view=entity-framework-6.2.0
https://learn.microsoft.com/en-us/sql/relational-databases/system-dynamic-management-views/sys-dm-io-virtual-file-stats-transact-sql.

Two new comparison jobs use the exact compiled DLLs and identical
fresh five-minute pooled workloads with 250 synthetic accounts,
one native then VHDX, the other VHDX then native. Each pair runs
sequentially on a single runner, with private database/instance
cleanup between arms. The opposite order helps expose warmup/order
bias; only two paired repetitions are not a statistical guarantee.
The native arm explicitly requires compatible native storage;
an incompatible host fails that comparison rather than silently
substituting redirected storage. The original ordinary integration,
four long matrix jobs, and mandatory VHDX integration/soak remain
unchanged. Both arm logs and startup diagnostics are retained.
Require actual storage identity, exact conservation and durability
evidence for each arm. Compare commit and end-to-end percentiles,
log-specific IO and size-change windows; do not interpret repeated
summary lines as additional workloads. No performance gains are
claimed until the new CI results are available. Keep draft and
unmerged.


#### Reliability 5.0: real 8 KB host failure and independent CI

Commit `e4051c26b2b11d8be400278d48443645b9be361a` completed 14/15
workflows in [Windows run 49137606842](https://github.com/KILL009/NosGm/actions/runs/49137606842).
[Build job 151154913035](https://github.com/KILL009/NosGm/actions/runs/49137606842/job/151154913035)
compiled the server and SQL harness, but LocalDB failed before its
ordinary integration workload. Native storage reported logical 512,
atomic/performance 8192 and effective 4096 bytes. The isolated VHDX
reported 512/4096, and the randomized profile directory was verified
on that image. LocalDB nevertheless failed creation/start on four
attempts. Application events from SQLLocalDB 15.0 reported ID 528
during each failure. The exact underlying engine error is unknown:
no private engine error-log content was printed. Cleanup succeeded.
The four original soaks, VHDX integration/soak and paired comparisons
were skipped due to the build dependency. No additional economic
operations or new advanced SQL passes may be counted. Historical
evidence remains 189,000 operations / 315 minutes / 23 soaks, with
24 advanced scenarios passing on native and VHDX in the prior commit.

Microsoft documents the general LocalDB startup error and SQL Server's
512/4096-byte sector support, including LocalDB:
https://learn.microsoft.com/en-us/sql/relational-databases/express-localdb-error-messages/localdb-error-sql-server-startup-failed
https://learn.microsoft.com/en-us/troubleshoot/sql/database-engine/database-file-operations/troubleshoot-os-4kb-disk-sector-size
Event 528 alone does not prove a particular file, permissions problem
or sector mismatch. Microsoft's global registry workaround is not
used. Do not infer that compatible geometry at the instance directory
establishes compatibility of every path the engine accesses.

Reliability 5.0 retains the successful process-private USERPROFILE
and LOCALAPPDATA strategy and additionally isolates APPDATA, TEMP,
TMP, HOME, HOMEDRIVE and HOMEPATH on the same verified owned volume.
These are process-only environment changes, with round-trip checks
and actual GetTempPath resolution. The LocalDB utility is invoked
from the private profile working directory while those overrides
are active. Original values are restored before detaching the VHDX
and in finally, including originally absent variables. No shared
profile, Windows known-folder settings, system binaries, registry
or machine/user environment is modified. The native path remains
unchanged. This is an experimental mitigation, not a supported
guarantee that LocalDB obeys every override.

The startup inventory reports actual geometry of process paths,
original profile paths, known folders, program data, system root
and LocalDB binary directory. Incompatible known folders are
diagnostic evidence only, not proof of engine access. On failures
the harness reports the exact private instance file inventory and
engine logs, including unexpected token-specific native directory
if present (never another instance or reparse target). It captures
command-line parameters of an extant SQL process only if it includes
the exact private instance token, plus bounded attributed Application
events and numeric hexadecimal tokens for unattributed LocalDB API
events. It fails closed on a native-profile instance directory or
wrong identity; no unknown instance is started, stopped or deleted.
Successful readiness still requires the exact private system files
and the production EF-generated fixture schema. An 8 KB-host success
must be demonstrated by actual CI logs; the previous 4 KB-host
forced VHDX success remains valid but cannot certify this scenario.

CI now stages the same compiled World DLLs for all applicable events
after the legacy build and non-SQL runtime checks. Ordinary SQL
integration/recovery is a separate job on every event on which the
build runs, including main and other PRs. The controlled VHDX SQL
integration and controlled VHDX soak also run as independent jobs.
The four original matrix soaks and two counterbalanced comparison
jobs still depend on successful compilation, not on SQL integration
success. No continue-on-error, conditional bypass of ordinary SQL,
or test suppression is introduced. The overall Windows workflow
must still fail if any enabled mandatory SQL job fails. A paired
comparison requires a genuinely compatible native arm; an 8 KB
runner cannot produce a valid native/VHDX pair, and is reported
as a failure rather than substituted or mislabeled. Other SQL
jobs remain independently runnable. Branch protection settings
were not changed; administrators should retain the existing Windows
workflow gate and verify any job-name-specific required checks.

All 24 SQL scenarios, Antidupe, full SQL durability, Optimization
5.0 commit/log/growth instrumentation and scheduled workloads are
retained. No production DAO or concurrency modifications.
New results remain pending on the exact new commit. Do not merge.


#### Reliability 5.1: restore baseline and isolate startup experiments

The [Reliability 5.0 run 49151459883](https://github.com/KILL009/NosGm/actions/runs/49151459883)
confirmed that separating build and SQL jobs works. The build and
ordinary SQL integration (all 24 advanced scenarios) passed.
The forced VHDX integration and pooled soak failed at startup;
the failure also occurred in VHDX-first comparison and the ordinary
pooled five-minute job on an 8 KB host. The forced integration host
reported 8192-byte native atomic/performance sectors, whereas the
forced soak and VHDX-first comparison hosts reported 4096. The
private VHDX was compatible in all four failures, but LocalDB
reported event 528 and exhausted startup attempts. No economic
workload ran in those four jobs. These observations identify a
regression relative to the successful Reliability 4.0 4 KB-host
VHDX tests, not which additional environment variable or working
directory caused it. Native 8 KB support remains unresolved.

The native-first comparison completed the native workload, including
conservation and cleanup, then failed preparing the VHDX workload:
ReflectionOnlyLoad rejected the same assembly identity loaded from
a different temporary path in the same AppDomain. This is independent
of SQL startup. The comparison now invokes each arm in a fresh
Windows PowerShell 5.1 process, on the same runner and with the
same compiled DLL artifact. Check the child exit code and preserve
per-arm logs and startup diagnostics before proceeding. No
incompatible native arm may be relabeled as VHDX or vice versa.

| Completed workload | Operations | Commit p50/p95/p99 (ms) | Commit max (ms) | Log write stall mean (ms) | Submit p99 (ms) |
| --- | ---: | ---: | ---: | ---: | ---: |
| [Native 5 min unpooled](https://github.com/KILL009/NosGm/actions/runs/49151459883/job/151199941102) | 3000 | 1.81/2.16/4.46 | 392.11 | 1.9016 | 76.12 |
| [Native first arm, 5 min pooled](https://github.com/KILL009/NosGm/actions/runs/49151459883/job/151199941123) | 3000 | 1.59/3.60/143.70 | 617.02 | 4.9262 | 444.35 |
| [Native 15 min pooled](https://github.com/KILL009/NosGm/actions/runs/49151459883/job/151199941096) | 9000 | 2.27/4.25/99.26 | 1136.11 | 5.5919 | 348.83 |

All three workloads recorded exact conservation, 10 scheduled TPS,
one observed EF commit per economic operation, zero commit errors,
zero soak deadlocks/SQL 1205 events, and delayed durability DISABLED.
The data/log sizes stayed at 9216/1024 8-KB pages between first and
last samples. The 15-minute job also reported zero size-change
windows, admission p99 190.62 ms and max 2373.67 ms. These results
do not constitute a controlled pooling/storage performance comparison.
The 6,000 five-minute operations first brought the historical count
to 195,000 / 325 minutes / 25 successful workloads. The completed
15-minute run adds 9,000, bringing it to 204,000 / 340 minutes /
26 completed workloads (170,000 checkpoints, 8,500 each of trades,
listings, purchases and recollections). Count the successful native
arm once even though its encompassing paired job failed. Do not
count a failed startup or duplicate log summary as another workload.
The 30-minute job was still running when this staging patch was
prepared; do not cancel it or count its operations until verified.

The mandatory economic and integration jobs now default to the
Reliability 4.0 isolation baseline: process USERPROFILE and
LOCALAPPDATA only, original working directory. All expanded read-only
path diagnostics, file geometry, exact instance/file identity,
fail-closed cleanup and original process environment restoration
remain. No additional profile override is used in economic workloads.
The experimental `-StartupOnly -ForcePrivateVhdx -ProfileExperiment`
mode is explicitly restricted to startup diagnostics without fixture
creation or economic operations. It still checks SQL readiness and
private system files and requires full private lifecycle cleanup.
It cannot stand in for the ordinary 24 scenarios or a sustained soak.

The additional startup experiment matrix runs a baseline and one
individual variable (APPDATA, TEMP, TMP, HOME, HOMEDRIVE, HOMEPATH
or working-directory) on the same runner in separate PowerShell
processes and fresh owned VHDX images. A baseline-only repetition
is also included. Record actual native sector geometry and effective
known-folder/temp paths; TEMP may not take precedence over TMP.
Each variant changes exactly one additional factor relative to the
baseline. Any failed invocation is reported as a failure; subsequent
invocation requires confirmed cleanup, and no startup-only run is
credited as an economic test. Baseline-first order and sparse host
sampling limit causal conclusions; repeated tests across both sector
classes are necessary before selecting a new default. No registry,
global Windows environment, production database or durability change.

Keep ordinary SQL, controlled VHDX integration/soak, the four original
soaks, and both counterbalanced storage comparisons as independent
jobs with mandatory success. No continue-on-error or disabled
scenario. Preserve all 24 advanced cases, Antidupe and Optimization
5.0 diagnostics. Stage these changes off the PR branch while its
30-minute workload is active, because the existing workflow
cancel-in-progress setting would cancel it on a PR head update.
No merge until the new evidence is reviewed.


#### Completed 30-minute workload before Reliability 5.1 promotion

[Job 151199941171](https://github.com/KILL009/NosGm/actions/runs/49151459883/job/151199941171)
finished successfully on compatible native storage. Neither the 15-minute
nor the 30-minute workload was cancelled. The 30-minute pooled run used
250 synthetic accounts, 60 rounds, 1800.01 seconds and 10 scheduled TPS:
15,000 checkpoints and 750 each of trades, listings, purchases and
recollections (18,000 total). Exact conservation, 18,000 observed EF
commits with zero errors, and zero soak deadlock graphs/SQL 1205 events
were verified.

| Phase | p50 ms | p95 ms | p99 ms | Maximum ms |
| --- | ---: | ---: | ---: | ---: |
| EF commit | 2.29 | 2.92 | 16.15 | 1292.48 |
| Checkpoint SQL transaction | 17.61 | 50.53 | 61.09 | 952.64 |
| Checkpoint submission to commit | 19.28 | 52.83 | 67.01 | 1579.34 |
| Admission | 0.00 | 0.01 | 0.01 | 1364.29 |
| Scheduled due to commit | 34.09 | 91.69 | 126.27 | 2405.24 |

There were 25 commits at least 250 ms, 18,103 sampled log writes,
61,601 ms cumulative log write stalls (3.4028 ms per write) and
75,878,400 log bytes written. Data and log both remained at 9216 pages
throughout the sampled interval; zero file-size-change windows and
delayed durability DISABLED were verified. Round 15 contained a
WRITELOG:3 sample with two active checkpoint permits, six queued,
zero blocked requests and 2,227 ms cumulative log stall across five
writes in a 1001 ms interval. A subsequent interval recorded 3,409 ms
across 25 writes. The longest observed commit was 1292.48 ms, and a
checkpoint with only 23.60 ms SQL transaction time waited 1364.29 ms
for admission. This supports log-flush wait and queue amplification,
not a proven physical-disk cause. No durability or gate change.

Historical totals now stand at 222,000 operations, 370 cumulative
minutes and 27 completed successful workloads, including the successful
native arm of the failed paired job, counted once. Breakdown: 185,000
checkpoints and 9,250 each of trades, listings, purchases and
recollections. This is not a real-client capacity or SLA certification.
All new Reliability 5.1 experiments remain unvalidated until their
own CI results arrive. The prior run's five failed internal jobs remain
failures, regardless of successful independent workloads.


#### Reliability 5.2: separate engine startup from client resolution

Commit `4fc1d8141e9ea0e838a55bce069e347c2bccedc5` completed 14/15
workflows in [Windows run 49156378326](https://github.com/KILL009/NosGm/actions/runs/49156378326).
Both builds, ordinary SQL integration (24 advanced scenarios) and
all four original soaks passed. Twelve internal jobs failed:
forced VHDX integration/soak, both paired comparisons, and eight
profile experiment jobs. All baseline/variant startup experiments
failed, so no single environment variable can be identified as the
cause. The native-first comparison completed its native workload,
then reached the VHDX startup in its separate PowerShell process.
ReflectionOnlyLoad did not recur; the complete comparison remains
failed.

Two failure classes must remain distinct. The forced SQL integration
and VHDX-first comparison failed during create/start, including
the previously observed event 528; compatible VHDX geometry does
not guarantee engine startup. In [forced soak job 151215728426](https://github.com/KILL009/NosGm/actions/runs/49156378326/job/151215728426)
and the HOME/TEMP/HOMEDRIVE experiments, the engine could start,
with private master/log/error.log paths, a local pipe and SQL
error-log readiness messages. Nevertheless System.Data.SqlClient
reported SQL Network Interfaces error 50, "The specified LocalDB
instance does not exist." This supports a separate client-name
resolution problem, not a proven explanation for all event 528
failures. No registry or machine-wide workaround is applied.

| Completed native workload | Operations | Commit p50/p95/p99 (ms) | Commit max (ms) | Log write stall mean (ms) | Checkpoint submit p99 (ms) |
| --- | ---: | ---: | ---: | ---: | ---: |
| [5 min unpooled](https://github.com/KILL009/NosGm/actions/runs/49156378326/job/151215728401) | 3000 | 1.75/4.35/13.56 | 109.64 | 2.0472 | 85.39 |
| [5 min pooled](https://github.com/KILL009/NosGm/actions/runs/49156378326/job/151215728422) | 3000 | 2.53/4.26/8.08 | 185.62 | 2.7810 | 78.50 |
| [15 min pooled](https://github.com/KILL009/NosGm/actions/runs/49156378326/job/151215728423) | 9000 | 1.46/3.21/51.36 | 1428.44 | 3.6767 | 174.15 |
| [30 min pooled](https://github.com/KILL009/NosGm/actions/runs/49156378326/job/151215728430) | 18000 | 2.17/3.88/12.22 | 800.93 | 2.8876 | 91.56 |
| [Native-first comparison arm](https://github.com/KILL009/NosGm/actions/runs/49156378326/job/151215728390) | 3000 | 2.50/4.86/7.53 | 235.64 | 3.1365 | 76.27 |

All five recorded exact conservation, 10 scheduled TPS, zero commit
errors, zero soak deadlock graphs and SQL 1205 events, delayed
durability DISABLED and zero sampled file-size-change windows.
Count the successful comparison arm once, not as a successful
complete comparison. Historical totals: 258,000 operations,
430 cumulative minutes, 32 successful workloads, comprising
215,000 checkpoints and 10,750 each of trades, listings, purchases
and recollections. These are synthetic workloads, not actual
World-server capacity certification. In the 30-minute run, round 9
sampled LOGBUFFER:1 and WRITELOG:3 with both permits occupied and
11 queued; admission max 2066.76 ms. No production changes.

Reliability 5.2 retains ordinary native exact-name connections and
the baseline profile isolation. On redirected storage only, obtain
the pipe from fresh SqlLocalDB info for the exact randomized
running instance. Microsoft documents direct local pipe connections:
https://learn.microsoft.com/en-us/sql/database-engine/configure-windows/sql-server-express-localdb
https://learn.microsoft.com/en-us/sql/tools/sqllocaldb-utility.
Accept only the single local np pipe of the LocalDB format, not
arbitrary hostnames, TCP endpoints, default instances or remote
pipes. Require a unique live sqlservr process with matching engine
name, current owner SID, LocalDB executable path and exact private
master.mdf, mastlog.ldf and error.log startup arguments. Validate
the owned VHDX and reject reparse files. Check SQL-reported process
ID, IsLocalDB and exact system-file locations using read-only
master queries before allowing any workload. A positive parser
self-test and six rejection cases run before instance creation.

Clear endpoint state and local client pools on start; resolve
again after each restart, and require a new engine generation on
the explicit recovery restart. Rewrite and round-trip the generated
child configuration only after verified readiness; recheck the
live endpoint before each invocation. Forward the exact pipe/PID
and private volume/directory in process-local environment and
restore them afterward. Every C# child mode (including crash,
channel and cleanup workers) checks the pipe format, token-derived
directory/marker, live SQL PID and system and existing fixture
files before database access. Preserve the native guard and original
pool limits. No production connection strings are read. A failed
pipe probe is not permission to use a default or alternative server.

Distinguish engine-create/engine-start from pipe resolution, client
connect and SQL identity/file verification in diagnostics. Retain
the bounded startup attempts, event 528 and private error-log
collection, and fail closed on identity mismatches. Do not claim a
solution for 8 KB host startup or error 50 until actual CI proves
it. Preserve PowerShell process isolation, all independent jobs,
eight profile experiments, four original soaks, two storage
comparisons, mandatory forced VHDX SQL/soak, all 24 SQL scenarios,
Antidupe, full durability and Optimization 5.0 diagnostics.
No global Windows settings, production DAO or concurrency changes.


#### Reliability 6.0: supported alternative infrastructure and verified pipes

Commit `344e07fab12c784b4ac29e32f844363e4aac1619` completed 14/15
workflows in [Windows run 49162159718](https://github.com/KILL009/NosGm/actions/runs/49162159718).
Ordinary SQL integration (all 24 advanced scenarios), both builds
and the four original soaks passed. Eleven internal jobs failed:
forced VHDX integration and soak, both comparisons and seven profile
experiment jobs. The native-first comparison completed its native
arm. All failed VHDX attempts failed before pipe resolution in
engine-create or engine-start; no successful forced VHDX economic
workload may be credited. The strict pipe parser passed its positive
and six negative cases.

[HOMEDRIVE job 151234405953](https://github.com/KILL009/NosGm/actions/runs/49162159718/job/151234405953)
passed both baseline and HOMEDRIVE startup-only lifecycles on the
same 4 KB host. Both reached readiness on attempt 1/probe 1 by
the verified direct local pipe, including owner, PID and physical
file checks and storage release. This demonstrates the connection
mechanism when the engine starts; it does not identify HOMEDRIVE
as a fix, establish a complete workload or certify restart recovery.
The 5.2 pipe guards are preserved. A successful startup-only
experiment now additionally performs a verified stop/start, requires
a new engine generation, and validates the newly obtained pipe.
The ordinary integration uses the same restart helper. All child
mode safeguards and full SQL durability remain.

Comparison of observed runner evidence:

| Observation | Successful baseline/HOMEDRIVE | Failed forced SQL/soak | Failed APPDATA |
| --- | --- | --- | --- |
| Hosted image family | Windows Server 2022 / windows-2022 | Same | Same |
| LocalDB reported version | 15.0.4382.1 | Same | Same |
| Native sector compatibility | 512/4096 compatible | Compatible | Incompatible (8 KB) |
| Private VHDX | logical 512 / physical 4096 | Same | Same |
| Private owner ACL configured | Yes | Yes | Yes |
| Original known folders / temp | Compatible | Compatible | Incompatible |
| Engine/client | Started; verified local pipe | Event 528, before pipe | Event 528, before pipe |

The corresponding failed job IDs are 151234405834 (forced SQL),
151234405743 (forced soak), and 151234405973 (APPDATA). The observed
versions, geometry and configured ACL are insufficient to identify a
cause of failure on the compatible hosts. A configured ACL and access
probe do not prove every engine file operation succeeded. New
read-only runner fingerprints capture OS build, image version where
available, PowerShell/CLR version, LocalDB binary file/product versions
and SHA-256 hashes. Successful SQL readiness adds engine-reported
edition/version/PID. Retain per-job path geometry, ACL, startup-stage
and event/error-log evidence. Do not change global Windows settings.

| Completed native workload | Operations | Commit p50/p95/p99 (ms) | Commit max (ms) | Mean log write stall (ms) | Checkpoint submit p99 (ms) |
| --- | ---: | ---: | ---: | ---: | ---: |
| [5 min unpooled](https://github.com/KILL009/NosGm/actions/runs/49162159718/job/151234405813) | 3000 | 1.60/4.83/36.33 | 293.13 | 3.1750 | 97.16 |
| [5 min pooled](https://github.com/KILL009/NosGm/actions/runs/49162159718/job/151234405912) | 3000 | 1.73/5.22/156.46 | 679.54 | 6.0534 | 628.85 |
| [15 min pooled](https://github.com/KILL009/NosGm/actions/runs/49162159718/job/151234405850) | 9000 | 1.71/2.72/37.44 | 963.72 | 3.3656 | 129.61 |
| [30 min pooled](https://github.com/KILL009/NosGm/actions/runs/49162159718/job/151234405854) | 18000 | 1.55/6.04/107.84 | 869.23 | 4.8206 | 155.43 |
| [Native-first comparison arm](https://github.com/KILL009/NosGm/actions/runs/49162159718/job/151234405828) | 3000 | 1.88/10.43/102.25 | 781.50 | 5.6297 | 209.53 |

All five loads passed exact conservation with 10 scheduled TPS,
zero EF commit errors, zero soak deadlocks/1205 events, delayed
durability DISABLED and zero sampled file-size-change windows.
Historical totals: **294,000 operations / 490 minutes / 37 completed
successful workloads**, 245,000 checkpoints and 12,250 each of
trades, listings, purchases and recollections. Count the successful
native comparison arm only once, not as a successful comparison.
The 30-minute run sampled WRITELOG:2 with two active permits and
seven queued in round 16; peak admission 1546.42 ms. No change
to DAO, pooling, gate, or durability. Synthetic scheduled loads
do not establish real-client server capacity.

**Independent supported alternative feasibility evaluation.**
Microsoft documents SQL Server command-line setup with explicit
system/user/log/tempdb paths on Windows, but full Express/Developer
installation adds Windows services and machine-level state, and the
documented greater-than-4-KB workaround can require a global registry
setting. Those routes are not enabled under the current constraints.
Instead add an independent ubuntu-24.04 job with Microsoft's official
SQL Server 2022 Developer Linux container (development/test only).
References:
https://learn.microsoft.com/en-us/sql/database-engine/install-windows/install-sql-server-from-the-command-prompt?view=sql-server-ver16
https://learn.microsoft.com/en-us/troubleshoot/sql/database-engine/database-file-operations/troubleshoot-os-4kb-disk-sector-size
https://learn.microsoft.com/en-us/sql/linux/quickstart-install-connect-docker
https://learn.microsoft.com/en-us/sql/linux/sql-server-linux-docker-container-deployment?view=sql-server-ver17

The new script requires an ephemeral hosted x64 Linux runner, pulls
the official 2022-latest image, records its image ID and repo digest,
and uses the immutable ID for both container generations. The tag
can change between runs; the recorded digest enables reproduction.
A uniquely labeled private container and named volume, network none,
no published ports or host bind mounts, and a generated masked
password restrict this test to its own engine. sqlcmd runs inside
the container on loopback. Validate Developer 16.x, physical file
locations and delayed durability disabled; check a small independent
transaction/rollback/unique-key fixture. After confirmation of an
open uncommitted transaction, abruptly terminate only the owned
container, recreate it using the same image and named volume, and
verify exact balances, committed ledger and rollback of the
uncommitted changes. Cleanup verifies resource ownership and fails
if it cannot remove the private resources. Retain diagnostic logs.
The smoke test is **not** the production EF6 fixture, does not
replace or count as any of the 24 advanced cases or economic soaks,
and does not establish native/VHDX performance equivalence.
A future adapter for the full production harness requires a
separate design and validation. Windows Express is not installed.
All existing Windows LocalDB/VHDX jobs and comparisons remain
enabled with their original failure semantics; the new independent
job must report its own result. No Windows configuration or
production changes. Do not merge until reviewed.


#### Reliability 6.1: complete the Developer crash-recovery feasibility test

[Run 49166674520](https://github.com/KILL009/NosGm/actions/runs/49166674520)
completed 14/15 workflows. Ordinary LocalDB and the
[forced VHDX integration](https://github.com/KILL009/NosGm/actions/runs/49166674520/job/151248741146)
each passed all 24 advanced SQL scenarios. The VHDX run independently
verified the pipe and physical file identity in C# and PowerShell,
including the renewed endpoint after engine stop/start (PID 4952
to 4892), then completed recovery and cleanup. TEMP and TMP
startup experiments also passed both baseline and variant with
restart and verified endpoint renewal. The other six experiment
jobs, VHDX soak and both storage comparisons failed. The native
arm of the native-first comparison completed successfully.
Observed Windows image 20261207.389.1, OS build 20348, PowerShell
5.1.20348.5773, and LocalDB 15.0.4382.1 binary hashes were identical
across examined successful and failed runners; no causal version
difference is established. The 8 KB host still failed engine startup.
No LocalDB script, Windows configuration or mandatory checks change
in this focused Developer patch.

| Completed native workload | Operations | Commit p50/p95/p99 (ms) | Commit max (ms) | Mean log write stall (ms) | Checkpoint submit p99 (ms) |
| --- | ---: | ---: | ---: | ---: | ---: |
| [5 min unpooled](https://github.com/KILL009/NosGm/actions/runs/49166674520/job/151248741069) | 3000 | 2.69/4.32/94.16 | 993.58 | 5.7966 | 500.37 |
| [5 min pooled](https://github.com/KILL009/NosGm/actions/runs/49166674520/job/151248741051) | 3000 | 2.33/3.76/8.26 | 187.17 | 2.5899 | 73.94 |
| [15 min pooled](https://github.com/KILL009/NosGm/actions/runs/49166674520/job/151248741148) | 9000 | 1.60/2.34/36.69 | 760.77 | 3.2586 | 150.38 |
| [30 min pooled](https://github.com/KILL009/NosGm/actions/runs/49166674520/job/151248741119) | 18000 | 1.48/2.12/4.27 | 1143.37 | 2.0549 | 56.29 |
| [Native-first comparison arm](https://github.com/KILL009/NosGm/actions/runs/49166674520/job/151248741046) | 3000 | 2.01/11.58/96.71 | 399.71 | 5.2652 | 136.40 |

All five loads passed exact conservation, 10 scheduled TPS, zero
commit errors, zero soak deadlocks/1205 events, delayed durability
DISABLED, and zero sampled file-size-change windows. The 30-minute
load still had a 1923.90 ms maximum checkpoint submit latency.
Historical totals: **330,000 operations / 550 cumulative minutes /
42 successful independent workloads**, 275,000 checkpoints and 13,750
each of trades, listings, purchases and recollections. Synthetic
scheduled TPS does not certify real-client capacity.

The [Developer job 151247694569](https://github.com/KILL009/NosGm/actions/runs/49166674520/job/151247694569)
started SQL Server 16.0.4335.5 Developer Edition, verified system-file
placement and passed commit, rollback and unique-key checks. It
exited about 30 seconds after those checks with no abrupt-stop or
recovery success evidence. This is consistent with the worker marker
polling timeout, but the exact buffering/failure cause was not proven
by the console log. The original diagnostic archive is
[artifact 16698382016](https://github.com/KILL009/NosGm/actions/runs/49166674520/artifacts/16698382016).
No recovery pass or economic workload is credited.

The focused fix pins the exact previously pulled Microsoft image
digest (sha256:aa8b3d8c1fcfbc2613c30c9f47df4cdb83cca7d1af3793809be23d9268dc8aff)
and tags the uncommitted worker with the run token via CONTEXT_INFO.
A separate SQL connection observes the tagged user session and
WAITFOR request, one open user transaction, active read/write
transaction state, matching database, and generated log records.
The observer returns a bounded single-row snapshot; it must confirm
the same session/transaction twice, including immediately before
the owned container is killed. No worker output marker or fixed
sleep qualifies as proof. Polling has bounded attempts and a deadline;
worker/observer failures remain failures with stage-specific logs.
References for the documented DMVs:
https://learn.microsoft.com/en-us/sql/relational-databases/system-dynamic-management-views/sys-dm-exec-sessions-transact-sql
https://learn.microsoft.com/en-us/sql/relational-databases/system-dynamic-management-views/sys-dm-tran-active-transactions-transact-sql
https://learn.microsoft.com/en-us/sql/relational-databases/system-dynamic-management-views/sys-dm-tran-database-transactions-transact-sql

Require exit 137 and stopped state, interrupted worker failure, a
different container ID using the same immutable image and owned
volume, successful new readiness, durable database files and exact
post-recovery balances 900/1100 and ledger operation 1 only. Both
explicitly rolled-back and crash-interrupted operations must be absent.
Preserve delayed durability DISABLED and owned-resource cleanup.
The independent job still uses no published ports, external network,
host binds or global Windows changes. This remains a feasibility
smoke test, not an EF6/Antidupe replacement or economic performance
measurement. Its new recovery path requires CI validation before
adapting the production harness.


#### Developer Recovery 6.2: deterministic private lock barrier

[Run 49171238297](https://github.com/KILL009/NosGm/actions/runs/49171238297)
completed 14/15 workflows. Ordinary SQL integration passed all 24
advanced scenarios. The 30-minute soak failed before workload
execution: native atomic/performance sectors 8192, private VHDX
512/4096, four failed LocalDB startup attempts, event 528 and
successful storage release. No operations from that job are counted.
The forced VHDX integration/soak, both paired comparisons and all
eight profile experiment jobs failed. The native-first comparison
completed its native arm.

| Completed workload | Operations | Commit p50/p95/p99 (ms) | Commit max (ms) | Mean log write stall (ms) | Checkpoint submit p99 (ms) |
| --- | ---: | ---: | ---: | ---: | ---: |
| [5 min unpooled](https://github.com/KILL009/NosGm/actions/runs/49171238297/job/151263471840) | 3000 | 2.38/5.22/10.53 | 165.77 | 2.9411 | 81.75 |
| [5 min pooled](https://github.com/KILL009/NosGm/actions/runs/49171238297/job/151263471825) | 3000 | 3.02/4.87/13.62 | 250.15 | 3.5897 | 79.64 |
| [15 min pooled](https://github.com/KILL009/NosGm/actions/runs/49171238297/job/151263471921) | 9000 | 2.03/4.82/51.08 | 1180.91 | 5.4067 | 427.56 |
| [Native-first comparison arm](https://github.com/KILL009/NosGm/actions/runs/49171238297/job/151263471794) | 3000 | 1.78/22.29/186.94 | 1408.47 | 8.5386 | 503.84 |

All four completed workloads passed exact conservation, 10 scheduled
TPS, zero commit errors, zero soak deadlocks/1205 events, delayed
durability DISABLED and zero sampled file-size-change windows.
Historical totals: **348,000 operations / 580 cumulative minutes /
46 successful independent workloads**, 290,000 checkpoints and
14,500 each of trades, listings, purchases and recollections.
Count the native comparison arm only once. This is synthetic workload
evidence, not a real-player capacity certification.

[Developer job 151262289324](https://github.com/KILL009/NosGm/actions/runs/49171238297/job/151262289324)
started 16.0.4335.5 Developer at attempt 2, validated system-file
paths and passed commit/rollback/unique-key checks. It then timed
out in observe-uncommitted-transaction. The last observer output
contained no qualifying row; the console did not identify which
predicate failed. No abrupt termination or recovery was validated.
Do not attribute the failure definitively to CONTEXT_INFO or WAITFOR.

6.2 preserves the pinned official image, private container/volume
and network isolation. A separate SQL session acquires an exclusive
session-owned sp_getapplock on the unique fixture resource. The
observer verifies the granted lock and APPLOCK_TEST confirms that
another session cannot obtain it. Only then launch the writer,
which inserts operation 3 and debits wallet 1 inside a transaction,
then requests the same exclusive lock with transaction ownership.
Separate token-derived 128-byte context tags distinguish the holder
and writer. Both worker scripts are explicit input files. A writer
that escapes the lock always rolls back and throws, never commits.

Read-only diagnostics capture session ID, complete CONTEXT_INFO and
length, session/request state, command and wait type (including
WAITFOR for the holder), blocking SPID, both open-transaction counts,
transaction ID/type/state, database state, log record count and lock
resource/mode/status/owner. LEFT JOIN snapshots expose failed
predicates instead of hiding them behind a filtered result. Failed
attempt snapshots and both client logs are retained. The positive
gate requires the exact tagged writer, same private lock resource
and granted holder, suspended request blocked by the verified
holder, pending transaction-owned exclusive lock, active read/write
user transaction and positive database log records. A second
observation of the same session and transaction is mandatory
immediately before the owned container is abruptly terminated.
Both clients must fail after termination. The old container must
be stopped with exit 137, a new container ID must reuse the same
verified volume/image, and post-recovery checks must prove wallet
balances 900/1100, only committed ledger operation 1, absence of
operations 2/3, exact file paths and delayed durability DISABLED.
Resource cleanup remains mandatory.

Microsoft documentation:
https://learn.microsoft.com/en-us/sql/relational-databases/system-stored-procedures/sp-getapplock-transact-sql
https://learn.microsoft.com/en-us/sql/t-sql/functions/applock-test-transact-sql
https://learn.microsoft.com/en-us/sql/relational-databases/system-dynamic-management-views/sys-dm-tran-locks-transact-sql

No change to LocalDB, Named Pipes, VHDX, EF6 scenarios, economic
production code, CI failure semantics or global Windows settings.
Developer remains a distinct infrastructure feasibility test; its
recovery must pass in CI before full harness adaptation. No merge.

## Reuse existing checks

The GitHub Actions workflow also runs the existing load generator self-test
via scripts/run-load-test-local.ps1 -SelfTest. It does not start or target
a game server. Existing fixtures under tests/fixtures, authentication and
cluster self-tests, and production assembly verification scripts remain
unchanged. The existing verification ladder and real-client acceptance
remain required for release.

## Architecture reference

Inspired by NosVibeEMU's documented simulator/golden-transcript approach:
https://github.com/NosVibeCommunity/NosVibeEMU/blob/dev/docs/spec/toolkit/scenarios.md

This is an original C# scenario implementation using NosGM's existing
production code; no upstream Rust code or proprietary data is copied.
Follow docs/LICENSING.md and docs/PROVENANCE.md for any future adaptations.

## Next steps

1. Add production-assembly and gRPC parity scenarios, then a real-client
   character reselection/disconnect scenario.
2. Reuse existing region/channel and login fixtures; add movement and
   map-transition coverage.
3. Reuse Tools/NosGM.LoadTest for controlled 250-player World/gameplay
   acceptance on authorized infrastructure with test accounts.
4. Record latency, allocations, queue depth and resource consumption
   before proposing performance budgets. Do not substitute TCP-only
   capacity for playable-character capacity.
