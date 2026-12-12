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

# Inspect assembly manifests without executing assemblies or importing World settings.
# Reflection-only byte loading avoids holding open files in the temporary directory.
function Get-AssemblyToken([System.Reflection.AssemblyName]$Name) {
    $bytes = $Name.GetPublicKeyToken()
    if ($null -eq $bytes -or $bytes.Length -eq 0) { return "" }
    return [BitConverter]::ToString($bytes).Replace("-", "").ToLowerInvariant()
}
function Get-IsolatedBindingRedirects([string]$Directory) {
    $assemblies = @{}
    $referencesByName = @{}
    foreach ($dll in @(Get-ChildItem -LiteralPath $Directory -Filter "*.dll" -File)) {
        try {
            $identity = [System.Reflection.AssemblyName]::GetAssemblyName($dll.FullName)
        } catch [System.BadImageFormatException] {
            Write-Host "[SQL bindings] Skipping non-managed image: $($dll.Name)"
            continue
        }
        if ($assemblies.ContainsKey($identity.Name)) {
            throw "Duplicate managed assembly identity in isolated directory: $($identity.Name)"
        }
        $assemblies[$identity.Name] = $identity
        $assembly = [System.Reflection.Assembly]::ReflectionOnlyLoad([System.IO.File]::ReadAllBytes($dll.FullName))
        $referencesByName[$identity.Name] = @($assembly.GetReferencedAssemblies())
    }
    $minimumVersions = @{}
    $externalReferences = @{}
    $unresolved = @{}
    foreach ($source in @($referencesByName.Keys | Sort-Object)) {
        foreach ($reference in $referencesByName[$source]) {
            if (-not $assemblies.ContainsKey($reference.Name)) {
                $externalReferences[$reference.FullName] = $true
                continue
            }
            $target = $assemblies[$reference.Name]
            $referenceToken = Get-AssemblyToken $reference
            $targetToken = Get-AssemblyToken $target
            if ($referenceToken -ne $targetToken -or $reference.CultureName -ne $target.CultureName) {
                $unresolved["$source -> $($reference.FullName) (identity mismatch)"] = $true
                continue
            }
            if ($reference.Version -eq $target.Version) { continue }
            if ($referenceToken.Length -eq 0) { continue } # CLR redirects apply to strong names.
            if ($reference.Version -gt $target.Version) {
                # Never silently redirect a newer reference to an older binary.
                $unresolved["$source -> $($reference.FullName) (older local $($target.Version))"] = $true
                continue
            }
            if (-not $minimumVersions.ContainsKey($target.Name) -or
                $reference.Version -lt $minimumVersions[$target.Name]) {
                $minimumVersions[$target.Name] = $reference.Version
            }
        }
    }
    # The rollback path calls the actual production logger. Verify the exact
    # identity used by Core before opening SQL, and never fall back to old packages.
    if (-not $assemblies.ContainsKey("log4net") -or -not $referencesByName.ContainsKey("NosGm.Core")) {
        throw "Missing isolated log4net or NosGm.Core assembly."
    }
    $loggerRefs = @($referencesByName["NosGm.Core"] | Where-Object { $_.Name -eq "log4net" })
    if ($loggerRefs.Count -ne 1) { throw "Expected one log4net reference in NosGm.Core." }
    $loggerRef = $loggerRefs[0]
    $loggerTarget = $assemblies["log4net"]
    if ((Get-AssemblyToken $loggerRef) -ne "669e0ddf0bb1aa2a" -or
        (Get-AssemblyToken $loggerTarget) -ne (Get-AssemblyToken $loggerRef) -or
        $loggerTarget.CultureName -ne $loggerRef.CultureName -or
        $loggerTarget.Version -lt [version]"3.0.0.0" -or
        $loggerTarget.Version -lt $loggerRef.Version) {
        throw "Unexpected or older log4net identity in isolated build output."
    }
    if ($loggerRef.Version -ne $loggerTarget.Version -and -not $minimumVersions.ContainsKey("log4net")) {
        throw "Missing required log4net binding redirect."
    }
    Write-Host "[SQL bindings] Core log4net $($loggerRef.Version) -> $($loggerTarget.Version)"
    foreach ($entry in @($unresolved.Keys | Sort-Object)) {
        Write-Host "[SQL bindings] Unresolved local reference (no redirect): $entry"
    }
    foreach ($entry in @($externalReferences.Keys | Sort-Object)) {
        Write-Host "[SQL bindings] Non-local reference (framework/GAC or optional): $entry"
    }
    Write-Host "[SQL bindings] Inspected $($assemblies.Count) managed assemblies; $($minimumVersions.Count) upward redirects; $($unresolved.Count) unresolved local references."
    $nodes = @(
        foreach ($name in @($minimumVersions.Keys | Sort-Object)) {
            $target = $assemblies[$name]
            $culture = $target.CultureName
            if ([string]::IsNullOrEmpty($culture)) { $culture = "neutral" }
            $escapedName = [System.Security.SecurityElement]::Escape($target.Name)
            $escapedCulture = [System.Security.SecurityElement]::Escape($culture)
            $tokenText = Get-AssemblyToken $target
            $from = $minimumVersions[$name]
            $to = $target.Version
            Write-Host "[SQL bindings] Redirect $name $from-$to -> $to"
            "      <dependentAssembly><assemblyIdentity name=`"$escapedName`" publicKeyToken=`"$tokenText`" culture=`"$escapedCulture`"/><bindingRedirect oldVersion=`"$from-$to`" newVersion=`"$to`"/></dependentAssembly>"
        }
    )
    return ($nodes -join [Environment]::NewLine)
}

New-Item -ItemType Directory -Path $work | Out-Null
try {
    # Copy binaries only. Do not load World.exe.config or any real settings.
    Get-ChildItem -LiteralPath $world -Filter "*.dll" -File | Copy-Item -Destination $work
    Copy-Item -LiteralPath (Join-Path $root "Database/Migrations/20260720_TradeOperation.sql") -Destination (Join-Path $work "TradeOperation.sql")
    $bindingRedirects = Get-IsolatedBindingRedirects $work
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
  <runtime>
    <assemblyBinding xmlns="urn:schemas-microsoft-com:asm.v1">
$bindingRedirects
    </assemblyBinding>
  </runtime>
  <startup><supportedRuntime version="v4.0" sku=".NETFramework,Version=v4.8.1"/></startup>
</configuration>
"@
    Set-Content -LiteralPath "$exe.config" -Value $config -Encoding UTF8
    $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    if (-not (Test-Path -LiteralPath $csc -PathType Leaf)) { throw "Framework C# compiler missing." }
    $references = @("EntityFramework.dll","NosGm.DAL.EF.dll","NosGm.DAL.DAO.dll",
        "NosGm.Data.dll","NosGm.Domain.dll","NosGm.Mapper.dll","NosGm.DAL.Interface.dll")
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
    # Preserve all phase 6B checks before running independent 6C scenarios.
    Invoke-Probe "advanced"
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
