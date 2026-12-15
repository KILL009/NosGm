[CmdletBinding()]
param(
    [switch]$InventoryOnly,
    [ValidateSet('All', 'Tools', 'Bridges', 'Runtime')]
    [string]$BuildPhase = 'All'
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version 2.0

$repositoryRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))

function Resolve-DotNetHost {
    $candidates = New-Object System.Collections.Generic.List[string]
    $command = Get-Command dotnet.exe -ErrorAction SilentlyContinue
    if ($null -ne $command) {
        $candidates.Add($command.Source)
    }

    if (-not [string]::IsNullOrWhiteSpace($env:ProgramFiles)) {
        $candidates.Add((Join-Path $env:ProgramFiles "dotnet\dotnet.exe"))
    }

    if (-not [string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
        $candidates.Add((Join-Path $env:LOCALAPPDATA "NosGM\dotnet10\dotnet.exe"))
        $candidates.Add((Join-Path $env:LOCALAPPDATA "NosGM\dotnet9\dotnet.exe"))
        $candidates.Add((Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe"))
    }

    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            return [System.IO.Path]::GetFullPath($candidate)
        }
    }

    throw ".NET was not found. Install the stable .NET 10 x64 SDK and open a new PowerShell window."
}

function Invoke-DotNet {
    param(
        [Parameter(Mandatory = $true)]
        [string[]]$Arguments
    )

    # A shared multi-target dependency can be reached through distinct
    # project-reference property sets. Normalize the modern graph and
    # serialize MSBuild so those evaluations never write the same obj DLL
    # concurrently. Preserve both target builds and all NuGet checks.
    if ($Arguments[0] -in @("build", "restore")) {
        if ($Arguments -notcontains "-m:1") { $Arguments += "-m:1" }
        if ($Arguments -notcontains "--disable-build-servers") { $Arguments += "--disable-build-servers" }
        if ($Arguments -notcontains "-nodeReuse:false") { $Arguments += "-nodeReuse:false" }
        $Arguments += @("-p:BuildInParallel=false", "-p:NosGmLegacyBuild=false")
    }

    $command = $Arguments -join " "
    Write-Host ("[dotnet] " + $command) -ForegroundColor Cyan
    $timer = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        & $script:dotnetHost @Arguments
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet failed with exit code $LASTEXITCODE while executing: $command"
        }
    }
    finally {
        $timer.Stop()
        Write-Host ("[TIMING] {0:N1}s {1}" -f $timer.Elapsed.TotalSeconds, $command)
    }
}

function Stop-DotNetBuildServers {
    Write-Host "[dotnet] build-server shutdown --msbuild --vbcscompiler" -ForegroundColor Cyan
    & $script:dotnetHost build-server shutdown --msbuild --vbcscompiler
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build-server shutdown failed with exit code $LASTEXITCODE."
    }
}

function Assert-FileContains {
    param(
        [Parameter(Mandatory = $true)][string]$RelativePath,
        [Parameter(Mandatory = $true)][string]$ExpectedText
    )

    $fullPath = Join-Path $repositoryRoot $RelativePath
    if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) {
        throw "Expected file was not found: $RelativePath"
    }

    $content = [System.IO.File]::ReadAllText($fullPath)
    if (-not $content.Contains($ExpectedText)) {
        throw "$RelativePath does not contain the expected target '$ExpectedText'."
    }
}

$script:dotnetHost = Resolve-DotNetHost
Write-Host "[FOUND] $script:dotnetHost" -ForegroundColor Green

$installedSdks = & $script:dotnetHost --list-sdks
if ($LASTEXITCODE -ne 0) {
    throw "Unable to list installed .NET SDKs."
}

