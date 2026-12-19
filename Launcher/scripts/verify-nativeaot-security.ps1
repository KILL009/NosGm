[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

if ($env:OS -ne "Windows_NT") { throw "NativeAOT x86 verification requires Windows." }
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$minimumPack = [version]"10.0.16"

function Assert-PackageVersion([string]$Name, [string]$Version) {
    # NuGet downloadDependencies records exact versions as [10.0.16, 10.0.16].
    if ($Version -match '^\[\s*(10\.0\.[0-9]+)\s*,\s*(10\.0\.[0-9]+)\s*\]$') {
        if ($Matches[1] -ne $Matches[2]) { throw "Unpinned NativeAOT download: $Name $Version" }
        $Version = $Matches[1]
    } elseif ($Version -match '^\[(10\.0\.[0-9]+)\]$') {
        $Version = $Matches[1]
    }
    if ($Version -notmatch '^10\.0\.[0-9]+$' -or [version]$Version -lt $minimumPack) {
        throw "Unsafe NativeAOT package: $Name $Version; minimum $minimumPack (CVE-2026-111497)."
    }
}

function Assert-Assets($Assets) {
    $seen = @{}
    foreach ($key in $Assets.libraries.Keys) {
        $name, $version = $key -split '/', 2
        if ($name -match '(?i)^(Microsoft\.DotNet\.ILCompiler|runtime\..+\.Microsoft\.DotNet\.ILCompiler|Microsoft\.NETCore\.App\.Runtime\..+)$') {
            Assert-PackageVersion $name $version
            $seen[$name] = $version
        }
    }
    foreach ($framework in $Assets.project.frameworks.Values) {
        if ($framework.ContainsKey("downloadDependencies")) {
            foreach ($download in $framework.downloadDependencies) {
                if ($download.name -match '(?i)^(Microsoft\.DotNet\.ILCompiler|runtime\..+\.Microsoft\.DotNet\.ILCompiler|Microsoft\.NETCore\.App\.Runtime\..+)$') {
                    Assert-PackageVersion $download.name $download.version
                    $seen[$download.name] = $download.version
                }
            }
        }
    }
    if (-not $seen.ContainsKey("Microsoft.DotNet.ILCompiler")) {
        throw "Restored assets did not identify the NativeAOT compiler package."
    }
    if (-not ($seen.ContainsKey("runtime.win-x86.Microsoft.DotNet.ILCompiler") -or
              $seen.ContainsKey("Microsoft.NETCore.App.Runtime.NativeAOT.win-x86"))) {
        throw "Restored assets did not identify the NativeAOT win-x86 target pack."
    }
    foreach ($entry in $seen.GetEnumerator() | Sort-Object Name) {
        Write-Host "[PASS] $($entry.Key) $($entry.Value)"
    }
}

function Invoke-DotNetChecked([string[]]$Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments -join ' ') failed ($LASTEXITCODE)." }
}

# Pure negative/positive checks: no vulnerable package is downloaded.
foreach ($bad in @("10.0.10","10.0.13","10.0.14","10.0.16-preview.1","[10.0.16, 10.0.17]")) {
    $rejected = $false
    try { Assert-PackageVersion "Microsoft.DotNet.ILCompiler" $bad }
    catch { $rejected = $true }
    if (-not $rejected) { throw "Version gate accepted $bad." }
}
Assert-PackageVersion "Microsoft.DotNet.ILCompiler" "10.0.16"
Assert-PackageVersion "runtime.win-x86.Microsoft.DotNet.ILCompiler" "[10.0.16, 10.0.16]"
Write-Host "[PASS] NativeAOT version gate rejects vulnerable, below-policy, preview and ranged versions."

Push-Location $root
try {
    $sdk = & dotnet --version
    $minimumSdk = [version]((Get-Content global.json -Raw | ConvertFrom-Json).sdk.version)
    if ($LASTEXITCODE -ne 0 -or $sdk -notmatch '^10\.0\.[0-9]+$' -or [version]$sdk -lt $minimumSdk) {
        throw "Install stable .NET SDK $minimumSdk or newer within .NET 10."
    }

    $stub = "Launcher/src/NosGM.SteamAuthStub/NosGM.SteamAuthStub.csproj"
    $assetsPath = "Launcher/src/NosGM.SteamAuthStub/obj/project.assets.json"
    $dll = "Launcher/src/NosGM.SteamAuthStub/bin/Release/net10.0/win-x86/publish/noscore_gf.dll"
    Invoke-DotNetChecked @("restore",$stub,"-r","win-x86","--force-evaluate","--nologo")
    Assert-Assets (Get-Content -LiteralPath $assetsPath -Raw | ConvertFrom-Json -AsHashtable)
    Invoke-DotNetChecked @("publish",$stub,"-c","Release","-r","win-x86","--no-restore","--nologo")
    $bytes = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $dll).Path)
    if ($bytes.Length -lt 256 -or $bytes[0] -ne 0x4D -or $bytes[1] -ne 0x5A) { throw "Native DLL lacks MZ header." }
    $pe = [BitConverter]::ToInt32($bytes, 0x3C)
    if ($pe -lt 64 -or $pe -gt ($bytes.Length - 24) -or
        [BitConverter]::ToUInt32($bytes,$pe) -ne 0x4550 -or
        [BitConverter]::ToUInt16($bytes,$pe+4) -ne 0x14C -or
        ([BitConverter]::ToUInt16($bytes,$pe+22) -band 0x2000) -eq 0) {
        throw "Native payload is not an x86 PE DLL."
    }
    Write-Host "[PASS] Published NativeAOT payload is an x86 PE DLL."
    Invoke-DotNetChecked @("build","Launcher/NosGM.Launcher.sln","-c","Release","--nologo","--no-incremental")
    # The launcher target publishes the payload again. Audit the resulting graph, too.
    Assert-Assets (Get-Content -LiteralPath $assetsPath -Raw | ConvertFrom-Json -AsHashtable)
    foreach ($test in @("NosGM.SteamClient.SelfTest","NosGM.GameforgePipe.SelfTest","NosGM.Updater.SelfTest")) {
        Invoke-DotNetChecked @("run","--project","Launcher/tests/$test/$test.csproj","-c","Release")
    }
    Write-Host "[PASS] Patched NativeAOT x86 and launcher regression tests."
} finally { Pop-Location }
