# NosGM .NET 10 migration

## Goal

Move the complete NosGM repository to .NET 10 LTS without changing the verified
NosTale client protocol, login behavior, game data, database contents, or GM
operations.

This is an incremental migration. The known-good .NET Framework 4.8.1 server
remains the rollback baseline until the .NET 10 server passes the same
acceptance tests.

## Non-regression contract

Every migration wave must preserve:

- NosTale client `0.9.3.3254`.
- The exact NoS0577 login and World packet layouts.
- Regional login listeners on ports `4000` through `4009`.
- Stable Gameforge authentication and Session ID propagation.
- Master, Login, World, launcher AuthBridge, and Discord GM Bridge behavior.
- Character list, channel selection, `game_start`, and in-game entry.
- SQL Server, MongoDB, UDP, plugins, and dynamic modules.
- All ten supported cultures: English, German, French, Italian, Polish,
  Spanish, Czech, Russian, Japanese, and Chinese.
- Existing SP, item, equipment, shell, map, and combat behavior.

The working in-game session is the functional baseline. A build is not accepted
as migrated if the real client can no longer reach the same state.

## Repository inventory

| Group | Projects | Current state |
| --- | ---: | --- |
| Web, launcher, launcher tests, and tools | 17 | 14 explicitly target .NET 10; 3 Web projects inherit it |
| Cluster and authentication self-tests, authentication server, and TestKit | 4 | Explicit .NET 10 targets; isolated tests and authentication runtime |
| Foundation and cluster/authentication bridge libraries | 8 | Target both `net481` and `net10.0` |
| SDK-style legacy projects | 8 | AI, Core, DAL, GameObject, Packets, PathFinder, Pathfinder benchmark and LiveOperationsPublisher compile check retain `net481` defaults |
| Modern game modules | 2 | Temporarily target .NET 8 while the server graph is migrated |
| Remaining classic server and libraries | 17 | .NET Framework 4.8.1 only; migrate in dependency order |
| Explicit .NET 11-only projects | 12 | PacketInspector, CoreRuntime and Persistence SQL self-tests, five modern DAL profiles, modern Master.Library, World.Runtime, World.LocalHost and LocalWorld.Probe (isolated pilot only) |
| Total | 68 | Migration tracked by waves below |

The inventory above reflects the tracked projects and the classification
reported by `scripts/verify-dotnet10-foundation.ps1`: 18 explicit .NET 10
projects, three inherited Web projects, eight dual-target bridges, seventeen
classic legacy projects, ten deferred SDK-style projects, and twelve explicitly
classified .NET 11-only projects. TestKit is
an isolated .NET 10 regression executable and does not change the legacy
server target. Its dedicated workflow runs the session, Login and World
replay scenarios.

## Migration waves

| Wave | Scope | Exit condition |
| --- | --- | --- |
| 0 | Web, launcher, launcher self-tests, updater, manifest builder, and tools | Restore, build, and self-tests pass on the stable .NET 10 SDK |
| 1 | Domain, Algorithm, XMLModel, and ChickenAPI.DAL leaf libraries | SDK-style projects build for both `net481` rollback and `net10.0` migration targets |
| 2A | Configuration and Data DTO libraries | SDK-style projects build for both `net481` rollback and `net10.0` migration targets |
| 2B | Cluster contracts, Packets, PathFinder, Core, and SCS transport | Typed gRPC/Protobuf adapters replace `BinaryFormatter` and .NET Remoting |
| 3 | DAL Interface, Mapper, DAO, EF6, and Extension | SQL Server CRUD and migrations pass against a test database |
| 4 | AI, GameObject, Handler, plugins, Bazaar, and modules | Module loading, commands, inventory, combat, SP, and packet tests pass |
| 5 | Logger, Parser, ServiceManager, Master, Login, and World | Full regional login and real-client acceptance suite passes |
| 6 | Cross-platform hardening and deployment | Windows production build passes; Linux-supported services are explicitly identified and tested |

Login, Master, and World are intentionally last. Moving executable projects
before their libraries would hide compatibility problems and put the working
server at unnecessary risk.

Wave 1 deliberately keeps a dual-target bridge. The legacy solution passes
`NosGmLegacyBuild=true` and receives the `net481` assemblies, while the .NET 10
foundation workflow compiles the same sources as `net10.0`. This preserves the
known-good server while proving that the migrated leaf libraries are ready for
the modern dependency graph. `PathFinder` no longer carries an unused reference
to `NosGm.Core`; its permanent benchmark now builds directly against the live
production project. It remains in wave 2B because movement behavior is a
client-visible gameplay contract that requires benchmark and in-game parity,
not because of a Core dependency.

Wave 2A extends that bridge to `NosGm.Configuration` and `NosGm.Data`. Both
depend only on the already migrated Domain library. Their SDK conversions
explicitly exclude `ServerConfiguration.local-backup.cs` and
`Base/MappingBaseDTO.cs`, because the legacy project files never compiled those
two stale sources. `Packets` remains in wave 2B because it depends on
`NosGm.Core`. `PathFinder` remains in the same wave so its SDK conversion can be
accepted together with the production benchmark, movement tests, and real-client
behavior checks.

