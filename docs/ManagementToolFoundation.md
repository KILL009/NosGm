# Management Tool Foundation 2.0

Independent staff application boundary for the existing NosGM SQL Server schema.
It does not contain or restore an external application's database. Game data
remains strictly read-only; the only write surface is an append-only audit
table. No network listener, UI, game data mutation or deployment is introduced.

## Components and composition

- `ManagementReadContracts.cs` and `ManagementReadAuditContracts.cs`: immutable
  minimal projections, status, audit metadata and trusted identity/store/sink contracts.
- `ManagementReadService.cs`: fail-closed policy, bounded pagination, pre/post
  persisted authorization and required audit.
- `ManagementReadDAO.cs`: fixed parameterized SELECTs, no EF initializer.
- `ManagementReadAuditDAO.cs`: fixed parameterized INSERT into
  `dbo.ManagementReadAudit` on an independent autocommit connection, requiring
  an acknowledged single-row insert.
- `ManagementReadConcurrencyGate`: per-process global and per-actor admission,
  defaults 32 simultaneous operations total and 4 per actor; no waiting queue.
- `ManagementReadFactory`: register **one instance with a shared gate per
  trusted host**, passing distinct connection factories for the column-scoped
  reader and INSERT-only audit principal. Create a service for each immutable
  authenticated request context.

## Authorization and read surface

Require an authenticated positive account ID from the trusted server context,
persisted GM/ADMIN/DEV authority, an explicitly enabled staff profile and the
required known permission bits. No DEV fallback. Re-check persisted access
after fetching target data and before attempting to record the outcome; failures
or revocation discard any payload. This narrows, but does not eliminate, the
in-flight revocation window: authorization and audit acknowledgement are not a
single transaction. Existing command authorization elsewhere is unchanged.

| Operation | Permission | Data |
|---|---|---|
| GetAccount | Investigation | Account ID, name, authority |
| GetCharacter | Investigation | IDs, name and levels |
| GetCharacters | Investigation | Characters scoped by account ID |
| GetInventory | Investigation AND Economy | Persisted item instance ID, character ID, inventory type, slot, item number, amount |
| GetAudit | Security | Command audit ID, actor account ID, UTC timestamp and outcome |

No emails, password hashes, verification tokens, IPs, raw commands, session
IDs, failure details, full entities or bulk account searches. Inventory is
persisted state, not live memory. Audit can address historic account IDs.
Stable ordering and bounded pages (1–100 rows, offset 0–10,000, one extra row for
HasMore); offset pagination is not snapshot-consistent during mutations.

## Durable audit and overload semantics

Apply the **new, explicit** migration
`Database/Migrations/20261227_ManagementReadAudit.sql` before any trusted host
uses the factory. No code applies it automatically. Each admitted attempt has
a server-generated correlation ID and two append-only stages: Started (before
any authorization/game-data SQL) and Completed (before a result may leave the
boundary). The primary key is (RequestId, Stage). Completion stores the result
status, not evidence that a client received it. If either durable write fails
or its acknowledgement is uncertain, the result is Unavailable with no data.
A partial attempt is intentionally retained (Started without Completed); no
automatic retry can fabricate an outcome. The audit writer rejects ambient/unexpected transactions and any database
whose delayed durability is not explicitly disabled. Production deployment
must configure retention/backups.

Metadata: actor ID only from trusted context; positive target ID only when an
authenticated actor is known; operation, UTC timestamp, stage and outcome.
The audit sink never gets names, passwords, raw requests, commands, IPs or SQL
exception details. Unauthenticated traffic uses one gate bucket. Saturated
requests are rejected with Unavailable without hitting either database; gate
rejection count is available in-process. They are not individually persisted.
This gate is not a distributed rate limit and is not a replacement for transport
authentication/abuse controls.

## Validation

Default no-database tests (production policy/contracts/adapters, synthetic ADO.NET):

```sh
dotnet run --project tests/NosGm.Management.SelfTest/NosGm.Management.SelfTest.csproj -c Release
```

The GitHub workflow also builds an opt-in real SQL Server suite:
a disposable SQL Server 2022 Developer container with a random masked
credential, loopback-only published port, unique test database and independent
column-scoped reader and INSERT-only writer users. No production configuration is
read. The harness tests a minimal account/character/item schema slice matching
the current EF types and applies the real staff profile, command audit and new
management audit migrations twice. It verifies projections, stable pages,
permissions, revocation, exceptions, SQL grants, concurrent actors, correlated
rows and durable start with failed completion. It cleans up the fixture and
container. This is not a full real-server gameplay, production-schema migration,
or load qualification.

Run the SQL build only with explicit isolated test settings:
```sh
dotnet build tests/NosGm.Management.SelfTest/NosGm.Management.SelfTest.csproj -c Release -p:ManagementSqlIntegration=true
```
The CI job launches the resulting executable with `--sql-integration` and
ephemeral environment variables. It refuses arbitrary host/database connection
strings and requires explicit isolation and a loopback port.

## Remaining gates before external host integration

1. Trusted request-scoped authenticated identity, secure transport, session
   lifetime, separate DB credentials and review target-level staff-account policy.
2. Green isolated SQL Server integration, Windows/legacy build and all security
   checks. Review actual deployment database schema and migration separately.
3. Operational audit retention, restricted review access, alert on orphaned
   Started records and database outage, per-actor transport rate limits, diagnostic
   monitoring and distributed concurrency if multiple hosts expose the tool.
4. Explicit approval before deploying, exposing a network API or connecting to
   real NosGM data. No merge/deploy as part of this foundation.
