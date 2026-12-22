[CmdletBinding()]
param(
    [string]$CertificateManifest,
    [switch]$SkipBuild,
    [switch]$Net11Pilot,
    [switch]$UseFileScopedRootTrust,
    [string]$Net11SqlRunToken,
    [ValidateRange(1024, 65535)]
    [int]$Port = 7443,
    [ValidateRange(10, 120)]
    [int]$StartupTimeoutSeconds = 45
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

if ($env:OS -ne "Windows_NT") {
    throw "The live NosGM authentication gRPC acceptance test requires Windows."
}

function Resolve-DotNet10Executable {
    $candidatePaths =
        New-Object System.Collections.Generic.List[string]
    $command = Get-Command dotnet.exe -ErrorAction SilentlyContinue
    if ($command) {
        $candidatePaths.Add([string]$command.Source)
    }

    foreach ($directory in @(
        $env:DOTNET_ROOT,
        (Join-Path $env:LOCALAPPDATA "NosGM\dotnet10"),
        (Join-Path $env:LOCALAPPDATA "NosGM\dotnet9"),
        (Join-Path $env:ProgramFiles "dotnet"),
        (Join-Path ${env:ProgramFiles(x86)} "dotnet")
    )) {
        if (-not [string]::IsNullOrWhiteSpace($directory)) {
            $candidatePaths.Add((Join-Path $directory "dotnet.exe"))
        }
    }

    foreach ($candidatePath in @($candidatePaths | Select-Object -Unique)) {
        if (-not (Test-Path -LiteralPath $candidatePath -PathType Leaf)) {
            continue
        }

        $installedSdks = & $candidatePath --list-sdks 2>$null
        if ($LASTEXITCODE -eq 0 -and
            @($installedSdks | Where-Object { $_ -match "^10\." }).Count -gt 0) {
            return [System.IO.Path]::GetFullPath($candidatePath)
        }
    }

    throw ".NET 10 SDK was not found in PATH, DOTNET_ROOT, Program Files, or the NosGM local SDK directories."
}

function Test-NetFrameworkGrpcHttp2Support {
    $operatingSystem =
        Get-CimInstance -ClassName Win32_OperatingSystem
    $version = [Version]$operatingSystem.Version
    $isWorkstation = [int]$operatingSystem.ProductType -eq 1
    return (
        ($isWorkstation -and $version.Build -ge 22000) -or
        (-not $isWorkstation -and $version.Build -ge 17763)
    )
}

$framework = if ($Net11Pilot) { "net11.0" } else { "net10.0" }
$pilot = if ($Net11Pilot) { "true" } else { "false" }
if ($Net11Pilot) {
    if (-not $UseFileScopedRootTrust -or $env:GITHUB_ACTIONS -ne "true" -or $env:RUNNER_ENVIRONMENT -ne "github-hosted") {
        throw "The .NET 11 live acceptance requires private-root trust on a hosted runner."
    }
    $dotnetExecutable = (Get-Command dotnet.exe -ErrorAction Stop).Source
    $selectedSdk = (& $dotnetExecutable --version).Trim()
    $expectedSdk = (Get-Content -LiteralPath (Join-Path $PSScriptRoot "../eng/dotnet11/global.json") -Raw | ConvertFrom-Json).sdk.version
    if ($LASTEXITCODE -ne 0 -or $selectedSdk -cne $expectedSdk) { throw "Expected the pinned .NET 11 SDK." }
} else {
    $dotnetExecutable = Resolve-DotNet10Executable
}
$supportsNetFrameworkGrpcHttp2 =
    Test-NetFrameworkGrpcHttp2Support

$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($CertificateManifest)) {
    $CertificateManifest = Join-Path `
        $root `
        "artifacts\authentication-grpc-local\manifest.json"
}
$manifestPath = [System.IO.Path]::GetFullPath($CertificateManifest)
$sqlProbe = $null
if (-not [string]::IsNullOrEmpty($Net11SqlRunToken)) {
    $runId = [guid]::Empty
    if (-not $Net11Pilot -or -not $UseFileScopedRootTrust -or
        -not [guid]::TryParseExact($Net11SqlRunToken, "N", [ref]$runId) -or
        $runId -eq [guid]::Empty -or $runId.ToString("N") -cne $Net11SqlRunToken) {
        throw "Combined SQL acceptance requires a canonical hosted .NET 11 run token."
    }
    $privateWork = Join-Path $env:RUNNER_TEMP "NosGMTrade11-$Net11SqlRunToken"
    $expectedManifest = Join-Path $privateWork "grpc-foundation25/manifest.json"
    if ($manifestPath -ine [IO.Path]::GetFullPath($expectedManifest)) {
        throw "Combined SQL acceptance requires the private per-run certificate bundle."
    }
    $sqlProbe = Join-Path $privateWork "NosGM.Persistence.Sql.SelfTest.dll"
    $runtime = Get-Content -LiteralPath ([IO.Path]::ChangeExtension($sqlProbe, "runtimeconfig.json")) -Raw | ConvertFrom-Json
    if ($runtime.runtimeOptions.tfm -cne "net11.0" -or -not (Test-Path -LiteralPath $sqlProbe -PathType Leaf)) {
        throw "Expected the private .NET 11 SQL acceptance binary."
    }
}
if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
    throw "The local authentication certificate manifest does not exist: $manifestPath"
}