Wave 2B begins with a separate `NosGm.Cluster.Contracts` bridge and a .NET 10
self-test. It establishes protocol version 1, typed negotiation and health
contracts, caller/request validation, a 4 MiB message limit, bounded dispatch
policy, and a frozen inventory of all 99 legacy SCS methods. It does not route
runtime traffic or alter any Login, World, or client-facing packet. See
`docs/scs-transport-migration.md` for the vertical-slice rollout.

The authentication contract is the first service slice in wave 2B. It adds
five explicit Gameforge ticket and one-use World permit RPCs, per-operation
caller-role policy, input validation, and a machine-checked disposition for all
eight legacy authentication methods. An isolated .NET 10 runtime now hosts
those RPCs on loopback TLS with mandatory mTLS, native HTTP/2 plus Windows 10
gRPC-Web support, per-role certificate allow-lists, deadlines, replay
protection, bounded dispatch, and compatibility self-tests. The dual-target
authentication caller bridge now routes AuthBridge, Login, and World through
one explicit `SCS` or `GRPC` selector. Production still selects SCS by default;
gRPC becomes authoritative only after a coordinated restart of all three
callers with the explicit switch and their role-bound certificates. Stateful
calls are never dual-executed or automatically retried through another
transport or wire mode.

## Known blockers

### SCS serialization

`NosGm.Core` and `NosGm.SCS` use `BinaryFormatter`. Its implementation was
removed from the runtime starting with .NET 9. The unsafe compatibility package
is not an acceptable production solution.

The replacement must use an allow-listed, length-bounded message envelope. The
wire contract between NosGM processes can change only behind a versioned
adapter; the client-facing NoS0577 protocol must not change.

### Dynamic service proxies

SCS creates service proxies with `RealProxy` and types from
`System.Runtime.Remoting`. .NET Remoting is not supported on modern .NET.

Wave 2 will replace these proxies with explicit typed clients over the existing
request/reply messenger or a versioned IPC/network transport. Timeouts,
cancellation, authentication, and request correlation must be explicit.

### Windows-only APIs

The server graph contains `System.Drawing`, Windows Forms, and `System.Web`
usage. The first complete server target is therefore `net10.0-windows`.
Cross-platform work starts only after behavior parity is proven on Windows.

### Data access

EF6 remains temporarily during the runtime migration. EF Core conversion is a
separate data migration because combining both changes would make regressions
harder to isolate. `System.Data.SqlClient` use also needs to be isolated before
any later move to `Microsoft.Data.SqlClient`.

### Legacy project system

The classic graph still uses old-style project files, `packages.config`,
`app.config`, assembly redirects, and explicit compile lists. Each library must
be converted to SDK style only when its direct dependencies are ready.

## SDK policy

`global.json` requests the stable .NET 10 SDK and accepts the newest installed
10.0 feature band. This allows a maintained .NET 10 servicing SDK such as
10.0.3xx without silently moving the repository to .NET 11.

Run:

```powershell
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force
.\scripts\verify-dotnet10-foundation.ps1
```

Use `-InventoryOnly` to validate SDK discovery and project targets without
building. The default build still executes all phases in order. CI runs
`-BuildPhase Tools`, `-BuildPhase Bridges`, and `-BuildPhase Runtime` as
separate bounded steps in the same checkout. Each phase retains inventory
and contract guards. The bridge phase restores each dual-target project
once and builds both frameworks with no implicit restore, with persistent
build servers and MSBuild node reuse disabled. Command timings and normal
bridge build verbosity identify the last active operation if a runner
stalls. The final certificate and mTLS acceptance tests remain mandatory.
The longer job budget accommodates all phases; individual step timeouts
still fail the workflow instead of treating an incomplete build as green.

All foundation builds and restores use one MSBuild node, disable parallel
project-reference builds, and explicitly select the non-legacy evaluation
(`NosGmLegacyBuild=false`). This prevents concurrent writes to shared
multi-target intermediate files such as `NosGm.Cluster.Contracts.dll`
when the configuration controller or authentication self-tests traverse
the same dependency with different reference properties. Runtime self-tests
execute the serially built binaries without rebuilding. Live authentication
publish/build uses the same serial policy; certificate and network checks
are unchanged. The legacy Windows build remains independent.

## Acceptance order for every server wave

1. Restore and compile in Release.
2. Run static migration checks and unit/self-tests.
3. Run database tests against a disposable database.
4. Start Master, World, Login, and AuthBridge locally.
5. Run the existing modern-login and official-packet verification scripts.
6. Connect the authorized `0.9.3.3254` client through the regional listener.
7. Verify channel selection, character list, in-game entry, inventory, maps,
   combat, SP behavior, GM Bridge, and clean disconnect.
8. Preserve the prior runnable binaries until the wave is accepted.
