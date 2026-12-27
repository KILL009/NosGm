# Management Tool Foundation 1.0

An independent, read-only staff application boundary for the existing NosGM SQL Server
schema. It neither contains nor attempts to restore an external application's database.
No migration, new table, network listener, UI, write operation or deployment is
introduced.

## Components

- `NosGm.Data/Management/ManagementReadContracts.cs`: minimal immutable response DTOs,
  status, bounded pages, authenticated identity and read-store contracts.
- `NosGm.DAL/Management/ManagementReadService.cs`: per-operation fail-closed policy,
  argument validation, paging and sanitized responses.
- `NosGm.DAL.DAO/ManagementReadDAO.cs`: fixed parameterized SELECTs against
  existing account, character, inventory, staff profile and command audit tables.
  Uses a trusted, explicitly supplied SQL Server connection factory to avoid EF
  initializers, implicit database creation and configuration side effects.
- `ManagementReadFactory`: composition entry point for trusted server code only.
- `tests/NosGm.Management.SelfTest`: compiles the actual
  contracts, service, DAO and factory under .NET 10 and exercises them with
  synthetic stores/ADO.NET readers. The existing
  Windows build checks the legacy .NET Framework adapter/project.

## Authorization and read surface

All operations require an authenticated positive account ID resolved from trusted
server context; a fresh persisted GM, ADMIN or DEV authority; an explicitly
enabled staff permission profile; and the exact required known capability bits.
No role (including DEV) bypasses this rule. A missing profile, invalid role or
unknown permission bits are denied. A store error is unavailable, not an empty
success. Authorization runs before consulting target data and before returning
validation errors. Existing command authorization elsewhere is unchanged.

| Operation | Permission | Data |
|---|---|---|
| GetAccount | Investigation | Account ID, name, authority |
| GetCharacter | Investigation | IDs, name and levels |
| GetCharacters | Investigation | Characters scoped by account ID |
| GetInventory | Investigation AND Economy | Persisted item instance ID, character ID, inventory type, slot, item number, amount |
| GetAudit | Security | Command audit ID, actor account ID, UTC timestamp and outcome |

No email addresses, passwords, verification tokens, IP addresses, raw commands,
session IDs, failure details, or unrestricted entity/DTO objects are returned.
No wildcard or bulk account search. Inventory is persisted state, not in-memory
live inventory. Audit can be queried for a historic account ID (even if deleted).
Lists use stable sort keys and fetch at most 101 rows (page size 1–100, offset
0–10,000). Offset pages are not snapshot-consistent across concurrent mutations.

## Validation

```sh
dotnet run --project tests/NosGm.Management.SelfTest/NosGm.Management.SelfTest.csproj --configuration Release
```

Tests cover every operation, missing/disabled profiles, low and undefined roles,
unknown capability bits, fresh authorization after revocation, role separation,
input validation, bounded scopes, independent concurrent identities, result
immutability and data minimization. They require no private database. They do
not establish SQL schema compatibility at runtime.

## Required gates before a host can expose this boundary

1. A trusted authenticated request-scoped identity implementation (no actor ID in
   caller-controlled payloads), a fresh SQL Server connection factory with
   read-only credentials, secure transport and session lifetime handling.
2. An isolated SQL Server integration suite using existing migrations and
   synthetic data; validate parameter types, ordering, scoped reads, absent
   tables, database errors, and connection/revocation behavior.
3. Durable read-access audit with actor, query kind, target, result, correlation
   and timestamp; no sensitive inputs. Rate limits and operational diagnostics.
4. Race and revocation policy (authorization is checked per request, not a
   transactional revocation barrier during an in-flight read), least privilege
   database credentials, and review of target-level access for staff accounts.
5. Full Windows build and security checks. No production access until reviewed.
