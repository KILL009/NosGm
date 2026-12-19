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
