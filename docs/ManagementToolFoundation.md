# Management Tool Foundation 4.0

Independent staff application boundary for the existing NosGM SQL Server schema.
It does not contain or restore an external application's database. Game data
remains strictly read-only; the only write surface is an append-only audit
table. Foundation 3.0 adds an explicitly enabled loopback-only HTTPS host and
an original embedded Spanish console. No public bind, game data mutation,
server configuration change or deployment is introduced. Foundation 4.0 adds
combined end-to-end HTTPS + real isolated SQL verification.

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
single transaction. Existing command authorization elsewhere is unchanged. The HTTP host opts into
LowerAuthorityOrSelf target scope: a current, known account is required, and
non-self targets must have strictly lower persisted authority. Character and
inventory owners are resolved and rechecked within the audited boundary.
Historical deleted-account command audit remains available only to the existing
capability-only in-process service, not to the HTTP console. No request may
choose its own actor or scope. Checks narrow but do not eliminate concurrent
role, ownership, or session changes.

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
uses the factory. Apply `Database/Migrations/20261227_ManagementReadAuditSessionEligibility.sql`
next for the new SessionEligibility audit operation. No code applies it automatically. Each admitted attempt has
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
authenticated actor is known; operation, UTC timestamp, stage and outcome. Successful credential verification triggers an audited
persisted session-eligibility check before issuing a session; its target is null.
Incorrect keys and transport-rejected requests never reach the database.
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
the current EF types and applies the real staff profile, command audit, management audit and
session-eligibility migrations twice. It verifies projections, stable pages,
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

## Local HTTPS console

The separate .NET 10 host in `Tools/NosGM.Management` source-links the real
production policy, DTOs and SQL adapters; it does not duplicate the policy or
change the legacy .NET Framework target. It serves a same-origin embedded
console with account, character, inventory and command-audit views; no mutation
routes, externally loaded assets, third-party scripts, browser-stored credential,
or CORS policy. It preserves 64-bit IDs as JSON strings. All displayed response
fields are inserted as text, not HTML.

- Disabled unless explicitly opted in. Bound only to 127.0.0.1 over HTTPS, exact
  Host and Origin checks, no forwarded identity, no config-based endpoint overrides.
- Generate separate high-entropy operator keys locally (never game passwords).
  Registry contains SHA-256 digests and provisioned account IDs, not raw keys.
  Credential lookup uses fixed-time digest comparison and persisted, audited
  GM/ADMIN/DEV role + enabled nonempty known capability profile.
- Random 256-bit session tokens, digest-only server memory storage; one session
  per account, absolute 15-minute lifetime, revocation on logout/rotation,
  128 total, no refresh or persistence across process restart. Cookie has
  Secure, HttpOnly, SameSite=Strict and __Host- prefix. POST requests require
  exact same Origin and X-NosGM-Request header. Session is rechecked after reads.
- No-store responses, restrictive CSP and frame denial, bounded headers/body,
  10 login attempts/minute globally (loopback), 120 API requests/minute per
  authenticated account, 30/minute unauthenticated; no queues. Existing
  shared read gate remains 32 total / 4 per actor. Rate/identity rejection
  before the audited service does not generate a database audit record.

### Operator setup (only a separately reviewed isolated database)

1. Provision an actual trusted local TLS PFX with IP SAN 127.0.0.1 and private
   key. Do not disable TLS verification. The SQL Server certificate must
   also validate normally; a trusted administrator supplies distinct
   column-scoped read-only and INSERT-only SQL logins (not sa or integrated
   privileged login). The host validates the explicit encrypted connection
   configuration; actual grants are a deployment responsibility.
2. Apply the audit migrations explicitly to the isolated database; provision
   staff permission profiles through the existing authorized process.
3. Generate a separate key locally with:
   ```sh
   dotnet run --project Tools/NosGM.Management/NosGM.Management.csproj -c Release -- --generate-key
   ```
   The key is shown **once**; store privately and configure only its digest.
   Do not use this command in CI, chat, or shared logs.