$manifest =
    Get-Content -LiteralPath $manifestPath -Raw |
    ConvertFrom-Json
if ($manifest.SchemaVersion -ne 1 -or $null -eq $manifest.Clients) {
    throw "The local authentication certificate manifest is invalid."
}

$credentialsPath =
    [System.IO.Path]::GetFullPath([string]$manifest.CredentialsPath)
if (-not (Test-Path -LiteralPath $credentialsPath -PathType Leaf)) {
    throw "The DPAPI-protected authentication credential bundle does not exist."
}
$credentials = Import-Clixml -LiteralPath $credentialsPath
if ($credentials.SchemaVersion -ne 1) {
    throw "The DPAPI-protected authentication credential bundle is invalid."
}

$rootCertificatePath =
    [System.IO.Path]::GetFullPath(
        [string]$manifest.RootCertificatePath)
if (-not (Test-Path -LiteralPath $rootCertificatePath -PathType Leaf)) {
    throw "The NosGM development root certificate is missing."
}
if (-not $UseFileScopedRootTrust) {
    $trustedRootPath =
        "Cert:\CurrentUser\Root\" +
        [string]$manifest.RootCertificateThumbprint
    if (-not (Test-Path -LiteralPath $trustedRootPath)) {
        throw "The NosGM development root is not trusted for the current Windows user. Import '$rootCertificatePath' into Cert:\CurrentUser\Root first."
    }
}

foreach ($certificatePath in @(
    [string]$manifest.ServerCertificatePath,
    [string]$manifest.Clients.AuthBridge.CertificatePath,
    [string]$manifest.Clients.Login.CertificatePath,
    [string]$manifest.Clients.World.CertificatePath,
    [string]$manifest.Clients.Master.CertificatePath
)) {
    if (-not [System.IO.Path]::IsPathRooted($certificatePath) -or
        -not (Test-Path -LiteralPath $certificatePath -PathType Leaf)) {
        throw "The local authentication certificate bundle contains a missing or non-absolute certificate path."
    }
}

$environmentVariableNames = @(
    "NOSGM_AUTH_GRPC_SERVER_CERT_PATH",
    "NOSGM_AUTH_GRPC_SERVER_CERT_PASSWORD",
    "NOSGM_AUTH_GRPC_TRUSTED_ROOT_CERT_PATH",
    "NOSGM_AUTH_GRPC_AUTHBRIDGE_CERT_SHA256",
    "NOSGM_AUTH_GRPC_LOGIN_CERT_SHA256",
    "NOSGM_AUTH_GRPC_WORLD_CERT_SHA256",
    "NOSGM_AUTH_GRPC_MASTER_CERT_SHA256",
    "NOSGM_AUTH_GRPC_PORT",
    "NOSGM_AUTH_GRPC_TICKET_TTL_SECONDS",
    "NOSGM_AUTH_GRPC_PERMIT_TTL_SECONDS",
    "NOSGM_AUTH_GRPC_INSTANCE_ID",
    "NOSGM_AUTH_GRPC_URL",
    "NOSGM_AUTH_GRPC_LIVE_AUTHBRIDGE_CERT_PATH",
    "NOSGM_AUTH_GRPC_LIVE_AUTHBRIDGE_CERT_PASSWORD",
    "NOSGM_AUTH_GRPC_LIVE_LOGIN_CERT_PATH",
    "NOSGM_AUTH_GRPC_LIVE_LOGIN_CERT_PASSWORD",
    "NOSGM_AUTH_GRPC_LIVE_WORLD_CERT_PATH",
    "NOSGM_AUTH_GRPC_LIVE_WORLD_CERT_PASSWORD",
    "NOSGM_AUTH_GRPC_LIVE_MASTER_CERT_PATH",
    "NOSGM_AUTH_GRPC_LIVE_MASTER_CERT_PASSWORD",
    "NOSGM_AUTH_GRPC_WIRE_MODE",
    "Logging__LogLevel__Microsoft.AspNetCore.Server.Kestrel.Https"
)
$previousEnvironment = @{}
foreach ($variableName in $environmentVariableNames) {
    $previousEnvironment[$variableName] =
        [Environment]::GetEnvironmentVariable(
            $variableName,
            "Process")
}