$installedSdks | ForEach-Object { Write-Host "[SDK] $_" }
$minimumSdk = [version]((Get-Content -LiteralPath (Join-Path $repositoryRoot "global.json") -Raw | ConvertFrom-Json).sdk.version)
Push-Location $repositoryRoot
try {
    $selectedSdk = & $script:dotnetHost --version
    if ($LASTEXITCODE -ne 0 -or $selectedSdk -notmatch '^10\.0\.[0-9]+

$explicitNet10Projects = @(
    "Launcher\src\NosGM.Launcher\NosGM.Launcher.csproj",
    "Launcher\src\NosGM.ManifestBuilder\NosGM.ManifestBuilder.csproj",
    "Launcher\src\NosGM.SteamAuthStub\NosGM.SteamAuthStub.csproj",
    "Launcher\src\NosGM.Updater.Core\NosGM.Updater.Core.csproj",
    "Launcher\tests\NosGM.GameforgePipe.SelfTest\NosGM.GameforgePipe.SelfTest.csproj",
    "Launcher\tests\NosGM.SteamClient.SelfTest\NosGM.SteamClient.SelfTest.csproj",
    "Launcher\tests\NosGM.Updater.SelfTest\NosGM.Updater.SelfTest.csproj",
    "Tools\NosGM.ClientThemeEditor\NosGM.ClientThemeEditor.csproj",
    "Tools\NosGM.ConfigurationRuntimeController\NosGM.ConfigurationRuntimeController.csproj",
    "Tools\NosGM.DataUpdater\NosGM.DataUpdater.csproj",
    "Tools\NosGM.LoadTest\NosGM.LoadTest.csproj",
    "Tools\NosGM.PacketCatalog\NosGM.PacketCatalog.csproj",
    "Tools\NosGM.ResourceExplorer\NosGM.ResourceExplorer.csproj",
    "Tools\NosGM.TimeSpaceParser\NosGM.TimeSpaceParser.csproj",
    "tests\NosGm.Cluster.Contracts.SelfTest\NosGm.Cluster.Contracts.SelfTest.csproj",
    "Data\NosGm.Program\NosGm.Authentication.Server\NosGm.Authentication.Server.csproj",
    "tests\NosGm.Authentication.Runtime.SelfTest\NosGm.Authentication.Runtime.SelfTest.csproj",
    "tests\NosGM.TestKit\NosGM.TestKit.csproj"
)

$bridgeProjects = @(
    "Data\NosGm.Domain\NosGm.Domain.csproj",
    "Data\NosGm.ChickenAPI\ChickenAPI.DAL\ChickenAPI.DAL.csproj",
    "Data\NosGm.Algorithm\NosGm.Algorithm.csproj",
    "Data\NosGm.XMLModel\NosGm.XMLModel.csproj",
    "Data\NosGm.Configuration\NosGm.Configuration.csproj",
    "Data\NosGm.DAL\NosGm.Data\NosGm.Data.csproj",
    "Data\NosGm.Cluster.Contracts\NosGm.Cluster.Contracts.csproj",
    "Data\NosGm.Authentication.Client\NosGm.Authentication.Client.csproj"
)

foreach ($project in $explicitNet10Projects) {
    Assert-FileContains -RelativePath $project -ExpectedText "<TargetFramework>net10.0"
    Write-Host "[PASS] $project targets .NET 10." -ForegroundColor Green
}

foreach ($project in $bridgeProjects) {
    Assert-FileContains -RelativePath $project -ExpectedText '<TargetFramework Condition="''$(NosGmLegacyBuild)'' == ''true''">net481</TargetFramework>'
    Assert-FileContains -RelativePath $project -ExpectedText '<TargetFrameworks Condition="''$(NosGmLegacyBuild)'' != ''true''">net481;net10.0</TargetFrameworks>'
    Write-Host "[PASS] $project exposes the net481 compatibility and .NET 10 migration targets." -ForegroundColor Green
}

Assert-FileContains -RelativePath "Web\Directory.Build.props" -ExpectedText "<TargetFramework>net10.0</TargetFramework>"
Write-Host "[PASS] All three Web projects inherit .NET 10." -ForegroundColor Green

$allProjects = Get-ChildItem -LiteralPath $repositoryRoot -Filter *.csproj -File -Recurse
$legacyOnlyCount = 0
$bridgeCount = 0
$net10Count = 0
$deferredModern = New-Object System.Collections.Generic.List[string]

foreach ($project in $allProjects) {
    $content = [System.IO.File]::ReadAllText($project.FullName)
    if ($content -match "<TargetFrameworks[^>]*>net481;net10\.0</TargetFrameworks>") {
        $bridgeCount++
    }
    elseif ($content.Contains("<TargetFrameworkVersion>v4.8.1</TargetFrameworkVersion>")) {
        $legacyOnlyCount++
    }
    elseif ($content -match "<TargetFramework>net10\.0(?:-windows)?</TargetFramework>") {
        $net10Count++
    }
    elseif ($content -match "<TargetFramework>([^<]+)</TargetFramework>") {
        $deferredModern.Add(("{0} ({1})" -f $project.FullName.Substring($repositoryRoot.Length + 1), $Matches[1]))
    }
}

Write-Host "[INVENTORY] Projects: $($allProjects.Count); explicit .NET 10: $net10Count; net481/.NET 10 bridge: $bridgeCount; .NET Framework 4.8.1 only: $legacyOnlyCount." -ForegroundColor Yellow
Write-Host "[INVENTORY] Web projects inheriting .NET 10: 3." -ForegroundColor Yellow
foreach ($project in $deferredModern) {
    Write-Host "[DEFERRED] $project" -ForegroundColor Yellow
}

if ($allProjects.Count -ne 56) {
    throw "Project inventory changed: expected 56 projects but found $($allProjects.Count). Review the migration matrix."
}
if ($net10Count -ne $explicitNet10Projects.Count) {
    throw "Explicit .NET 10 inventory changed: expected $($explicitNet10Projects.Count) projects but found $net10Count. Review the migration matrix."
}
if ($bridgeCount -ne 8) {
    throw "Bridge inventory changed: expected 8 projects but found $bridgeCount."
}
if ($legacyOnlyCount -ne 19) {
    throw "Classic legacy inventory changed: expected 19 .NET Framework 4.8.1 projects but found $legacyOnlyCount."
}

& (Join-Path $PSScriptRoot "verify-scs-transport-contracts.ps1")
& (Join-Path $PSScriptRoot "verify-configuration-grpc-authority-final.ps1")
& (Join-Path $PSScriptRoot "verify-configuration-runtime-controller.ps1")
& (Join-Path $PSScriptRoot "verify-authentication-grpc-runtime.ps1")
& (Join-Path $PSScriptRoot "verify-communication-grpc-client.ps1")
& (Join-Path $PSScriptRoot "verify-communication-callback-runtime.ps1")
& (Join-Path $PSScriptRoot "verify-authentication-grpc-local-acceptance.ps1")

if ($InventoryOnly) {
    Write-Host "NosGM .NET 10 foundation inventory passed." -ForegroundColor Green
    exit 0
}

Stop-DotNetBuildServers

Push-Location $repositoryRoot
$previousUseSharedCompilation = $env:UseSharedCompilation
$previousDisableNodeReuse = $env:MSBUILDDISABLENODEREUSE
try {
    $env:UseSharedCompilation = "false"
    $env:MSBUILDDISABLENODEREUSE = "1"
    Write-Host "[PHASE] $BuildPhase" -ForegroundColor Cyan

    if ($BuildPhase -eq 'All' -or $BuildPhase -eq 'Tools') {
        Invoke-DotNet -Arguments @("build", "Web\NosGM.Web.sln", "-c", "Release", "--disable-build-servers", "--nologo")

        $toolProjects = Get-ChildItem -LiteralPath (Join-Path $repositoryRoot "Tools") -Filter *.csproj -File -Recurse |
            Sort-Object FullName
        foreach ($toolProject in $toolProjects) {
            Invoke-DotNet -Arguments @("build", $toolProject.FullName, "-c", "Release", "--disable-build-servers", "--nologo")
        }

        Invoke-DotNet -Arguments @(
            "run",
            "--project",
            "Tools\NosGM.LoadTest\NosGM.LoadTest.csproj",
            "-c",
            "Release",
            "--no-build",
            "--",
            "--self-test")
    }

    if ($BuildPhase -eq 'All' -or $BuildPhase -eq 'Bridges') {
        foreach ($bridgeProject in $bridgeProjects) {
            # Restore the complete dual-target graph once per project, not once
            # per target. Keep NuGet audit and all configured sources enabled.
            Invoke-DotNet -Arguments @("restore", $bridgeProject, "--disable-build-servers", "--verbosity", "normal")
            foreach ($framework in @("net481", "net10.0")) {
                Invoke-DotNet -Arguments @("build", $bridgeProject, "-c", "Release", "-f", $framework,
                    "--no-restore", "--disable-build-servers", "--nologo", "-m:1", "-nodeReuse:false", "--verbosity", "normal")
            }
        }
    }

    if ($BuildPhase -eq 'All' -or $BuildPhase -eq 'Runtime') {
        $clusterSelfTest = "tests\NosGm.Cluster.Contracts.SelfTest\NosGm.Cluster.Contracts.SelfTest.csproj"
        Invoke-DotNet -Arguments @("build", $clusterSelfTest, "-c", "Release", "--nologo")
        Invoke-DotNet -Arguments @("run", "--project", $clusterSelfTest, "-c", "Release", "--no-build")

        Invoke-DotNet -Arguments @(
            "build",
            "Data\NosGm.Program\NosGm.Authentication.Server\NosGm.Authentication.Server.csproj",
            "-c",
            "Release",
            "--nologo")

        $authSelfTest = "tests\NosGm.Authentication.Runtime.SelfTest\NosGm.Authentication.Runtime.SelfTest.csproj"
        Invoke-DotNet -Arguments @("build", $authSelfTest, "-c", "Release", "--nologo")
        Invoke-DotNet -Arguments @("run", "--project", $authSelfTest, "-c", "Release", "--no-build")

        if ($env:OS -eq "Windows_NT") {
            Invoke-DotNet -Arguments @("build", "Launcher\NosGM.Launcher.sln", "-c", "Release", "--nologo")
        }
        else {
            Write-Host "[SKIP] Launcher build requires Windows and its NativeAOT x86 toolchain." -ForegroundColor Yellow
        }
    }
}
finally {
    $env:MSBUILDDISABLENODEREUSE = $previousDisableNodeReuse
    $env:UseSharedCompilation = $previousUseSharedCompilation
    Pop-Location
    Stop-DotNetBuildServers
}

Write-Host "NosGM .NET 10 foundation phase $BuildPhase passed." -ForegroundColor Green
 -or [version]$selectedSdk -lt $minimumSdk) {
        throw "Install stable .NET SDK $minimumSdk or newer (10.0). Patched NativeAOT is required."
    }
    Write-Host "[PASS] Selected SDK $selectedSdk meets security baseline $minimumSdk."
} finally { Pop-Location }

