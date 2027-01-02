[CmdletBinding()]
param([switch]$Net11Pilot, [switch]$AlreadyBuilt)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest
if ($env:OS -ne "Windows_NT") { throw "NativeAOT x86 verification requires Windows." }
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$minimumPack = if ($Net11Pilot) { [version]"11.0.1" } else { [version]"10.0.16" }
$framework = "net$($minimumPack.Major).0"
$pilot = if ($Net11Pilot) { "true" } else { "false" }
$properties = @("-p:NosGmNet11Pilot=$pilot", "-p:NosGmLegacyBuild=false", "-p:NuGetAudit=true", "-m:1", "-nodeReuse:false")
if ($Net11Pilot) { $properties += "-warnAsError:MSB3539" }

function Assert-PackageVersion([string]$Name, [string]$Version) {
    # SDK downloadDependencies can encode exact versions as [x,y] or [x].
    if ($Version -match '^\[\s*(\d+\.\d+\.\d+)\s*,\s*(\d+\.\d+\.\d+)\s*\]$') {
        if ($Matches[1] -ne $Matches[2]) { throw "Unpinned NativeAOT download: $Name $Version" }
        $Version = $Matches[1]
    } elseif ($Version -match '^\[(\d+\.\d+\.\d+)\]$') {
        $Version = $Matches[1]
    }
    if ($Version -notmatch '^\d+\.\d+\.\d+$' -or
        ([version]$Version).Major -ne $minimumPack.Major -or
        ([version]$Version).Minor -ne 0 -or [version]$Version -lt $minimumPack) {
        throw "NativeAOT package below servicing policy or on the wrong runtime: $Name $Version; minimum $minimumPack."
    }
}

function Assert-Assets($Assets) {
    if (-not $Assets.project.frameworks.ContainsKey($framework)) {
        throw "NativeAOT restore did not target $framework."
    }
    $ridTarget = @($Assets.targets.Keys | Where-Object {
        $_ -eq "$framework/win-x86" -or $_ -eq ".NETCoreApp,Version=v$($minimumPack.Major).0/win-x86"
    })
    if ($ridTarget.Count -ne 1) { throw "Expected exactly one $framework/win-x86 restore graph." }
    $seen = @{}
    $pattern = '(?i)^(Microsoft\.DotNet\.ILCompiler|runtime\..+\.Microsoft\.DotNet\.ILCompiler|Microsoft\.NETCore\.App\.Runtime\..+)$'
    foreach ($key in $Assets.libraries.Keys) {
        $name, $version = $key -split '/', 2
        if ($name -match $pattern) {
            Assert-PackageVersion $name $version
            $seen[$name] = $version
        }
    }
    foreach ($entry in $Assets.project.frameworks.Values) {
        if ($entry.ContainsKey("downloadDependencies")) {
            foreach ($download in $entry.downloadDependencies) {
                if ($download.name -match $pattern) {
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
    Write-Host "[dotnet] $($Arguments -join ' ')"
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed ($LASTEXITCODE): $($Arguments -join ' ')" }
}

# Negative checks never download vulnerable packages.
$badPatch = "$($minimumPack.Major).0.$($minimumPack.Build - 1)"
$otherMajor = if ($Net11Pilot) { "10.0.16" } else { "11.0.1" }
foreach ($bad in @($badPatch, $otherMajor, "$($minimumPack)-preview.1", "[$minimumPack, $($minimumPack.Major).0.$($minimumPack.Build + 1)]")) {
    $rejected = $false
    try { Assert-PackageVersion "Microsoft.DotNet.ILCompiler" $bad }
    catch { $rejected = $true }
    if (-not $rejected) { throw "Version gate accepted $bad." }
}
Assert-PackageVersion "Microsoft.DotNet.ILCompiler" "$minimumPack"
Assert-PackageVersion "runtime.win-x86.Microsoft.DotNet.ILCompiler" "[$minimumPack, $minimumPack]"
Write-Host "[PASS] Servicing gate rejects below-policy, wrong-major, preview and ranged versions."

Push-Location $root
try {
    $sdk = (& dotnet --version).Trim()
    if ($LASTEXITCODE -ne 0 -or $sdk -notmatch "^$($minimumPack.Major)\.0\.\d+$") {
        throw "Expected stable .NET $($minimumPack.Major) SDK; got $sdk."
    }
    if ($Net11Pilot) {
        $pinned = (Get-Content -LiteralPath eng/dotnet11/global.json -Raw | ConvertFrom-Json).sdk.version
        if ($sdk -cne $pinned) { throw "Expected pinned SDK $pinned." }
    }
    $stubRoot = "Launcher/src/NosGM.SteamAuthStub"
    $assets = if ($Net11Pilot) { "$stubRoot/obj/net11-pilot/project.assets.json" } else { "$stubRoot/obj/project.assets.json" }
    $dll = "$stubRoot/bin/Release/$framework/win-x86/publish/noscore_gf.dll"
    $tests = @("NosGM.Updater.SelfTest","NosGM.GameforgePipe.SelfTest","NosGM.SteamClient.SelfTest")
    if (-not $AlreadyBuilt) {
        Invoke-DotNetChecked (@("build","Launcher/NosGM.Launcher.sln","-c","Release","--nologo") + $properties)
        foreach ($test in ($tests | Where-Object { $_ -ne "NosGM.Updater.SelfTest" })) {
            Invoke-DotNetChecked (@("build","Launcher/tests/$test/$test.csproj","-c","Release","--nologo") + $properties)
        }
    }
    # The nested Launcher publish must have restored the matching SDK packs.
    Assert-Assets (Get-Content -LiteralPath $assets -Raw | ConvertFrom-Json -AsHashtable)
    $bytes = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $dll).Path)
    if ($bytes.Length -lt 256 -or $bytes[0] -ne 0x4D -or $bytes[1] -ne 0x5A) { throw "Native DLL lacks MZ header." }
    $pe = [BitConverter]::ToInt32($bytes, 0x3C)
    if ($pe -lt 64 -or $pe -gt ($bytes.Length - 24) -or
        [BitConverter]::ToUInt32($bytes,$pe) -ne 0x4550 -or
        [BitConverter]::ToUInt16($bytes,$pe+4) -ne 0x14C -or
        ([BitConverter]::ToUInt16($bytes,$pe+22) -band 0x2000) -eq 0) {
        throw "Native payload is not an x86 PE DLL."
    }
    $nativePath = (Resolve-Path -LiteralPath $dll).Path
    Write-Host "[PASS] Published NativeAOT x86 DLL: $((Get-FileHash -LiteralPath $nativePath -Algorithm SHA256).Hash)"
    foreach ($test in $tests) {
        $tfm = if ($test -eq "NosGM.Updater.SelfTest") { $framework } else { "$framework-windows" }
        $directory = "Launcher/tests/$test/bin/Release/$tfm"
        $config = Get-Content -LiteralPath "$directory/$test.runtimeconfig.json" -Raw | ConvertFrom-Json
        if ($config.runtimeOptions.tfm -notin @($framework, $tfm)) {
            throw "Wrong runtime target for $test."
        }
        # Steam test extracts the embedded DLL from the managed assembly and compares its SHA-256.
        if ($test -eq "NosGM.SteamClient.SelfTest") {
            Invoke-DotNetChecked @("$directory/$test.dll", $nativePath)
        } elseif (-not $AlreadyBuilt) {
            Invoke-DotNetChecked @("$directory/$test.dll")
        }
    }
    Write-Host "[PASS] NativeAOT x86, restored pack servicing, embedded hash and launcher regressions ($framework)."
} finally { Pop-Location }