4. Set process environment variables (no committed values):
   - NOSGM_MANAGEMENT_SESSION_DIR must point to an existing absolute private directory writable by the host. See Foundation 5.0 below.
   - NOSGM_MANAGEMENT_ENABLE_LOCAL=1 (explicit opt-in).
   - NOSGM_MANAGEMENT_PORT (default 7443, loopback only).
   - NOSGM_MANAGEMENT_TLS_PFX and NOSGM_MANAGEMENT_TLS_PFX_PASSWORD
     (local certificate path and optional secret).
   - NOSGM_MANAGEMENT_KEYS: JSON array of objects with string
     accountId and keySha256 fields. Use generated digests and authorized IDs.
     Limit 128; no duplicate IDs or keys.
   - NOSGM_MANAGEMENT_READ_CONNECTION and NOSGM_MANAGEMENT_AUDIT_CONNECTION:
     distinct SQL-authenticated encrypted connection strings for the same
     reviewed database, with valid server certificate, no attach-file or
     TrustServerCertificate bypass. Never use production credentials for tests.
5. Run `dotnet run --project Tools/NosGM.Management/NosGM.Management.csproj -c Release`,
   then open https://127.0.0.1:7443 (or configured port). It does not run
   migrations or automatically connect to any preexisting configuration.
   Connection factories open SQL only when an audited request is admitted.

### Host verification

```sh
dotnet run --project Tools/NosGM.Management/NosGM.Management.csproj -c Release -- --self-test
```

This launches the actual host on an ephemeral loopback HTTPS port with a
freshly generated pinned test certificate, synthetic credentials and game data,
then exercises HTTP endpoints and closes the server. It does not use the
operator environment or SQL credentials. CI also runs the actual isolated SQL
Server integration suite, including strict target policy and eligibility.
A separate, locked Playwright browser smoke check in CI uses the actual embedded
assets and synthetic intercepted API responses to verify the login, session
cleanup, text-only rendering, character table and mobile layout; uploads
synthetic desktop/mobile screenshots. It cannot reach external sites.
Foundation 4.0 additionally builds the actual .NET 10 host with
`-p:ManagementSqlHostIntegration=true` in CI only. It reuses the SQL fixture
provisioner to create a fresh unique test database on the disposable container,
applies the same migrations, then starts the actual loopback HTTPS host with
a pinned ephemeral certificate and real least-privilege SQL connections. Ten
combined scenarios verify credential eligibility, scoped projection, real
permission/role changes, audit unavailability and partial writes, concurrent
actors, and in-flight logout with payload withheld. The opt-in test entrypoint
`--sql-host-integration` is unavailable in the default build, and the
opt-in binary is built into a separate non-publishable output directory; the test uses
the disposable fixture's generated credentials only. No operator settings,
game server, or production database is touched. The independently tested
production host requires a trusted SQL TLS certificate; the isolated fixture
uses test-only loopback certificate trust. This still does not qualify a
production deployment.

## Remaining gates before any nonlocal or production use

- Green host, combined HTTPS + isolated SQL Server, legacy Windows and all existing security
  checks. Review actual deployment schema and both migrations independently.
- Independently provision and inspect real grants, TLS trust, identity/key
  provisioning and rotation process (consider centrally managed SSO/MFA before
  any network-facing deployment); no public bind or trusted reverse proxy
  integration in this phase.
- Operational audit retention/backups, restricted review access, alert on
  incomplete Started records and database outage; separate durable security
  telemetry for invalid-key attempts, transport rejections and logout;
  distributed/session rate limits if multi-host.
- Final target/ownership checks and session revalidation narrow race windows
  but do not create a single transactional authorization barrier.
- Obtain explicit approval before deployment or touching real NosGM data.

## Foundation 5.0 local operations

Run the host with --check-config before enabling it. This checks local settings, certificate dates and key presence, probes a temporary file in the journal directory and runs SELECT 1 on both connections without opening a listener. Review schema, grants and certificate trust separately.

