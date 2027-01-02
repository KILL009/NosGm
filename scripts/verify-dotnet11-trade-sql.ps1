$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

# Only the ephemeral hosted runner may execute this suite. No connection
# strings, database names, credentials or attach paths from the environment.
if ($env:GITHUB_ACTIONS -ne "true" -or $env:RUNNER_ENVIRONMENT -ne "github-hosted" -or $env:OS -ne "Windows_NT") {
    throw "The modern SQL integration requires a Windows GitHub-hosted runner."
}
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$source = Join-Path $root "tests/NosGM.Persistence.Sql.SelfTest/bin/Release/net11.0"
$token = [guid]::NewGuid().ToString("N")
$instance = "NosGMTestKit_$token"
$work = Join-Path $env:RUNNER_TEMP "NosGMTrade11-$token"
$binary = Join-Path $work "NosGM.Persistence.Sql.SelfTest.dll"
$created = $false
$local = Get-Command SqlLocalDB.exe -ErrorAction SilentlyContinue
if ($null -ne $local) {
    $localdb = $local.Source
} else {
    $candidates = @(Get-ChildItem -Path (Join-Path $env:ProgramFiles "Microsoft SQL Server\*\Tools\Binn\SqlLocalDB.exe") -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending)
    if ($candidates.Count -eq 0) { throw "SQL Server LocalDB is required on the hosted runner." }
    $localdb = $candidates[0].FullName
}
function Invoke-LocalDb([string[]]$Arguments) {
    & $localdb @Arguments
    if ($LASTEXITCODE -ne 0) { throw "LocalDB command failed: $($Arguments[0]) ($LASTEXITCODE)" }
}
function Invoke-Probe([string]$Mode) {
    & dotnet $binary $Mode $token
    if ($LASTEXITCODE -ne 0) { throw "Modern SQL integration mode $Mode failed ($LASTEXITCODE)." }
}

New-Item -ItemType Directory -Path $work | Out-Null
try {
    # Copy only the compiled isolated test output and migration, never World configuration.
    Copy-Item -Path (Join-Path $source "*") -Destination $work -Recurse
    $runtime = Get-Content -LiteralPath (Join-Path $work "NosGM.Persistence.Sql.SelfTest.runtimeconfig.json") -Raw | ConvertFrom-Json
    if ($runtime.runtimeOptions.tfm -cne "net11.0" -or
        -not (Test-Path -LiteralPath $binary -PathType Leaf) -or
        -not (Test-Path -LiteralPath (Join-Path $work "TradeOperation.sql") -PathType Leaf)) {
        throw "Expected compiled .NET 11 SQL acceptance binary and original migration."
    }
    Push-Location $work
    try {
        Invoke-LocalDb @("create",$instance)
        $created = $true
        Invoke-LocalDb @("start",$instance)
        Invoke-Probe "run"
        Invoke-LocalDb @("stop",$instance)
        Invoke-LocalDb @("start",$instance)
        Invoke-Probe "verify"
        Write-Host "[PASS] .NET 11 SQL Server LocalDB integration and recovery"
        # Keep the recovered isolated catalog alive while the actual private mTLS authority runs.
        $certDir = Join-Path $work "grpc-foundation25"
        Push-Location $root
        try {
            & ./scripts/new-local-authentication-certificates.ps1 -ManagedCertificateGenerator -KeyLength 2048 -Net11Pilot -OutputDirectory $certDir
            & ./scripts/test-authentication-grpc-local.ps1 -Net11Pilot -UseFileScopedRootTrust -CertificateManifest (Join-Path $certDir "manifest.json") -Net11SqlRunToken $token
        } finally { Pop-Location }
    } finally {
        try {
            if ($created) {
                try {
                    Invoke-LocalDb @("start",$instance)
                    Invoke-Probe "cleanup"
                } finally {
                    try { Invoke-LocalDb @("stop",$instance,"-k") }
                    finally { Invoke-LocalDb @("delete",$instance) }
                }
            }
        } finally { Pop-Location }
    }
} finally {
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
}