$explicitNet10Projects = @(
    "Launcher\src\NosGM.Launcher\NosGM.Launcher.csproj",
    "Launcher\src\NosGM.ManifestBuilder\NosGM.ManifestBuilder.csproj",
    "Launcher\src\NosGM.SteamAuthStub\NosGM.SteamAuthStub.csproj",
    "Launcher\src\NosGM.Updater.Core\NosGM.Updater.Core.csproj",
    "Launcher\tests\NosGM.GameforgePipe.SelfTest\NosGM.GameforgePipe.SelfTest.csproj",
    "Launcher\tests\NosGM.SteamClient.SelfTest\NosGM.SteamClient.SelfTest.csproj",
    "Launcher\tests\NosGM.Updater.SelfTest\NosGM.Updater.SelfTest.csproj",
    "Tools\NosGM.ClientThemeEditor\NosGM.ClientThemeEditor.csproj",
    "Tools\NosGM.ConfigurationRuntimeController\NosGM.ConfigurationRuntimeController.csproj",
    "Tools\NosGM.DataUpdater\NosGM.DataUpdater.csproj",
    "Tools\NosGM.LoadTest\NosGM.LoadTest.csproj",
    "Tools\NosGM.PacketCatalog\NosGM.PacketCatalog.csproj",
    "Tools\NosGM.ResourceExplorer\NosGM.ResourceExplorer.csproj",
    "Tools\NosGM.TimeSpaceParser\NosGM.TimeSpaceParser.csproj",
    "tests\NosGm.Cluster.Contracts.SelfTest\NosGm.Cluster.Contracts.SelfTest.csproj",
    "Data\NosGm.Program\NosGm.Authentication.Server\NosGm.Authentication.Server.csproj",
    "tests\NosGm.Authentication.Runtime.SelfTest\NosGm.Authentication.Runtime.SelfTest.csproj",
    "tests\NosGM.TestKit\NosGM.TestKit.csproj"
)