Restrict the directory to the service identity and authorized operators. Use one directory per instance. Daily UTC JSONL files contain event name, timestamp and verified account ID when available. Invalid credentials omit identity. Issuance requires a flushed event. Logout revokes first even if disk writes fail. Monitor stderr for lost events, protect archives and set retention externally. Malformed requests, throttling and passive expiry are outside this journal.

For scheduled checks run --audit-status separately with NOSGM_MANAGEMENT_MONITOR_CONNECTION, a dedicated encrypted SQL login with SELECT on dbo.ManagementReadAudit. Keep this credential outside the web host. Exit 0 means clear, 1 indicates an error and 2 reports starts older than five minutes lacking completion. Investigate long reads or failed completions before taking action. No automatic repair or deletion.

## Foundation 8.0 local server status

Set NOSGM_MANAGEMENT_STATUS_DIR on Master and Management to the same existing private local directory. Use a separate directory per Master, writable by Master only and readable by Management. Restart both processes. Without it the optional publisher stays off. Master samples registered channels, account counts and working set every ten seconds. Counts use ConnectedWorld and can change during sampling. No account identifiers, addresses or keys are published.

Open Estado del servidor and use Actualizar estado to request a fresh audited eligibility check. All eligible staff can view aggregates. The displayed check time includes authorization and audit, not gameplay latency. Missing, malformed or older than 30 second reports are unavailable. The console hides expired results. A failed check does not establish that SQL is down. No remote control or public listener is enabled.

## Foundation 9.0 session charts

The server view keeps the last 60 successful status checks in tab memory. Times are local receipt times. Refreshes can observe the same Master sample. Missing Master data leaves gaps in account and memory plots, while the audited SQL check duration remains available. Lines break across intervals over 30 seconds. Peaks are local to the retained window. Each chart uses an independent scale from zero. Expand the table for exact displayed values.

Automatic checks are opt-in, scheduled 15 seconds after completion and paused in hidden tabs. Leaving the view disables automatic checks. Logout, session replacement and failed status checks clear the buffer. Borrar historial only clears this local display and never modifies durable audits.

## Foundation 10.0 permission review rehearsal

Use Revisión de permisos with a target account ID. A Security-authorized staff member can propose one named capability for a lower-authority account. Another independently authorized account must confirm the target ID and approve or reject. The author and target cannot decide. These records are advisory only. They never change a profile or authorize later execution. Current effective permissions are not inferred from proposals.

## Foundation 11.0 review recovery and baseline

After the session eligibility migration, apply 20261228_ManagementReadAuditPermissionReview.sql for operation 7 in a reviewed deployment. It extends the audit constraint only. The host never applies migrations. Security and strict target checks protect profile reads. The displayed categories use the console eligibility rules, not the complete in-game command policy. No active eligible profile means no effective console permissions. Proposed category differences and reversal hints are hypothetical. There is no execution or rollback writer.

Keep the current and previous UTC reviews-YYYYMMDD.jsonl files in the private session directory, one host per directory. The first authorized review loads both files. Preserve them intact across restarts. Missing files are treated as empty. Invalid records or files above 16 MiB block reviews until repaired and restarted. Restrict write access and back up the directory externally. The journal is not tamper-proof. Do not remove decision files independently of their proposals.

Up to 256 pending requests are allowed. They expire 30 minutes from creation. The UI shows the latest 100 proposals per target created within 24 hours. Changed effective masks and legacy proposals without a baseline cannot be approved. Reject or let them expire and propose again. Baselines compare current masks, not intermediate changes. On an ambiguous response check history before retrying.

## Foundation 12.0 read-only investigation

Choose Investigar personaje, a character ID and an inventory type. Existing audited reads require Investigation, Economy and Security. Owner identity is checked again before returning the report. Reads are sequential and do not form a transactional snapshot. Inventory coverage is the first 100 rows of one type. Activity is the latest 25 GM command outcomes by account, excluding raw commands, credentials and names. Truncation flags indicate additional rows.

