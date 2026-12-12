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
$instanceAttempted = $false
$databaseMayExist = $false
$primaryFailure = $null
$diagnostics = Join-Path $root "artifacts/localdb-startup.log"
$local = Get-Command SqlLocalDB.exe -ErrorAction SilentlyContinue
if ($null -ne $local) {
    $localdb = $local.Source
} else {
    $candidates = @(Get-ChildItem -Path (Join-Path $env:ProgramFiles "Microsoft SQL Server\*\Tools\Binn\SqlLocalDB.exe") -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending)
    if ($candidates.Count -eq 0) { throw "SQL Server LocalDB is required on the hosted runner." }
    $localdb = $candidates[0].FullName
}
# Native SqlLocalDB may print a failure even when returning exit code 0.
# Capture both streams and check the semantic result in addition to exit code.
function Invoke-LocalDb([string[]]$Arguments) {
    $previousPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = "Continue"
        $output = @(& $localdb @Arguments 2>&1)
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $previousPreference
    }
    $lines = @($output | ForEach-Object { $_.ToString() })
    $message = $lines -join [Environment]::NewLine
    Write-Host "[LocalDB] $($Arguments[0]) exit=$code"
    foreach ($line in $lines) { Write-Host $line }
    Add-Content -LiteralPath $diagnostics -Value ("[LocalDB] " + $Arguments[0] + " exit=" + $code + [Environment]::NewLine + $message)
    if ($code -ne 0 -or $message -match '(?i)\b(failed|failure|error occurred|does not exist|cannot be|could not|not found)\b') {
        throw "LocalDB command failed: $($Arguments[0]) ($code). $message"
    }
    return $lines
}
function Test-PrivateInstance {
    $names = @(Invoke-LocalDb @("info"))
    return @($names | Where-Object { $_.Trim() -ceq $instance }).Count -eq 1
}
function Write-PrivateDiagnostics {
    # Only inspect the private instance's engine log, never other instances.
    try {
        $instancePath = Join-Path $env:LOCALAPPDATA ("Microsoft\Microsoft SQL Server Local DB\Instances\" + $instance)
        if (Test-Path -LiteralPath $instancePath -PathType Container) {
            foreach ($name in @("error.log","ERRORLOG")) {
                $log = Join-Path $instancePath $name
                if (Test-Path -LiteralPath $log -PathType Leaf) {
                    $tail = @(Get-Content -LiteralPath $log -Tail 80)
                    Add-Content -LiteralPath $diagnostics -Value $tail
                    $tail | ForEach-Object { Write-Host $_ }
                    break
                }
            }
        }
    } catch {
        Write-Warning "Unable to collect private LocalDB diagnostics: $($_.Exception.Message)"
    }
}
# SqlConnectionStringBuilder implements IDictionary. Windows PowerShell 5.1
# can interpret dot-property assignments as connection-string keywords, e.g.
# DataSource rather than the supported "Data Source". Use canonical indexer
# keys and the CLR getter explicitly, then round-trip every safety setting.
function New-PrivateConnectionString([string]$Catalog, [int]$TimeoutSeconds) {
    if (($Catalog -cne "master" -and $Catalog -cne $db) -or
        ($TimeoutSeconds -ne 5 -and $TimeoutSeconds -ne 30) -or
        $instance -cnotmatch '^NosGMTestKit_[0-9a-f]{32}$' -or
        $db -cnotmatch '^NosGMTrade_[0-9a-f]{32}$' -or
        $instance -cne "NosGMTestKit_$token" -or $db -cne "NosGMTrade_$token") {
        throw "Refusing unexpected isolated SQL connection settings."
    }
    $builder = [System.Data.SqlClient.SqlConnectionStringBuilder]::new()
    $builder["Data Source"] = "(localdb)\$instance"
    $builder["Initial Catalog"] = $Catalog
    $builder["Integrated Security"] = $true
    $builder["Pooling"] = $false
    $builder["Connect Timeout"] = $TimeoutSeconds
    $value = $builder.get_ConnectionString()
    $roundTrip = [System.Data.SqlClient.SqlConnectionStringBuilder]::new($value)
    if ([string]$roundTrip["Data Source"] -cne "(localdb)\$instance" -or
        [string]$roundTrip["Initial Catalog"] -cne $Catalog -or
        -not [bool]$roundTrip["Integrated Security"] -or
        [bool]$roundTrip["Pooling"] -or
        [int]$roundTrip["Connect Timeout"] -ne $TimeoutSeconds -or
        -not [string]::IsNullOrEmpty([string]$roundTrip["User ID"]) -or
        -not [string]::IsNullOrEmpty([string]$roundTrip["Password"]) -or
        -not [string]::IsNullOrEmpty([string]$roundTrip["AttachDbFilename"]) -or
        -not [string]::IsNullOrEmpty([string]$roundTrip["Failover Partner"])) {
        throw "Isolated SQL connection string failed round-trip validation."
    }
    return $value
}
function Test-SqlReady {
    # The only server this probe can reach is our randomly named LocalDB.
    $client = [System.Data.SqlClient.SqlConnection]::new($readinessConnection)
    try {
        $client.Open()
        $command = $client.CreateCommand()
        try {
            $command.CommandTimeout = 5
            $command.CommandText = "SELECT CASE WHEN DB_NAME() = N'master' AND SERVERPROPERTY('IsLocalDB') = 1 THEN 1 ELSE 0 END"
            if ([int]($command.ExecuteScalar()) -ne 1) { throw "Unexpected LocalDB readiness response." }
        } finally { $command.Dispose() }
    } finally { $client.Dispose() }
}
function Start-PrivateInstance([bool]$AllowCreate) {
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        try {
            if (-not (Test-PrivateInstance)) {
                if (-not $AllowCreate) { throw "Private instance disappeared; refusing to recreate a database during recovery." }
                Invoke-LocalDb @("create",$instance) | Out-Null
            }
            Invoke-LocalDb @("start",$instance) | Out-Null
            # A process reporting Running is not sufficient: make a real SQL connection.
            Test-SqlReady
            Write-Host "[PASS] Private LocalDB SQL readiness (attempt $attempt)"
            return
        } catch {
            Write-Warning "Private LocalDB readiness attempt ${attempt}/3 failed: $($_.Exception.Message)"
            Write-PrivateDiagnostics
            if ($attempt -eq 3) { throw }
            Start-Sleep -Seconds (3 * $attempt)
        }
    }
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

# Fail before any LocalDB creation if either connection string cannot be
# constructed or parsed on the actual Windows PowerShell runner.
$readinessConnection = New-PrivateConnectionString "master" 5
$testConnection = New-PrivateConnectionString $db 30
$escapedTestConnection = [System.Security.SecurityElement]::Escape($testConnection)
Write-Host "[PASS] Isolated SQL connection string preflight (PowerShell $($PSVersionTable.PSVersion))"
try {
    New-Item -ItemType Directory -Path $work | Out-Null
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $diagnostics) | Out-Null
    Set-Content -LiteralPath $diagnostics -Value "Private LocalDB startup diagnostics" -Encoding UTF8
    # Copy binaries only. Do not load World.exe.config or any real settings.
    Get-ChildItem -LiteralPath $world -Filter "*.dll" -File | Copy-Item -Destination $work
    Copy-Item -LiteralPath (Join-Path $root "Database/Migrations/20260720_TradeOperation.sql") -Destination (Join-Path $work "TradeOperation.sql")
    Copy-Item -LiteralPath (Join-Path $root "Database/Migrations/20260720_BazaarListingOperation.sql") -Destination (Join-Path $work "BazaarListingOperation.sql")
    Copy-Item -LiteralPath (Join-Path $root "Database/Migrations/20261212_EconomicConcurrency.sql") -Destination (Join-Path $work "EconomicConcurrency.sql")
    $bindingRedirects = Get-IsolatedBindingRedirects $work
    $config = @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <configSections>
    <section name="entityFramework" type="System.Data.Entity.Internal.ConfigFile.EntityFrameworkSection, EntityFramework, Version=6.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" requirePermission="false"/>
  </configSections>
  <connectionStrings>
    <clear/>
    <add name="NosGmContext" providerName="System.Data.SqlClient" connectionString="$escapedTestConnection"/>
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
    # Check the actual generated configuration, not just its source string.
    [xml]$writtenConfig = Get-Content -LiteralPath "$exe.config" -Raw
    $entry = $writtenConfig.SelectSingleNode("/configuration/connectionStrings/add[@name='NosGmContext']")
    if ($null -eq $entry -or
        $entry.GetAttribute("providerName") -cne "System.Data.SqlClient" -or
        $entry.GetAttribute("connectionString") -cne $testConnection -or
        $writtenConfig.SelectNodes("/configuration/connectionStrings/add").Count -ne 1 -or
        $writtenConfig.SelectNodes("/configuration/connectionStrings/clear").Count -ne 1) {
        throw "Generated SQL harness configuration failed isolation validation."
    }
    Write-Host "[PASS] Generated private SQL configuration validated"
    $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    if (-not (Test-Path -LiteralPath $csc -PathType Leaf)) { throw "Framework C# compiler missing." }
    $references = @("EntityFramework.dll","NosGm.DAL.EF.dll","NosGm.DAL.DAO.dll",
        "NosGm.Data.dll","NosGm.Domain.dll","NosGm.Mapper.dll","NosGm.DAL.Interface.dll",
        "NosGm.DAL.dll","Newtonsoft.Json.dll")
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

    $instanceAttempted = $true
    Start-PrivateInstance $true
    $databaseMayExist = $true
    Invoke-Probe "run"
    # Stop the actual database process after all client connections have closed.
    Invoke-LocalDb @("stop",$instance) | Out-Null
    Start-PrivateInstance $false
    Invoke-Probe "verify"
    # Preserve all phase 6B checks before running independent 6C scenarios.
    Invoke-Probe "advanced"
    Write-Host "[PASS] SQL Server LocalDB integration and recovery"
}
catch {
    $primaryFailure = $_
    Write-PrivateDiagnostics
    throw
}
finally {
    # Never act on an existing shared/default instance. Check our exact name,
    # including instances partially created during a failed native command.
    $cleanupFailure = $null
    try {
        if ($instanceAttempted -and (Test-PrivateInstance)) {
            try {
                if ($databaseMayExist) {
                    Start-PrivateInstance $false
                    Invoke-Probe "cleanup"
                }
            } finally {
                try { Invoke-LocalDb @("stop",$instance,"-k") | Out-Null }
                finally { Invoke-LocalDb @("delete",$instance) | Out-Null }
            }
            if (Test-PrivateInstance) { throw "Private LocalDB instance still exists after cleanup." }
        }
    } catch {
        $cleanupFailure = $_
        Write-Warning "Private LocalDB cleanup failed: $($_.Exception.Message)"
    } finally {
        try {
            if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
        } catch {
            if ($null -eq $cleanupFailure) { $cleanupFailure = $_ }
            Write-Warning "Private test directory cleanup failed: $($_.Exception.Message)"
        }
    }
    if ($null -ne $cleanupFailure -and $null -eq $primaryFailure) { throw $cleanupFailure }
}