$bridgeProjects = @(
    "Data\NosGm.Domain\NosGm.Domain.csproj",
    "Data\NosGm.ChickenAPI\ChickenAPI.DAL\ChickenAPI.DAL.csproj",
    "Data\NosGm.Algorithm\NosGm.Algorithm.csproj",
    "Data\NosGm.XMLModel\NosGm.XMLModel.csproj",
    "Data\NosGm.Configuration\NosGm.Configuration.csproj",
    "Data\NosGm.DAL\NosGm.Data\NosGm.Data.csproj",
    "Data\NosGm.Cluster.Contracts\NosGm.Cluster.Contracts.csproj",
    "Data\NosGm.Authentication.Client\NosGm.Authentication.Client.csproj"
)

foreach ($project in $explicitNet10Projects) {
    Assert-FileContains -RelativePath $project -ExpectedText "<TargetFramework>net10.0"
    Write-Host "[PASS] $project targets .NET 10." -ForegroundColor Green
}

foreach ($project in $bridgeProjects) {
    Assert-FileContains -RelativePath $project -ExpectedText '<TargetFramework Condition="''$(NosGmLegacyBuild)'' == ''true''">net481</TargetFramework>'
    Assert-FileContains -RelativePath $project -ExpectedText '<TargetFrameworks Condition="''$(NosGmLegacyBuild)'' != ''true''">net481;net10.0</TargetFrameworks>'
    Write-Host "[PASS] $project exposes the net481 compatibility and .NET 10 migration targets." -ForegroundColor Green
}

