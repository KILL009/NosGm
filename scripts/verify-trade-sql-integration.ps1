$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

# No database parameters or production connection strings are accepted.
# Run only on an ephemeral GitHub-hosted Windows runner.
if ($env:GITHUB_ACTIONS -ne "true" -or $env:RUNNER_ENVIRONMENT -ne "github-hosted") {
    throw "SQL integration requires an ephemeral GitHub-hosted runner."
}
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$world = (Resolve-Path (Join-Path $root "bin/Release/World")).Path
$token = [guid]::NewGuid().ToString("N")
$instance = "NosGMTestKit_$token"
$db = "NosGMTrade_$token"
$work = Join-Path $env:RUNNER_TEMP "NosGMTrade-$token"
$exe = Join-Path $work "TradeSqlIntegration.exe"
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
    & $exe $Mode $token
    if ($LASTEXITCODE -ne 0) { throw "SQL integration mode $Mode failed ($LASTEXITCODE)." }
}

New-Item -ItemType Directory -Path $work | Out-Null
try {
    # Copy binaries only. Do not load World.exe.config or any real settings.
    Get-ChildItem -LiteralPath $world -Filter "*.dll" -File | Copy-Item -Destination $work
    Copy-Item -LiteralPath (Join-Path $root "Database/Migrations/20260720_TradeOperation.sql") -Destination (Join-Path $work "TradeOperation.sql")
    $config = @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <configSections>
    <section name="entityFramework" type="System.Data.Entity.Internal.ConfigFile.EntityFrameworkSection, EntityFramework, Version=6.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" requirePermission="false"/>
  </configSections>
  <connectionStrings>
    <clear/>
    <add name="NosGmContext" providerName="System.Data.SqlClient" connectionString="Data Source=(localdb)\$instance;Initial Catalog=$db;Integrated Security=True;Pooling=False;Connect Timeout=30"/>
  </connectionStrings>
  <entityFramework>
    <providers>
      <provider invariantName="System.Data.SqlClient" type="System.Data.Entity.SqlServer.SqlProviderServices, EntityFramework.SqlServer"/>
    </providers>
  </entityFramework>
  <startup><supportedRuntime version="v4.0" sku=".NETFramework,Version=v4.8.1"/></startup>
</configuration>
"@
    Set-Content -LiteralPath "$exe.config" -Value $config -Encoding UTF8
    $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    if (-not (Test-Path -LiteralPath $csc -PathType Leaf)) { throw "Framework C# compiler missing." }
    $references = @("EntityFramework.dll","NosGm.DAL.EF.dll","NosGm.DAL.DAO.dll",
        "NosGm.Data.dll","NosGm.Domain.dll","NosGm.Mapper.dll")
    $compilerArgs = @("/nologo","/target:exe","/platform:x64","/out:$exe",
        "/reference:System.Data.dll","/reference:System.Configuration.dll","/reference:System.Core.dll",
        "/reference:System.ComponentModel.DataAnnotations.dll")
    foreach ($name in $references) {
        $path = Join-Path $work $name
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing compiled dependency: $name" }
        $compilerArgs += "/reference:$path"
    }
    $compilerArgs += (Join-Path $root "tests/NosGM.TestKit/SqlIntegration/TradeSqlIntegration.cs")
    & $csc @compilerArgs
    if ($LASTEXITCODE -ne 0) { throw "SQL integration harness compilation failed." }

    Invoke-LocalDb @("create",$instance)
    $created = $true
    Invoke-LocalDb @("start",$instance)
    Invoke-Probe "run"
    # Stop the actual database process after all client connections have closed.
    Invoke-LocalDb @("stop",$instance)
    Invoke-LocalDb @("start",$instance)
    Invoke-Probe "verify"
    Write-Host "[PASS] SQL Server LocalDB integration and recovery"
}
finally {
    # Only this run's unique private instance and temporary files are removed.
    try {
        if ($created) {
            try {
                Invoke-LocalDb @("start",$instance)
                if (Test-Path -LiteralPath $exe -PathType Leaf) { Invoke-Probe "cleanup" }
            } finally {
                try { Invoke-LocalDb @("stop",$instance,"-k") }
                finally { Invoke-LocalDb @("delete",$instance) }
            }
        }
    } finally {
        if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
    }
}