Repeated instance IDs, repeated slots, empty GUIDs and nonpositive amounts are review signals only. Ordinary stacks sharing a VNum are expected. The report cannot establish duplication, gold movements or player login history. No enforcement actions are triggered. JSON export copies the displayed snapshot locally without a separate download audit. Restrict access and delete downloaded files after use.

## Foundation 13.0 economic history

Apply 20261229_ManagementReadAuditEconomy.sql after the permission review audit migration in a reviewed environment. The five existing TradeOperation and Bazaar operation migrations from 20260720 must be present. Review the column-specific SELECT grants in tests/NosGm.Management.SelfTest/SqlIntegrationChecks.cs for the actual reader identity. Never run the test fixture against production. A missing source or denied grant fails the report. No automatic migrations.

Historial económico requires Investigation, Economy and Security. Scope follows the current character owner. Results show completed trades from either side, seller listings, price changes and recollections, and buyer purchases. No counterparty identity or balances are returned. Listing IDs relate bazaar events. Amount is affected item count for trades. Null deltas mean the source did not record that balance. Totals and JSON downloads cover one page only. Downloads are local copies without a separate audit. Treat them as private.

Flags identify inconsistent combined trade balances, purchase stock or cost, listing stock or tax, collection proceeds or quantities, invalid trades and negative new prices. At most one flag is shown per event. These checks do not establish item duplication. Repeated listing IDs are normal. This is not a complete gold ledger. Test query plans on a staging copy before enabling high-volume use.

## Foundation 14.0 economic case review

Historial económico shows new signals on the selected page and all saved cases for that character. Gold and stock mismatches have high review priority. Other signals have normal priority. No priority proves fraud. Opening a case rechecks the original operation on the selected page. If pagination changed, refresh. Resolve or dismiss active cases and reopen closed ones. Concurrent decisions use the expected history length. Every request uses the same audited economy authorization and current character owner scope.

One management process per private session directory. Each economy-{characterId}.json stores opening evidence plus actor IDs, decisions and UTC times. The service flushes a temporary file and replaces the previous file. Restrict access, back up and manage retention externally. These files are not tamper-proof. Limits per character are 256 cases, 64 events per case and 4 MiB. No automatic deletion. At capacity archive under operator supervision before further writes. Malformed files may block access to the character report. The exported JSON includes the current page and all saved cases for that character. No sanctions, inventory mutations or gold adjustments.

## Foundation 15.0 case inbox

Bandeja de casos checks up to eight character files per batch using the existing audited economy policy. Results omit inaccessible characters. Empty batches may precede more results. Search, priority, last-change UTC date, state and counts apply to the current batch. Reload after changes. Each visible row links to the character case list. Assignment is voluntary. Only the assignee may release or close a claimed case. Closing clears ownership. Unassigned cases may still be resolved directly. Concurrent transitions use the existing history version. Assignment never grants access. If the assignee loses access, the claim remains until access is restored or an operator reviews the private files offline. Existing single-host and event limits apply.

## Foundation 16.0 · Prueba local en Windows

1. Usa una copia aislada con datos sintéticos, un directorio privado por instancia y el SDK .NET 10. Desde la raíz de la rama del PR, comprueba la compilación sin iniciar el servidor.

```powershell
$project = "Tools/NosGM.Management/NosGM.Management.csproj"
dotnet build $project -c Release
dotnet run --project $project -c Release --no-build -- --self-test
```

2. Revisa con el administrador de la base de pruebas las migraciones de auditoría hasta la operación 8 y las cinco tablas económicas indicadas en Foundation 13.0. Usa credenciales SQL distintas para lectura limitada e inserción de auditorías. No ejecutes el código de preparación de las pruebas sobre una base existente.
3. Configura en el proceso las variables de Foundation 3.0 para el PFX de confianza válido para 127.0.0.1, las claves independientes, las conexiones y NOSGM_MANAGEMENT_SESSION_DIR. Elige una carpeta de pruebas vacía fuera del repositorio. Para métricas del Master, configura además la carpeta de Foundation 8.0. No publiques secretos en capturas, archivos de código o registros.
4. Comprueba la configuración antes de habilitar la escucha local. El diagnóstico no verifica todos los permisos del esquema.