function Restore-ProcessEnvironment {
    foreach ($variableName in $environmentVariableNames) {
        [Environment]::SetEnvironmentVariable(
            $variableName,
            $previousEnvironment[$variableName],
            "Process")
    }
}

function Set-ProcessEnvironment {
    param(
        [Parameter(Mandatory = $true)]
        [Collections.IDictionary]$Values
    )

    foreach ($entry in $Values.GetEnumerator()) {
        $variableName = [string]$entry.Key
        if ($environmentVariableNames -notcontains $variableName) {
            throw "Process environment variable is not allow-listed: $variableName"
        }
    }
    foreach ($variableName in $environmentVariableNames) {
        [Environment]::SetEnvironmentVariable(
            $variableName,
            $null,
            "Process")
    }
    foreach ($entry in $Values.GetEnumerator()) {
        [Environment]::SetEnvironmentVariable(
            [string]$entry.Key,
            [string]$entry.Value,
            "Process")
    }
}

function Invoke-Net11SqlWorldProbe {
    if ($null -eq $sqlProbe) { return }
    # Only the Login and World role certificates are needed by this isolated probe.
    $unused = @("NOSGM_AUTH_GRPC_LIVE_AUTHBRIDGE_CERT_PATH", "NOSGM_AUTH_GRPC_LIVE_AUTHBRIDGE_CERT_PASSWORD",
        "NOSGM_AUTH_GRPC_LIVE_MASTER_CERT_PATH", "NOSGM_AUTH_GRPC_LIVE_MASTER_CERT_PASSWORD")
    $saved = @{}
    try {
        foreach ($name in $unused) {
            $saved[$name] = [Environment]::GetEnvironmentVariable($name, "Process")
            [Environment]::SetEnvironmentVariable($name, $null, "Process")
        }
        & $dotnetExecutable $sqlProbe live-world $Net11SqlRunToken
        if ($LASTEXITCODE -ne 0) { throw "Combined .NET 11 SQL and live World ingress acceptance failed." }
    } finally {
        foreach ($name in $saved.Keys) {
            [Environment]::SetEnvironmentVariable($name, $saved[$name], "Process")
        }
        $saved.Clear()
    }
}

function ConvertFrom-SecureStringInMemory {
    param(
        [Parameter(Mandatory = $true)]
        [Security.SecureString]$Value
    )

    $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($Value)
    try {
        return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer)
    }
    finally {
        [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer)
    }
}

function Wait-AuthenticationRuntime {
    param(
        [Parameter(Mandatory = $true)]
        [Diagnostics.Process]$Process
    )

    $deadline = [DateTime]::UtcNow.AddSeconds($StartupTimeoutSeconds)
    while ([DateTime]::UtcNow -lt $deadline) {
        if ($Process.HasExited) {
            throw "The authentication runtime exited with code $($Process.ExitCode) before accepting connections."
        }

        $client = New-Object Net.Sockets.TcpClient
        $result = $null
        try {
            $result = $client.BeginConnect(
                "127.0.0.1",
                $Port,
                $null,
                $null)
            if ($result.AsyncWaitHandle.WaitOne(500) -and
                $client.Connected) {
                $client.EndConnect($result)
                Write-Host `
                    "[READY] Authentication gRPC on 127.0.0.1:$Port" `
                    -ForegroundColor Green
                return
            }
        }
        catch {
            # Kestrel may still be starting.
        }
        finally {
            if ($null -ne $result) {
                $result.AsyncWaitHandle.Close()
            }
            $client.Dispose()
        }
        Start-Sleep -Milliseconds 300
    }

    throw "The authentication runtime did not listen on port $Port within $StartupTimeoutSeconds seconds."
}

