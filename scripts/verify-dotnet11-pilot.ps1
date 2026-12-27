[CmdletBinding()]
param([ValidateSet("All", "BridgesAuth", "ToolsWeb", "Launcher", "CoreRuntime", "Persistence", "GrpcLive")][string]$Phase = "All")

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$pilotSdk = (Get-Content -LiteralPath (Join-Path $root "eng/dotnet11/global.json") -Raw | ConvertFrom-Json).sdk.version

# The CI job stages its pinned SDK in a disposable checkout; the committed root
# global.json and all existing .NET 10 checks remain unchanged.
function Invoke-DotNet([string[]]$Arguments) {
    Write-Host "[dotnet] $($Arguments -join ' ')"
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed ($LASTEXITCODE): $($Arguments -join ' ')" }
}

function Assert-Target([string]$Project, [bool]$Pilot, [bool]$Legacy, [string]$Framework, [string]$Frameworks) {
    $selection = if ($Pilot) { "true" } else { "false" }
    $legacySelection = if ($Legacy) { "true" } else { "false" }
    $output = @(& dotnet msbuild $Project -nologo "-p:NosGmNet11Pilot=$selection" "-p:NosGmLegacyBuild=$legacySelection" "-getProperty:TargetFramework,TargetFrameworks,BaseIntermediateOutputPath,MSBuildProjectExtensionsPath,DefaultItemExcludes")
    if ($LASTEXITCODE -ne 0) { throw "MSBuild target evaluation failed: $Project" }
    $properties = ($output -join [Environment]::NewLine | ConvertFrom-Json).Properties
    if ([string]$properties.TargetFramework -cne $Framework -or [string]$properties.TargetFrameworks -cne $Frameworks) {
        throw "Unexpected targets for $Project (pilot=$selection legacy=$legacySelection): $($properties.TargetFramework) / $($properties.TargetFrameworks)"
    }
    if ($Pilot -and -not $Legacy) {
        $base = [IO.Path]::GetFullPath([string]$properties.BaseIntermediateOutputPath, (Split-Path -Parent (Resolve-Path $Project).Path))
        $extensions = [IO.Path]::GetFullPath([string]$properties.MSBuildProjectExtensionsPath, (Split-Path -Parent (Resolve-Path $Project).Path))
        if ($base.TrimEnd('\','/') -ne $extensions.TrimEnd('\','/') -or
            $base.TrimEnd('\','/') -notmatch '[\\/]obj[\\/]net11-pilot$' -or
            [string]$properties.DefaultItemExcludes -notmatch 'obj[\\/]\*\*') {
            throw "Pilot intermediate output paths or source exclusions diverged: $Project"
        }
    }
    Write-Host "[PASS] Evaluated $Project pilot=$selection legacy=$legacySelection -> $Framework $Frameworks"
}

$serial = @("-m:1", "-nodeReuse:false", "-p:BuildInParallel=false",
    "-p:NosGmLegacyBuild=false", "-p:NosGmNet11Pilot=true", "-p:NuGetAudit=true", "-warnAsError:MSB3539")

function Build-Pilot([string]$Project) {
    Assert-Target $Project $false $false "net10.0" ""
    Assert-Target $Project $true $false "net11.0" ""
    Invoke-DotNet (@("build", $Project, "-c", "Release", "-f", "net11.0", "--disable-build-servers", "--nologo") + $serial)
}

function Run-Pilot([string]$Project, [string[]]$TestArguments = @()) {
    # Execute the actual already-built .NET 11 test binary. No fallback.
    $name = [IO.Path]::GetFileNameWithoutExtension($Project)
    $directory = Join-Path (Split-Path -Parent $Project) "bin/Release/net11.0"
    $binary = Join-Path $directory "$name.dll"
    $runtimePath = Join-Path $directory "$name.runtimeconfig.json"
    if (-not (Test-Path -LiteralPath $binary -PathType Leaf) -or
        -not (Test-Path -LiteralPath $runtimePath -PathType Leaf)) {
        throw "Missing actual .NET 11 build output: $Project"
    }
    $config = Get-Content -LiteralPath $runtimePath -Raw | ConvertFrom-Json
    if ($config.runtimeOptions.tfm -cne "net11.0") {
        throw "Unexpected runtime target: $runtimePath"
    }
    # Self-tests are isolated; never supply production credentials or databases.
    Invoke-DotNet (@($binary) + $TestArguments)
    Write-Host "[PASS] Executed real .NET 11 self-test: $name"
}

$bridges = @(
    "Data/NosGm.Algorithm/NosGm.Algorithm.csproj",
    "Data/NosGm.ChickenAPI/ChickenAPI.DAL/ChickenAPI.DAL.csproj",
    "Data/NosGm.DAL/NosGm.Data/NosGm.Data.csproj",
    "Data/NosGm.Domain/NosGm.Domain.csproj",
    "Data/NosGm.Configuration/NosGm.Configuration.csproj",
    "Data/NosGm.XMLModel/NosGm.XMLModel.csproj",
    "Data/NosGm.Cluster.Contracts/NosGm.Cluster.Contracts.csproj",
    "Data/NosGm.Authentication.Client/NosGm.Authentication.Client.csproj"
)
$authentication = @(
    "tests/NosGm.Cluster.Contracts.SelfTest/NosGm.Cluster.Contracts.SelfTest.csproj",
    "Data/NosGm.Program/NosGm.Authentication.Server/NosGm.Authentication.Server.csproj",
    "tests/NosGm.Authentication.Runtime.SelfTest/NosGm.Authentication.Runtime.SelfTest.csproj"
)
$tools = @(
    "Tools/NosGM.ClientThemeEditor/NosGM.ClientThemeEditor.csproj",
    "Tools/NosGM.ConfigurationRuntimeController/NosGM.ConfigurationRuntimeController.csproj",
    "Tools/NosGM.DataUpdater/NosGM.DataUpdater.csproj",
    "Tools/NosGM.LoadTest/NosGM.LoadTest.csproj",
    "Tools/NosGM.PacketCatalog/NosGM.PacketCatalog.csproj",
    "Tools/NosGM.ResourceExplorer/NosGM.ResourceExplorer.csproj",
    "Tools/NosGM.TimeSpaceParser/NosGM.TimeSpaceParser.csproj"
)
$web = @(
    "Web/src/NosGM.Web.Contracts/NosGM.Web.Contracts.csproj",
    "Web/src/NosGM.Web/NosGM.Web.csproj",
    "Web/tests/NosGM.Web.SelfTest/NosGM.Web.SelfTest.csproj"
)

Push-Location $root
try {
    $version = (& dotnet --version).Trim()
    if ($LASTEXITCODE -ne 0 -or $version -cne $pilotSdk) {
        throw "Expected pinned SDK $pilotSdk; got $version. Use an isolated checkout with eng/dotnet11/global.json staged at its root."
    }
    Invoke-DotNet @("--info")
    $runtimes = @(& dotnet --list-runtimes)
    if ($LASTEXITCODE -ne 0 -or
        -not ($runtimes | Where-Object { $_ -match '^Microsoft\.NETCore\.App 11\.0\.[1-9][0-9]* ' }) -or
        -not ($runtimes | Where-Object { $_ -match '^Microsoft\.AspNetCore\.App 11\.0\.[1-9][0-9]* ' })) {
        throw "Patched .NET 11 runtime and ASP.NET Core runtime required."
    }

    if ($Phase -in @("All", "BridgesAuth")) {
        foreach ($project in $bridges) {
            Assert-Target $project $false $false "" "net481;net10.0"
            Assert-Target $project $true $false "" "net481;net11.0"
            Assert-Target $project $true $true "net481" ""
            Invoke-DotNet (@("restore", $project, "--disable-build-servers", "--verbosity", "normal") + $serial)
            foreach ($framework in @("net481", "net11.0")) {
                Invoke-DotNet (@("build", $project, "-c", "Release", "-f", $framework,
                    "--no-restore", "--disable-build-servers", "--nologo") + $serial)
            }
        }
        foreach ($project in $authentication) { Build-Pilot $project }
        Run-Pilot "tests/NosGm.Cluster.Contracts.SelfTest/NosGm.Cluster.Contracts.SelfTest.csproj"
        Run-Pilot "tests/NosGm.Authentication.Runtime.SelfTest/NosGm.Authentication.Runtime.SelfTest.csproj"
    }

    if ($Phase -in @("All", "ToolsWeb")) {
        foreach ($project in $tools) { Build-Pilot $project }
        foreach ($project in $web) {
            Assert-Target $project $false $false "net10.0" ""
            Assert-Target $project $true $false "net11.0" ""
        }
        Invoke-DotNet (@("build", "Web/NosGM.Web.sln", "-c", "Release", "--disable-build-servers", "--nologo") + $serial)
        Run-Pilot "Web/tests/NosGM.Web.SelfTest/NosGM.Web.SelfTest.csproj"
        Run-Pilot "Tools/NosGM.LoadTest/NosGM.LoadTest.csproj" @("--self-test")
        Run-Pilot "Tools/NosGM.PacketCatalog/NosGM.PacketCatalog.csproj" @("self-test")
        Run-Pilot "Tools/NosGM.TimeSpaceParser/NosGM.TimeSpaceParser.csproj" @("self-test")
        Run-Pilot "Tools/NosGM.ResourceExplorer/NosGM.ResourceExplorer.csproj" @("self-test")
        Run-Pilot "Tools/NosGM.ClientThemeEditor/NosGM.ClientThemeEditor.csproj" @("self-test")
        $testKit = "tests/NosGM.TestKit/NosGM.TestKit.csproj"
        Build-Pilot $testKit
        Run-Pilot $testKit
    }

    if ($Phase -in @("All", "Launcher")) {
        foreach ($project in @(
            "Launcher/src/NosGM.Launcher/NosGM.Launcher.csproj",
            "Launcher/src/NosGM.SteamAuthStub/NosGM.SteamAuthStub.csproj",
            "Launcher/src/NosGM.Updater.Core/NosGM.Updater.Core.csproj",
            "Launcher/src/NosGM.ManifestBuilder/NosGM.ManifestBuilder.csproj",
            "Launcher/tests/NosGM.Updater.SelfTest/NosGM.Updater.SelfTest.csproj",
            "Launcher/tests/NosGM.GameforgePipe.SelfTest/NosGM.GameforgePipe.SelfTest.csproj",
            "Launcher/tests/NosGM.SteamClient.SelfTest/NosGM.SteamClient.SelfTest.csproj"
        )) {
            $suffix = if ($project -match 'NosGM\.(Launcher|GameforgePipe\.SelfTest|SteamClient\.SelfTest)\.csproj$') { "-windows" } else { "" }
            Assert-Target $project $false $false "net10.0$suffix" ""
            Assert-Target $project $true $false "net11.0$suffix" ""
        }
        if (-not ($runtimes | Where-Object { $_ -match '^Microsoft\.WindowsDesktop\.App 11\.0\.[1-9][0-9]* ' })) {
            throw "Patched .NET 11 Windows Desktop runtime required."
        }
        & ./Launcher/scripts/verify-nativeaot-security.ps1 -Net11Pilot
        & ./scripts/verify-launcher.ps1
        & ./scripts/verify-launcher-auth-bridge.ps1
        & ./scripts/verify-discord-rich-presence.ps1
        & ./scripts/verify-launcher-live-content.ps1
    }

    if ($Phase -in @("All", "Persistence")) {
        $strict = @($serial | Where-Object { $_ -notlike "-warnAsError:*" }) + @(
            "-p:NuGetAuditMode=all", "-warnAsError:MSB3539;NU1701;NU1702;NU1605;MSB3277;NU1900;NU1901;NU1902;NU1903;NU1904;NU1905")
        $sqlTest = "tests/NosGM.Persistence.Sql.SelfTest/NosGM.Persistence.Sql.SelfTest.csproj"
        foreach ($name in @("NosGm.DAL.Interface", "NosGm.DAL.EF", "NosGm.Mapper", "NosGm.DAL.DAO", "NosGm.DAL")) {
            Assert-Target "Data/NosGm.DAL/Modern/$name/$name.csproj" $true $false "net11.0" ""
        }
        Assert-Target "Data/NosGm.Program/NosGm.World.Runtime/NosGm.World.Runtime.csproj" $true $false "net11.0" ""
        Assert-Target $sqlTest $true $false "net11.0" ""
        Invoke-DotNet (@("build", $sqlTest, "-c", "Release", "-f", "net11.0", "--disable-build-servers", "--nologo") + $strict)
        $assets = Get-Content -LiteralPath "tests/NosGM.Persistence.Sql.SelfTest/obj/net11-pilot/project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
        if (-not $assets.targets.ContainsKey("net11.0") -or
            @($assets.libraries.Keys | Where-Object { $_ -match '^(NosGm\.LogServer|Microsoft\.EntityFrameworkCore(?:\.[^/]+)?|Z\.EntityFramework\.Extensions|System\.Runtime\.Serialization\.Formatters|System\.Runtime\.Remoting)/' }).Count -gt 0) {
            throw "Modern persistence graph contains a legacy or unsupported dependency."
        }
        foreach ($entry in @("NosGm.DAL.Interface", "NosGm.DAL.EF", "NosGm.Mapper", "NosGm.DAL.DAO", "NosGm.DAL", "NosGm.Data", "NosGm.Core", "NosGm.World.Runtime", "NosGm.Master.Library", "NosGm.Authentication.Client", "NosGm.Cluster.Contracts")) {
            $matches = @($assets.targets["net11.0"].Keys | Where-Object { $_ -like "$entry/*" })
            if ($matches.Count -ne 1 -or $assets.libraries[$matches[0]].type -ne "project") {
                throw "Expected real project in modern persistence graph: $entry"
            }
        }
        foreach ($dependency in @("EntityFramework/6.5.2", "Microsoft.EntityFramework.SqlServer/6.5.2", "Microsoft.Data.SqlClient/6.1.5", "System.Security.Cryptography.Pkcs/11.0.1")) {
            if (-not $assets.targets["net11.0"].ContainsKey($dependency)) { throw "Expected pinned dependency: $dependency" }
        }
        # Build the existing managed certificate generator with the same strict audit policy.
        $selfTest = "tests/NosGm.Authentication.Runtime.SelfTest/NosGm.Authentication.Runtime.SelfTest.csproj"
        Assert-Target $selfTest $true $false "net11.0" ""
        Invoke-DotNet (@("build", $selfTest, "-c", "Release", "-f", "net11.0", "--disable-build-servers", "--nologo") + $strict)
        & ./scripts/verify-dotnet11-trade-sql.ps1
        & ./scripts/start-local-world.ps1 -Connections 6 -Mode check
        & ./scripts/start-local-world.ps1 -Connections 6 -Mode transfer
        & ./scripts/start-local-world.ps1 -Connections 6 -Mode handoff
        & ./scripts/start-local-world.ps1 -Connections 6 -Mode authority
        & ./scripts/start-local-world.ps1 -Connections 10 -Mode load
        & ./scripts/start-local-world.ps1 -Connections 100 -Mode load
        & ./scripts/start-local-world.ps1 -Connections 10 -Mode load -Channels 3
        & ./scripts/start-local-world.ps1 -Connections 84 -Mode load -Channels 3
        & ./scripts/start-local-world.ps1 -Connections 10 -Mode load -Channels 3 -SharedCatalog
        Write-Host "[PASS] Foundation 4.0 real modern persistence graph and SQL integration."
        Write-Host "[PASS] Foundation 15 service assembly, isolated SQL composition and recovery."
    }

    if ($Phase -in @("All", "GrpcLive")) {
        # This is the same live role-isolation/one-use permit/callback suite used by .NET 10.
        # It is not a cutover of the legacy Master or World process.
        $strict = @($serial | Where-Object { $_ -notlike "-warnAsError:*" }) + @(
            "-p:NuGetAuditMode=all", "-warnAsError:MSB3539;NU1701;NU1702;NU1605;MSB3277;NU1900;NU1901;NU1902;NU1903;NU1904;NU1905")
        $selfTest = "tests/NosGm.Authentication.Runtime.SelfTest/NosGm.Authentication.Runtime.SelfTest.csproj"
        Assert-Target $selfTest $true $false "net11.0" ""
        Invoke-DotNet (@("build", $selfTest, "-c", "Release", "-f", "net11.0", "--disable-build-servers", "--nologo") + $strict)
        $certDir = Join-Path $env:RUNNER_TEMP ("NosGMGrpc11-" + [guid]::NewGuid().ToString("N"))
        try {
            & ./scripts/new-local-authentication-certificates.ps1 -ManagedCertificateGenerator -KeyLength 2048 -Net11Pilot -OutputDirectory $certDir
            & ./scripts/test-authentication-grpc-local.ps1 -Net11Pilot -UseFileScopedRootTrust -CertificateManifest (Join-Path $certDir "manifest.json")
        } finally {
            if (Test-Path -LiteralPath $certDir) { Remove-Item -LiteralPath $certDir -Recurse -Force }
        }
        Write-Host "[PASS] Foundation 4.0 live .NET 11 gRPC and gRPC-Web mTLS."
        # Use the same managed certificate generator and pinned SDK. Each wave
        # owns a fresh LocalDB instance. Keep the full Persistence suite separate.
        foreach ($wire in "GRPCWEB","HTTP2") {
            & ./scripts/start-local-world.ps1 -Connections 3 -Mode login -Wire $wire -InspectPackets
        }
        foreach ($clients in 10,50,252) {
            & ./scripts/start-local-world.ps1 -Connections $clients -Mode authority
        }
    }

    if ($Phase -in @("All", "CoreRuntime")) {
        # A legacy project may never be resolved through framework fallback.
        $strictModern = @($serial | Where-Object { $_ -notlike "-warnAsError:*" }) + @("-p:NuGetAuditMode=all", "-warnAsError:MSB3539;NU1701;NU1702;NU1605;MSB3277;NU1900;NU1901;NU1902;NU1903;NU1904;NU1905")
        $runtimeProjects = @(
            "Data/NosGm.Core/NosGm.Core.csproj",
            "Data/NosGm.Packets/NosGm.Packets.csproj",
            "Data/NosGm.PathFinder/NosGm.PathFinder.csproj",
            "Data/NosGm.AI/NosGm.AI.csproj",
            "Data/NosGm.PathFinder.Benchmark/PathFinderBenchmark.csproj"
        )
        foreach ($project in $runtimeProjects) {
            Assert-Target $project $false $false "net481" ""
            Assert-Target $project $true $false "net11.0" ""
            Assert-Target $project $true $true "net481" ""
            Invoke-DotNet (@("build", $project, "-c", "Release", "-f", "net11.0", "--disable-build-servers", "--nologo") + $strictModern)
        }

        Assert-Target "Data/NosGm.Master.Library/Modern/NosGm.Master.Library.csproj" $true $false "net11.0" ""
        $coreTests = "tests/NosGM.CoreRuntime.SelfTest/NosGM.CoreRuntime.SelfTest.csproj"
        Assert-Target $coreTests $true $false "net11.0" ""
        Invoke-DotNet (@("build", $coreTests, "-c", "Release", "-f", "net11.0", "--disable-build-servers", "--nologo") + $strictModern)
        $assetsPath = "tests/NosGM.CoreRuntime.SelfTest/obj/net11-pilot/project.assets.json"
        $assets = Get-Content -LiteralPath $assetsPath -Raw | ConvertFrom-Json -AsHashtable
        if (-not $assets.targets.ContainsKey("net11.0") -or
            @($assets.libraries.Keys | Where-Object { $_ -match '^(NosGm\.LogServer|NosGm\.SCS|System\.Runtime\.Serialization\.Formatters|System\.Runtime\.Remoting)/' }).Count -gt 0) {
            throw "Foundation core graph contains legacy or unsafe compatibility dependencies."
        }
        foreach ($entry in @("NosGm.Core", "NosGm.Packets", "NosGm.PathFinder", "NosGm.AI", "NosGm.Algorithm", "NosGm.Master.Library", "NosGm.Authentication.Client", "NosGm.Cluster.Contracts")) {
            $matches = @($assets.targets["net11.0"].Keys | Where-Object { $_ -like "$entry/*" })
            if ($matches.Count -ne 1 -or $assets.libraries[$matches[0]].type -ne "project") {
                throw "Expected actual production project in net11.0 restore graph: $entry"
            }
        }
        Run-Pilot $coreTests
        Run-Pilot "Data/NosGm.PathFinder.Benchmark/PathFinderBenchmark.csproj"
        Write-Host "[PASS] Foundation 3.0 production graph, deterministic regressions and benchmark."
        Write-Host "[PASS] Foundation 16.0 typed Master.Library and shared packet ingress."
        Write-Host "[PASS] Foundation 17.0 modern loopback socket transport and bounded lifecycle."
    }

    Write-Host "[PASS] NosGM .NET 11 pilot: $Phase"
}
finally { Pop-Location }
