# NosGM .NET 11 migration — wave 1 (opt-in pilot)

## Decision and baseline

The new migration objective is .NET 11; PRs #299 (Specialist/SQL) and #292 (economic persistence) are paused, not merged or imported. Base: main at `4115745e0158e904c7e88bc19d10d189a511a3b1`. Preserve the original master roadmap and .NET 10 migration document as historical references. Microsoft released .NET 11 on November 10, 2026; the current servicing version on December 18 is 11.0.1 (SDK 11.0.101, released December 8), STS supported until November 14, 2028: https://dotnet.microsoft.com/en-us/platform/support/policy and https://dotnet.microsoft.com/en-us/download/dotnet/11.0.

Keep the repository's stable .NET 10 root SDK selection, existing CI, packages, production binaries, SQL and live-client baseline unchanged until each pilot is accepted. Wave 1 adds an actual `net11.0` compilation path, not an SDK-only test. The opt-in property is `NosGmNet11Pilot=true`. It swaps the modern target in eight bridge projects while preserving net481; eleven standalone modern projects opt in; three Web projects inherit their pilot target. Each unsupported legacy or launcher project remains unchanged. The historical inventory in the previous migration document is 56 projects; no repository-wide completion percentage is implied by this pilot.

| Wave | Scope | Acceptance |
| --- | --- | --- |
| 1 | 8 bridges (Domain, Algorithm, ChickenAPI.DAL, Data, Configuration, XMLModel, Cluster.Contracts, Authentication.Client), 7 tools, 4 authentication/TestKit projects, 3 Web projects | Default/pilot/legacy target evaluation, net481 and net11 bridge builds, 22 real modern targets, actual net11 runtime self-tests |
| 2 | Launcher, updater, manifest, Steam/x86 NativeAOT and tests | Audit and align .NET 11 servicing packages/RIDs, verify compiled x86 payload/hash, update packaging/runbooks and Windows client tests |
| 3 | Core, Packets, PathFinder, AI; finish typed gRPC and remove unsafe serialization/remoting | Production dependency graph, deterministic pathfinding/packet/security parity; no unsafe compatibility fallback |
| 4 | EF6/DAL interfaces, DAO, Mapper and Extension | SDK-style conversion and disposable SQL Server integration, rollback/idempotency/Antidupe; no schema or EF Core migration bundled with the runtime port |
| 5 | GameObject, Handler, modules, Plugin, Login, Master, World, Logger, Parser, ServiceManager | Complete graph and regional real-client protocol, gameplay, inventory, GM operations and load parity |
| 6 | Deploy and retire legacy only after owner approval | Security scan, rollback rehearsal, operational/hosting compatibility, verified performance and end-to-end acceptance |

## Reproduction and rollback

CI uses a disposable GitHub checkout, pinned `eng/dotnet11/global.json`, two independent Windows jobs (bridges/auth and tools/web), and the existing .NET 10 checks still run as before. The pilot selects the exact SDK and a patched .NET 11 runtime, checks evaluated MSBuild target properties, serializes restores/builds, leaves NuGet audit enabled, verifies each runtimeconfig target, and executes compiled self-test DLLs directly. It does not deploy services or access live SQL. For local reproduction, install SDK 11.0.101 and use a **separate clean git worktree**, not the live server checkout:

```powershell
# Run from the repository; replace the destination with an unused path.
git worktree add --detach ../NosGM-net11-pilot HEAD
Push-Location ../NosGM-net11-pilot
Copy-Item eng/dotnet11/global.json global.json -Force
./scripts/verify-dotnet11-pilot.ps1 -Phase All
Pop-Location
```

The temporary worktree has a deliberate uncommitted global.json change. Remove it only after checking that no other work has been created there. Normal builds omit the pilot property; no change to their targets or SDK selector is required. Restore intermediate assets are isolated under obj/net11-pilot; existing source exclusions and net481 compatibility remain in place. No package upgrades, warning suppressions or gameplay/database changes are included in this wave.

A successful pilot is not a production migration: the SQL workload, NativeAOT change, launcher, remaining legacy servers, live client and performance are subsequent independent acceptance gates.