$authenticationOutput =
    Join-Path $root $(if ($Net11Pilot) { "artifacts\authentication-grpc-acceptance\runtime-net11" } else { "artifacts\authentication-grpc-acceptance\runtime" })
$authenticationProject = Join-Path `
    $root `
    "Data\NosGm.Program\NosGm.Authentication.Server\NosGm.Authentication.Server.csproj"
$selfTestProject = Join-Path `
    $root `
    "tests\NosGm.Authentication.Runtime.SelfTest\NosGm.Authentication.Runtime.SelfTest.csproj"
$selfTestAssembly = Join-Path `
    $root `
    "tests\NosGm.Authentication.Runtime.SelfTest\bin\Release\$framework\NosGm.Authentication.Runtime.SelfTest.dll"

if (-not $SkipBuild) {
    & $dotnetExecutable publish `
        $authenticationProject `
        --configuration Release `
        --output $authenticationOutput `
        --disable-build-servers `
        -m:1 `
        -nodeReuse:false `
        -p:BuildInParallel=false `
        -p:NosGmLegacyBuild=false `
        "-p:NosGmNet11Pilot=$pilot" `
        -p:UseSharedCompilation=false `
        --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "Authentication runtime publish failed."
    }

    & $dotnetExecutable build `
        $selfTestProject `
        --configuration Release `
        --disable-build-servers `
        -m:1 `
        -nodeReuse:false `
        -p:BuildInParallel=false `
        -p:NosGmLegacyBuild=false `
        "-p:NosGmNet11Pilot=$pilot" `
        -p:UseSharedCompilation=false `
        --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "Authentication runtime self-test build failed."
    }
}

$authenticationAssembly =
    Join-Path $authenticationOutput "NosGm.Authentication.Server.dll"
foreach ($requiredFile in @(
    $authenticationAssembly,
    $selfTestAssembly
)) {
    if (-not (Test-Path -LiteralPath $requiredFile -PathType Leaf)) {
        throw "A required live acceptance binary is missing: $requiredFile"
    }
}

if ($Net11Pilot) {
    foreach ($assembly in @($authenticationAssembly, $selfTestAssembly)) {
        $runtimeConfig = [IO.Path]::ChangeExtension($assembly, "runtimeconfig.json")
        $runtime = Get-Content -LiteralPath $runtimeConfig -Raw | ConvertFrom-Json
        if ($runtime.runtimeOptions.tfm -cne "net11.0") { throw "Unexpected live acceptance runtime: $assembly" }
    }
}

$runtimeProcess = $null
try {
    Set-ProcessEnvironment -Values @{
        NOSGM_AUTH_GRPC_SERVER_CERT_PATH =
            [string]$manifest.ServerCertificatePath
        NOSGM_AUTH_GRPC_SERVER_CERT_PASSWORD =
            ConvertFrom-SecureStringInMemory $credentials.Server
        NOSGM_AUTH_GRPC_TRUSTED_ROOT_CERT_PATH =
            $(if ($UseFileScopedRootTrust) {
                $rootCertificatePath
            } else {
                $null
            })
        NOSGM_AUTH_GRPC_AUTHBRIDGE_CERT_SHA256 =
            [string]$manifest.Clients.AuthBridge.Sha256
        NOSGM_AUTH_GRPC_LOGIN_CERT_SHA256 =
            [string]$manifest.Clients.Login.Sha256
        NOSGM_AUTH_GRPC_WORLD_CERT_SHA256 =
            [string]$manifest.Clients.World.Sha256
        NOSGM_AUTH_GRPC_MASTER_CERT_SHA256 =
            [string]$manifest.Clients.Master.Sha256
        NOSGM_AUTH_GRPC_PORT = $Port.ToString()
        NOSGM_AUTH_GRPC_TICKET_TTL_SECONDS = "120"
        NOSGM_AUTH_GRPC_PERMIT_TTL_SECONDS = "120"
        NOSGM_AUTH_GRPC_INSTANCE_ID = "authentication-acceptance-1"
        "Logging__LogLevel__Microsoft.AspNetCore.Server.Kestrel.Https" =
            $(if ($UseFileScopedRootTrust) {
                "Trace"
            } else {
                $null
            })
    }
    $runtimeProcess = Start-Process `
        -FilePath $dotnetExecutable `
        -ArgumentList @($authenticationAssembly) `
        -WorkingDirectory $authenticationOutput `
        -NoNewWindow `
        -PassThru
    Restore-ProcessEnvironment
    Wait-AuthenticationRuntime -Process $runtimeProcess

    Set-ProcessEnvironment -Values @{
        NOSGM_AUTH_GRPC_URL = "https://127.0.0.1:$Port"
        NOSGM_AUTH_GRPC_TRUSTED_ROOT_CERT_PATH =
            $(if ($UseFileScopedRootTrust) {
                $rootCertificatePath
            } else {
                $null
            })
        NOSGM_AUTH_GRPC_LIVE_AUTHBRIDGE_CERT_PATH =
            [string]$manifest.Clients.AuthBridge.CertificatePath
        NOSGM_AUTH_GRPC_LIVE_AUTHBRIDGE_CERT_PASSWORD =
            ConvertFrom-SecureStringInMemory $credentials.AuthBridge
        NOSGM_AUTH_GRPC_LIVE_LOGIN_CERT_PATH =
            [string]$manifest.Clients.Login.CertificatePath
        NOSGM_AUTH_GRPC_LIVE_LOGIN_CERT_PASSWORD =
            ConvertFrom-SecureStringInMemory $credentials.Login
        NOSGM_AUTH_GRPC_LIVE_WORLD_CERT_PATH =
            [string]$manifest.Clients.World.CertificatePath
        NOSGM_AUTH_GRPC_LIVE_WORLD_CERT_PASSWORD =
            ConvertFrom-SecureStringInMemory $credentials.World
        NOSGM_AUTH_GRPC_LIVE_MASTER_CERT_PATH =
            [string]$manifest.Clients.Master.CertificatePath
        NOSGM_AUTH_GRPC_LIVE_MASTER_CERT_PASSWORD =
            ConvertFrom-SecureStringInMemory $credentials.Master
    }

    [Environment]::SetEnvironmentVariable(
        "NOSGM_AUTH_GRPC_WIRE_MODE",
        "GRPCWEB",
        "Process")
    Write-Host "[TEST] Windows 10 gRPC-Web authentication acceptance"
    & $dotnetExecutable $selfTestAssembly --live
    if ($LASTEXITCODE -ne 0) {
        throw "Windows 10 gRPC-Web authentication acceptance failed."
    }
    Invoke-Net11SqlWorldProbe

    if ($supportsNetFrameworkGrpcHttp2) {
        [Environment]::SetEnvironmentVariable(
            "NOSGM_AUTH_GRPC_WIRE_MODE",
            "HTTP2",
            "Process")
        Write-Host "[TEST] Native HTTP/2 authentication acceptance"
        & $dotnetExecutable $selfTestAssembly --live
        if ($LASTEXITCODE -ne 0) {
            throw "Native HTTP/2 authentication acceptance failed."
        }
        Invoke-Net11SqlWorldProbe
    }
    else {
        if ($null -ne $sqlProbe) { throw "Combined hosted acceptance requires native HTTP/2 as well as gRPC-Web." }
        Write-Host `
            "[SKIP] Native HTTP/2 is unavailable to the net481 callers on Windows 10; the complete stack will use GRPCWEB." `
            -ForegroundColor Yellow
    }

    Write-Host ""
    if ($supportsNetFrameworkGrpcHttp2) {
        Write-Host `
            "NosGM authentication gRPC and gRPC-Web mTLS acceptance passed." `
            -ForegroundColor Green
    }
    else {
        Write-Host `
            "NosGM authentication gRPC-Web mTLS acceptance passed for Windows 10." `
            -ForegroundColor Green
    }
}
finally {
    Restore-ProcessEnvironment
    if ($null -ne $runtimeProcess) {
        try {
            if (-not $runtimeProcess.HasExited) {
                Stop-Process -Id $runtimeProcess.Id -Force
            }
        }
        finally {
            $runtimeProcess.Dispose()
        }
    }
}