```powershell
dotnet run --project $project -c Release --no-build -- --check-config
if ($LASTEXITCODE -ne 0) { throw "Revisa la configuración local" }
$env:NOSGM_MANAGEMENT_ENABLE_LOCAL = "1"
dotnet run --project $project -c Release --no-build
```

5. Abre https://127.0.0.1:7443 con el puerto predeterminado. Detente si el navegador rechaza el certificado. Usa dos sesiones de prueba independientes. Abre una alerta sintética con un GM y toma el caso. Comprueba que otro GM no pueda asumirlo. Con un ADMIN de mayor rango, verifica la evidencia y confirma la reasignación. Revisa que el historial conserve ambos responsables y que el anterior no pueda cerrarlo. El supervisor debe tener Investigación, Economía, Seguridad y Operaciones. También puede liberar el caso para que otra persona lo tome. Si el responsable anterior ya no existe, se rechaza la transferencia.
6. Abre Bandeja de casos y pulsa Consolidar. Los indicadores excluyen los filtros y cubren hasta diez lotes de ocho personajes. Las consultas son secuenciales, con autorización independiente y sin instantánea transaccional. Si cambia el conjunto de archivos, vuelve a consolidar. La alerta de 48 horas usa el reloj del navegador y el último evento de casos activos. No reasigna automáticamente. Verifica que un caso cerrado antiguo no aparezca en el filtro de inactividad.
7. Cierra sesión y comprueba que desaparezcan los datos. Detén el proceso con Ctrl+C y ejecuta `Remove-Item Env:NOSGM_MANAGEMENT_ENABLE_LOCAL -ErrorAction SilentlyContinue`. Cierra la terminal de pruebas. Conserva los registros privados según tu política de retención. No se aplican cambios de oro, permisos o inventarios.

## Foundation 17.0 · Paquete portátil

En la ejecución de Management read foundation descarga NosGM-Management-win-x64. Extrae todos los archivos y sigue LEEME.txt. Configurar.cmd llama al asistente interactivo --setup para una cuenta. La ejecución sin argumentos sigue desactivada por defecto. El asistente reutiliza las validaciones de configuración y verifica el certificado para 127.0.0.1. Solo inicia el servicio tras confirmar INICIAR. No instala certificados ni realiza migraciones. La configuración manual de Foundation 16.0 sigue disponible.

## Foundation 18.0

Exact account and character names travel in same-origin JSON POST bodies, never query strings. Names are not added to the audit. A durable start with null target precedes resolution. Resolution uses a null target for both stages. A second audited read records the authorized ID on both stages and checks the returned name. Existing operations 1 and 2, role checks, read limits and target rechecks apply. Ambiguous names give no match. No new SQL grants or schema changes.

Inventory tiles and character sheets project the current authorized page. Optional private JSON labels are untrusted text, never HTML or URLs. Labels clear at logout. See Portable/LEEME.txt for the schema and optional Windows per-user DPAPI profile. Interactive --setup remains temporary. --save-setup requires GUARDAR after validation and refuses overwrite. --resume still requires INICIAR and separate web authentication. Never use a shared Windows account for protected profiles.

## Foundation 19.0

Optional GET /api/characters/{id}/sheet requires Investigation, Economy and Security. GET /api/characters/{id}/inventory?type=Main&details=1 uses the inventory policy. Both require the strict target scope and existing audited operations 2 and 4. No extra columns are queried on basic reads. Review Tools/NosGM.Management/Portable/Permisos19.txt for the exact optional grants in the isolated copy only. No schema change or write grant is needed. Other SQL clients using the reader login can read the additional columns too. Keep that credential private.

The browser can merge authorized local labels from a JSON array or an Item.dat and matching item translation pair. Large, invalid and unmapped names are skipped in DAT imports. Only local names and text symbols are exported. PNGs are decoded into bounded canvases in memory and released on session end. No external API requests, accounts or inventory data enter the catalog. Inventory attributes are persisted instance values and color groups are presentation hints. No effects are inferred from an unknown ID.