Assert-FileContains -RelativePath "Web\Directory.Build.props" -ExpectedText "<TargetFramework>net10.0</TargetFramework>"
Write-Host "[PASS] All three Web projects inherit .NET 10." -ForegroundColor Green

$allProjects = Get-ChildItem -LiteralPath $repositoryRoot -Filter *.csproj -File -Recurse
$legacyOnlyCount = 0
$bridgeCount = 0
$net10Count = 0
$deferredModern = New-Object System.Collections.Generic.List[string]

foreach ($project in $allProjects) {
    $content = [System.IO.File]::ReadAllText($project.FullName)
    if ($content -match "<TargetFrameworks[^>]*>net481;net10\.0</TargetFrameworks>") {
        $bridgeCount++
    }
    elseif ($content.Contains("<TargetFrameworkVersion>v4.8.1</TargetFrameworkVersion>")) {
        $legacyOnlyCount++
    }
    elseif ($content -match "<TargetFramework>net10\.0(?:-windows)?</TargetFramework>") {
        $net10Count++
    }
    elseif ($content -match "<TargetFramework>([^<]+)</TargetFramework>") {
        $deferredModern.Add(("{0} ({1})" -f $project.FullName.Substring($repositoryRoot.Length + 1), $Matches[1]))
    }
}

Write-Host "[INVENTORY] Projects: $($allProjects.Count); explicit .NET 10: $net10Count; net481/.NET 10 bridge: $bridgeCount; .NET Framework 4.8.1 only: $legacyOnlyCount." -ForegroundColor Yellow
Write-Host "[INVENTORY] Web projects inheriting .NET 10: 3." -ForegroundColor Yellow
foreach ($project in $deferredModern) {
    Write-Host "[DEFERRED] $project" -ForegroundColor Yellow
}

if ($allProjects.Count -ne 56) {
    throw "Project inventory changed: expected 56 projects but found $($allProjects.Count). Review the migration matrix."
}
if ($net10Count -ne $explicitNet10Projects.Count) {
    throw "Explicit .NET 10 inventory changed: expected $($explicitNet10Projects.Count) projects but found $net10Count. Review the migration matrix."
}
if ($bridgeCount -ne 8) {
    throw "Bridge inventory changed: expected 8 projects but found $bridgeCount."
}
if ($legacyOnlyCount -ne 19) {
    throw "Classic legacy inventory changed: expected 19 .NET Framework 4.8.1 projects but found $legacyOnlyCount."
}

& (Join-Path $PSScriptRoot "verify-scs-transport-contracts.ps1")
& (Join-Path $PSScriptRoot "verify-configuration-grpc-authority-final.ps1")
& (Join-Path $PSScriptRoot "verify-configuration-runtime-controller.ps1")
& (Join-Path $PSScriptRoot "verify-authentication-grpc-runtime.ps1")
& (Join-Path $PSScriptRoot "verify-communication-grpc-client.ps1")
& (Join-Path $PSScriptRoot "verify-communication-callback-runtime.ps1")
& (Join-Path $PSScriptRoot "verify-authentication-grpc-local-acceptance.ps1")

if ($InventoryOnly) {
    Write-Host "NosGM .NET 10 foundation inventory passed." -ForegroundColor Green
    exit 0
}

Stop-DotNetBuildServers

Push-Location $repositoryRoot
$previousUseSharedCompilation = $env:UseSharedCompilation
$previousDisableNodeReuse = $env:MSBUILDDISABLENODEREUSE
try {
    $env:UseSharedCompilation = "false"
    $env:MSBUILDDISABLENODEREUSE = "1"
    Write-Host "[PHASE] $BuildPhase" -ForegroundColor Cyan

    if ($BuildPhase -eq 'All' -or $BuildPhase -eq 'Tools') {
        Invoke-DotNet -Arguments @("build", "Web\NosGM.Web.sln", "-c", "Release", "--disable-build-servers", "--nologo")

        $toolProjects = Get-ChildItem -LiteralPath (Join-Path $repositoryRoot "Tools") -Filter *.csproj -File -Recurse |
            Sort-Object FullName
        foreach ($toolProject in $toolProjects) {
            Invoke-DotNet -Arguments @("build", $toolProject.FullName, "-c", "Release", "--disable-build-servers", "--nologo")
        }

        Invoke-DotNet -Arguments @(
            "run",
            "--project",
            "Tools\NosGM.LoadTest\NosGM.LoadTest.csproj",
            "-c",
            "Release",
            "--no-build",
            "--",
            "--self-test")
    }

    if ($BuildPhase -eq 'All' -or $BuildPhase -eq 'Bridges') {
        foreach ($bridgeProject in $bridgeProjects) {
            # Restore the complete dual-target graph once per project, not once
            # per target. Keep NuGet audit and all configured sources enabled.
            Invoke-DotNet -Arguments @("restore", $bridgeProject, "--disable-build-servers", "--verbosity", "normal")
            foreach ($framework in @("net481", "net10.0")) {
                Invoke-DotNet -Arguments @("build", $bridgeProject, "-c", "Release", "-f", $framework,
                    "--no-restore", "--disable-build-servers", "--nologo", "-m:1", "-nodeReuse:false", "--verbosity", "normal")
            }
        }
    }

    if ($BuildPhase -eq 'All' -or $BuildPhase -eq 'Runtime') {
        $clusterSelfTest = "tests\NosGm.Cluster.Contracts.SelfTest\NosGm.Cluster.Contracts.SelfTest.csproj"
        Invoke-DotNet -Arguments @("build", $clusterSelfTest, "-c", "Release", "--nologo")
        Invoke-DotNet -Arguments @("run", "--project", $clusterSelfTest, "-c", "Release", "--no-build")

        Invoke-DotNet -Arguments @(
            "build",
            "Data\NosGm.Program\NosGm.Authentication.Server\NosGm.Authentication.Server.csproj",
            "-c",
            "Release",
            "--nologo")

        $authSelfTest = "tests\NosGm.Authentication.Runtime.SelfTest\NosGm.Authentication.Runtime.SelfTest.csproj"
        Invoke-DotNet -Arguments @("build", $authSelfTest, "-c", "Release", "--nologo")
        Invoke-DotNet -Arguments @("run", "--project", $authSelfTest, "-c", "Release", "--no-build")

        if ($env:OS -eq "Windows_NT") {
            Invoke-DotNet -Arguments @("build", "Launcher\NosGM.Launcher.sln", "-c", "Release", "--nologo")
        }
        else {
            Write-Host "[SKIP] Launcher build requires Windows and its NativeAOT x86 toolchain." -ForegroundColor Yellow
        }
    }
}
finally {
    $env:MSBUILDDISABLENODEREUSE = $previousDisableNodeReuse
    $env:UseSharedCompilation = $previousUseSharedCompilation
    Pop-Location
    Stop-DotNetBuildServers
}

Write-Host "NosGM .NET 10 foundation phase $BuildPhase passed." -ForegroundColor Green
