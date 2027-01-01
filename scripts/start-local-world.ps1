#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateRange(2,252)][int]$Connections,
    [Parameter(Mandatory)][ValidateSet("check","login","hold","load","transfer","handoff","authority")][string]$Mode,
    [ValidateSet("GRPCWEB","HTTP2")][string]$Wire = "GRPCWEB",
    [switch]$SqlPooling,
    [switch]$NoSqlPooling,
    [ValidateRange(1,3)][int]$Channels = 1,
    [switch]$SharedCatalog,
    [switch]$Soak,
    [switch]$InspectPackets,
    [switch]$OpenInspector
)
$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest
$inspect = $InspectPackets -or $OpenInspector
if ($inspect -and $Mode -ne 'login') { throw "PacketInspector requires -Mode login" }
if ($Mode -eq 'login' -and $Connections -ne 3) { throw "Login requires two active and one blocked fixture" }
$wave = $Mode -eq 'authority' -and $Connections -ne 6
if ($Mode -eq 'handoff' -and $Connections -ne 6) { throw "Handoff requires -Connections 6" }
if ($wave -and $Connections -notin 10,50,252) { throw "Authority requires 6 fixtures or a wave of 10, 50 or 252 players" }
if (-not $wave -and $Connections -gt 250) { throw "Only a three-World authority wave may exceed 250" }
if ($SharedCatalog -and ($Mode -ne 'load' -or $Channels -ne 3 -or $Connections -notin 10,84)) {
    throw "SharedCatalog requires load with three channels of 10 or 84"
}
if ($Soak -and ($Mode -ne 'load' -or $Channels -ne 3 -or $Connections -ne 84)) { throw "Soak requires load with three channels of 84" }
$duration = if ($Soak) { 1800 } else { 300 }
if ($SqlPooling -and $NoSqlPooling) { throw "Choose only one SQL pooling option." }
if (-not $IsWindows) { throw "Windows and SQL Server LocalDB are required." }
if ($Mode -eq 'load' -and $Connections -notin 10,50,84,100) { throw "Load mode supports -Connections 10, 50, 84 or 100" }
if ($Channels -gt 1 -and ($Mode -ne 'load' -or $Connections -notin 10,84)) { throw "Channels require load mode with -Connections 10 or 84" }
$root = Split-Path $PSScriptRoot -Parent
$run = [guid]::NewGuid().ToString("N")
$instance = "NosGM401_$run"
$work = Join-Path ([IO.Path]::GetTempPath()) $instance
$created = $false
$auth = $null
$probe = $null
$probes = @()
$local = Get-Command SqlLocalDB.exe -ErrorAction SilentlyContinue
if ($local) { $localdb = $local.Source }
else {
    $localdb = (Get-ChildItem -Path (Join-Path $env:ProgramFiles "Microsoft SQL Server/*/Tools/Binn/SqlLocalDB.exe") |
        Sort-Object FullName -Descending | Select-Object -First 1).FullName
}
function Invoke-PrivateLocalDb([string[]]$Arguments) {
    & $localdb @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Private LocalDB operation failed: $($Arguments[0])" }
}
function New-PrivateStart([string]$Executable) {
    $info = [Diagnostics.ProcessStartInfo]::new($Executable)
    $info.UseShellExecute = $false
    $info.WorkingDirectory = Split-Path $Executable -Parent
    foreach ($key in @($info.Environment.Keys)) {
        if ($key -match '^(NOSGM_|ASPNETCORE_|Kestrel__|ConnectionStrings__|DOTNET_URLS)') {
            [void]$info.Environment.Remove($key)
        }
    }
    return $info
}
function Stop-PrivateProcess($Process) {
    if ($null -ne $Process) {
        if (-not $Process.HasExited) { $Process.Kill($true); $Process.WaitForExit() }
        $Process.Dispose()
    }
}
function Read-AuthorityGeneration([Diagnostics.Process]$Process) {
    $deadline = [datetime]::UtcNow.AddSeconds(45)
    while ([datetime]::UtcNow -lt $deadline) {
        $line = $Process.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(45)).GetAwaiter().GetResult()
        if ($null -eq $line) { throw "Authority stopped before readiness" }
        if ($line -cmatch '^AUTHORITY_READY ([0-9a-f-]{36})$') {
            $generation = [guid]::ParseExact($Matches[1], 'D')
            if ($generation -eq [guid]::Empty) { throw "Empty authority generation" }
            $script:authorityOutput = $Process.StandardOutput.BaseStream.CopyToAsync([Console]::OpenStandardOutput())
            return $generation.ToString("D")
        }
        Write-Host $line
    }
    throw "Authority readiness timeout"
}
New-Item -ItemType Directory -Path $work | Out-Null
Push-Location (Join-Path $root "eng/dotnet11")
try {
    $sdk = (Get-Content ./global.json -Raw | ConvertFrom-Json).sdk.version
    if ((& dotnet --version) -cne $sdk) { throw "Install SDK $sdk before running this pilot." }
    $targets = [ordered]@{
        World = "Data/NosGm.Program/NosGm.World.LocalHost/NosGm.World.LocalHost.csproj"
        Authority = "Data/NosGm.Program/NosGm.Authentication.Server/NosGm.Authentication.Server.csproj"
        Probe = "tests/NosGM.LocalWorld.Probe/NosGM.LocalWorld.Probe.csproj"
    }
    foreach ($key in $targets.Keys) {
        $out = if ($key -eq 'World') { Join-Path $work 'Probe/World' } else { Join-Path $work $key }
        & dotnet publish (Join-Path $root $targets[$key]) -c Release -f net11.0 -o $out --disable-build-servers --nologo `
            -m:1 -p:BuildInParallel=false -p:NosGmNet11Pilot=true -p:NosGmLegacyBuild=false -p:NuGetAuditMode=all `
            "-warnAsError:MSB3539;NU1701;NU1702;NU1605;MSB3277;NU1900;NU1901;NU1902;NU1903;NU1904;NU1905"
        if ($LASTEXITCODE -ne 0) { throw "Cannot publish $key" }
    }
    $hostExe = Join-Path $work 'Probe/World/NosGm.World.LocalHost.exe'
    $negative = [Diagnostics.Process]::Start((New-PrivateStart $hostExe))
    try {
        if (-not $negative.WaitForExit(10000) -or $negative.ExitCode -ne 2) { throw "Missing config accepted" }
    } finally { Stop-PrivateProcess $negative }
    Write-Host "[PASS] Local World refuses missing configuration"
    $cert = Join-Path $work "cert"
    $settings = @{ OutputDirectory = $cert; KeyLength = 2048 }
    if ($env:GITHUB_ACTIONS -eq "true" -and $env:RUNNER_ENVIRONMENT -eq "github-hosted") {
        $settings.ManagedCertificateGenerator = $true
        $settings.Net11Pilot = $true
    }
    & (Join-Path $PSScriptRoot "new-local-authentication-certificates.ps1") @settings
    $manifest = Get-Content (Join-Path $cert "manifest.json") -Raw | ConvertFrom-Json
    $credentials = Import-Clixml -LiteralPath $manifest.CredentialsPath
    $existing = @(& $localdb info)
    if ($LASTEXITCODE -ne 0 -or $existing -contains $instance) { throw "Cannot establish fresh instance" }
    Invoke-PrivateLocalDb @("create",$instance)
    $created = $true
    Invoke-PrivateLocalDb @("start",$instance)
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
    $listener.Start()
    try { $port = $listener.LocalEndpoint.Port } finally { $listener.Stop() }
    $server = New-PrivateStart (Join-Path $work "Authority/NosGm.Authentication.Server.exe")
    $client = New-PrivateStart (Join-Path $work "Probe/NosGM.LocalWorld.Probe.exe")
    foreach ($info in @($server,$client)) {
        $info.Environment["NOSGM_AUTH_GRPC_TRUSTED_ROOT_CERT_PATH"] = $manifest.RootCertificatePath
    }
    $server.Environment["NOSGM_AUTH_GRPC_PORT"] = [string]$port
    $server.Environment["NOSGM_AUTH_GRPC_INSTANCE_ID"] = "local401-auth"
    $server.Environment["NOSGM_AUTH_GRPC_PERMIT_TTL_SECONDS"] = "15"
    if ($Mode -eq 'handoff') {
        # Shortest supported session TTL for the disposable crash test only.
        $server.Environment["NOSGM_COMMUNICATION_SESSION_TTL_SECONDS"] = "30"
    }
    $server.Environment["NOSGM_AUTH_GRPC_SERVER_CERT_PATH"] = $manifest.ServerCertificatePath
    $server.Environment["NOSGM_AUTH_GRPC_SERVER_CERT_PASSWORD"] = [Net.NetworkCredential]::new("",$credentials.Server).Password
    $client.Environment["NOSGM_AUTH_GRPC_URL"] = "https://127.0.0.1:$port"
    $client.Environment["NOSGM_AUTH_GRPC_WIRE_MODE"] = $Wire
    $client.Environment["NOSGM_LAB_SQL_POOLING"] = if ($NoSqlPooling) { "0" } else { "1" }
    if ($inspect) {
        $inspection = Join-Path $HOME "NosGM-Reports/$run/PacketInspector"
        New-Item -ItemType Directory -Path $inspection | Out-Null
        foreach ($file in 'index.html','viewer.js') {
            Copy-Item -LiteralPath (Join-Path $root "Tools/NosGM.PacketInspector/$file") -Destination $inspection
        }
        foreach ($side in 'Login','World') {
            Set-Content -LiteralPath (Join-Path $inspection "$side.js") -Value "window.NosGM$side = null" -Encoding utf8
        }
        $client.Environment["NOSGM_LAB_INSPECTOR_DIR"] = $inspection
        $dashboard = Join-Path $inspection 'index.html'
        Write-Host "NosGM.PacketInspector  $dashboard"
        if ($OpenInspector) { Invoke-Item -LiteralPath $dashboard }
    }
    foreach ($role in @("AuthBridge","Login","World","Master")) {
        $name = $role.ToUpperInvariant()
        $server.Environment["NOSGM_AUTH_GRPC_${name}_CERT_SHA256"] = $manifest.Clients.$role.Sha256
        if ($role -ne "Master") {
            $client.Environment["NOSGM_AUTH_GRPC_LIVE_${name}_CERT_PATH"] = $manifest.Clients.$role.CertificatePath
            $client.Environment["NOSGM_AUTH_GRPC_LIVE_${name}_CERT_PASSWORD"] = [Net.NetworkCredential]::new("",$credentials.$role).Password
        }
    }
    if ($Mode -eq 'load' -or $wave) {
        $server.Environment["Logging__LogLevel__Default"] = "Warning"
        $report = Join-Path $HOME "NosGM-Reports/$run"
        New-Item -ItemType Directory -Path $report | Out-Null
        Write-Host "Reports: $report"
        $client.Environment["NOSGM_REPORT_DIR"] = $report
        $client.Environment["NOSGM_SHARED_LAB"] = if ($SharedCatalog) { "1" } else { "0" }
        $client.Environment["NOSGM_LOAD_SECONDS"] = [string]$duration
    }
    if ($Mode -eq 'authority') {
        $server.Environment["NOSGM_LAB_AUTHORITY_SCOPE"] = $run
        $server.Environment["Logging__LogLevel__Default"] = "Warning"
        $server.RedirectStandardOutput = $true
        $client.RedirectStandardInput = $true
        $client.RedirectStandardOutput = $true
    }
    $auth = [Diagnostics.Process]::Start($server)
    if ($Mode -eq 'authority') {
        $generation = Read-AuthorityGeneration $auth
        $client.Environment["NOSGM_LAB_AUTHORITY_GENERATION"] = $generation
        # A different free port rules out an ordinary address-in-use failure.
        $other = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
        $other.Start()
        try { $otherPort = $other.LocalEndpoint.Port } finally { $other.Stop() }
        $server.Environment["NOSGM_AUTH_GRPC_PORT"] = [string]$otherPort
        $duplicate = [Diagnostics.Process]::Start($server)
        try {
            if (-not $duplicate.WaitForExit(15000) -or $duplicate.ExitCode -ne 4) {
                throw "Second authority did not reject duplicate scope"
            }
        } finally {
            Stop-PrivateProcess $duplicate
            $server.Environment["NOSGM_AUTH_GRPC_PORT"] = [string]$port
        }
        Write-Host "[PASS] Foundation 40.3-D competing authority rejected on another port"
    }
    $client.Environment["NOSGM_AUTH_PID"] = [string]$auth.Id
    $deadline = [datetime]::UtcNow.AddSeconds(45)
    while ($true) {
        if ($auth.HasExited -or [datetime]::UtcNow -gt $deadline) { throw "Private authority unavailable" }
        $socket = [Net.Sockets.TcpClient]::new()
        try { $socket.Connect("127.0.0.1",$port); break }
        catch [Net.Sockets.SocketException] { Start-Sleep -Milliseconds 250 }
        finally { $socket.Dispose() }
    }
    foreach ($arg in @($run,[string]$Connections,$Mode.ToLowerInvariant(),"--private")) { $client.ArgumentList.Add($arg) }
    if ($Channels -gt 1) {
        # One SQL instance and authority; each channel has its own host files and database.
        $barrier = Join-Path $work "barrier"
        New-Item -ItemType Directory -Path $barrier | Out-Null
        foreach ($i in 1..($Channels - 1)) {
            Copy-Item -LiteralPath (Join-Path $work "Probe") -Destination (Join-Path $work "Probe$i") -Recurse
        }
        foreach ($i in 0..($Channels - 1)) {
            $folder = Join-Path $work $(if ($i) { "Probe$i" } else { "Probe" })
            $client.FileName = Join-Path $folder "NosGM.LocalWorld.Probe.exe"
            $client.WorkingDirectory = $folder
            $channelReport = Join-Path $report "channel-$($i + 1)"
            New-Item -ItemType Directory -Path $channelReport | Out-Null
            $client.Environment["NOSGM_REPORT_DIR"] = $channelReport
            $client.Environment["NOSGM_LAB_CHANNEL"] = [string]$i
            $client.Environment["NOSGM_LAB_CHANNELS"] = [string]$Channels
            $client.Environment["NOSGM_LAB_BARRIER"] = $barrier
            $probes += [Diagnostics.Process]::Start($client)
        }
    } else { $probes += [Diagnostics.Process]::Start($client) }
    $probe = $probes[0]
    if ($Mode -eq 'load') {
        $timer = [Diagnostics.Stopwatch]::StartNew()
        do {
            $running = $false
            foreach ($p in $probes) {
                if (-not $p.HasExited) { $running = $true }
                elseif ($p.ExitCode -ne 0) { throw "Local World probe failed (PID $($p.Id))" }
            }
            if ($timer.Elapsed.TotalSeconds -gt ($duration + 360)) { throw "Load timeout" }
            if ($running) { Start-Sleep -Milliseconds 250 }
        } while ($running)
    } elseif ($Mode -eq 'authority') {
        $restarted = $false
        $timer = [Diagnostics.Stopwatch]::StartNew()
        while ($timer.Elapsed.TotalSeconds -lt 300) {
            $line = $probe.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(120)).GetAwaiter().GetResult()
            if ($null -eq $line) { break }
            if ($line -cne 'RESTART_AUTHORITY') { Write-Host $line; continue }
            if ($restarted -or $auth.HasExited) { throw "Unexpected authority state" }
            # Only kill the exact child launched above. Credentials stay in the
            # private server environment, never the probe command or pipe.
            Stop-PrivateProcess $auth
            $auth = $null
            $auth = [Diagnostics.Process]::Start($server)
            $next = Read-AuthorityGeneration $auth
            if ($next -eq $generation) { throw "Authority generation reused" }
            $probe.StandardInput.WriteLine($next)
            if ($wave) { $probe.StandardInput.WriteLine([string]$auth.Id) }
            $probe.StandardInput.Flush()
            $restarted = $true
        }
        if (-not $restarted -or -not $probe.WaitForExit(30000) -or $auth.HasExited) {
            throw "Authority recovery did not complete"
        }
    } elseif ($Mode -in 'check','login','transfer','handoff') {
        if (-not $probe.WaitForExit(330000)) { throw "Probe timeout" }
    } else { $probe.WaitForExit() }
    foreach ($p in $probes) { if ($p.ExitCode -ne 0) { throw "Local World probe failed" } }
    if ($inspect) {
        foreach ($side in 'Login','World') {
            $source = Get-Content -Raw -LiteralPath (Join-Path $inspection "$side.js")
            $prefix = "window.NosGM$side = "
            if (-not $source.StartsWith($prefix, [StringComparison]::Ordinal)) { throw "Invalid $side report" }
            $state = $source.Substring($prefix.Length) | ConvertFrom-Json
            if ($null -eq $state -or -not $state.finished) { throw "Incomplete $side report" }
            $snapshot = $state.snapshot
            if ($snapshot.overwritten -ne 0 -or $snapshot.bytesIn -le 0 -or $snapshot.bytesOut -le 0) {
                throw "Missing $side telemetry (overwritten=$($snapshot.overwritten), in=$($snapshot.bytesIn), out=$($snapshot.bytesOut))"
            }
            if ($side -eq 'Login' -and ($snapshot.frames -ne 14 -or $snapshot.writes -ne 5 -or
                $snapshot.noReplies -ne 9 -or @($snapshot.events | Where-Object kind -eq 'NoS0576').Count -ne 3 -or
                @($snapshot.events | Where-Object kind -eq 'NoS0577').Count -ne 11)) {
                throw "Unexpected Login counters"
            }
            if ($side -eq 'World' -and ($snapshot.frames -ne 113 -or
                @($snapshot.events | Where-Object kind -eq 'Walk').Count -ne 43 -or
                @($snapshot.events | Where-Object kind -eq 'Select').Count -ne 5 -or
                @($snapshot.events | Where-Object kind -eq 'Parameter').Count -ne 6)) {
                throw "Unexpected World frames (received=$($snapshot.frames), expected=113)"
            }
        }
        Write-Host "[PASS] PacketInspector verified private Login and World snapshots ($Wire)"
    }
    if ($wave) {
        $result = Get-Content -Raw -LiteralPath (Join-Path $report "recovery.json") | ConvertFrom-Json
        if (-not $result.passed -or $result.clients -ne $Connections -or $result.channels -ne 3 -or
            $result.reentryMs.count -ne $Connections -or $result.restored -ne $Connections -or
            $result.saved -ne $Connections -or $result.released -ne $Connections) { throw "Incomplete recovery report" }
    }
    if ($Mode -eq 'load') {
        $drives = Get-ChildItem -LiteralPath $report -Recurse -Filter summary.json -File |
            ForEach-Object { (Get-Content -Raw -LiteralPath $_.FullName | ConvertFrom-Json).sqlFiles } |
            ForEach-Object { $_.drive } | Sort-Object -Unique
        $storage = foreach ($drive in $drives) {
            try {
                if ($drive -notmatch '^[A-Za-z]:$') { throw "Unmapped volume" }
                $disk = Get-Partition -DriveLetter $drive[0] -ErrorAction Stop | Get-Disk -ErrorAction Stop
                if (@($disk).Count -ne 1) { throw "Ambiguous disk" }
                [ordered]@{ drive=$drive; diskNumber=$disk.Number; model=$disk.FriendlyName; bus=[string]$disk.BusType }
            } catch {
                Write-Warning "Disk mapping unavailable for $drive"
                [ordered]@{ drive=$drive; status="unavailable" }
            }
        }
        ConvertTo-Json -InputObject @($storage) | Set-Content -LiteralPath (Join-Path $report "storage.json")
    }
    if ($Channels -gt 1) {
        $runs = foreach ($n in 1..$Channels) {
            $r = Get-Content -Raw -LiteralPath (Join-Path $report "channel-$n/summary.json") | ConvertFrom-Json
            if ($r.sharedCatalog -ne $SharedCatalog.IsPresent -or -not $r.passed -or $r.channel -ne $n -or $r.clients -ne $Connections -or
                $r.saved -ne $Connections -or $r.targetSeconds -ne $duration -or $r.reconnects -ne ($duration / 60 - 1) -or
                $r.releases -ne ($Connections + $r.reconnects) -or
                $r.deliveries -ne ($r.rounds * $Connections * $Connections)) { throw "Invalid channel $n result" }
            $r
        }
        $starts = @($runs | ForEach-Object { ([datetimeoffset]$_.startUtc).ToUnixTimeMilliseconds() })
        $ends = @($runs | ForEach-Object { ([datetimeoffset]$_.startUtc).ToUnixTimeMilliseconds() + 1000 * $_.seconds })
        $overlap = (($ends | Measure-Object -Minimum).Minimum - ($starts | Measure-Object -Maximum).Maximum) / 1000
        if ($overlap -lt ($duration - 5)) { throw "Insufficient simultaneous load" }
        $total = [ordered]@{
            channels = $Channels
            clients = $Channels * $Connections
            sharedCatalog = $SharedCatalog.IsPresent
            targetSeconds = $duration
            overlapSeconds = [math]::Round($overlap,3)
            deliveries = ($runs | Measure-Object -Property deliveries -Sum).Sum
            saved = ($runs | Measure-Object -Property saved -Sum).Sum
            releases = ($runs | Measure-Object -Property releases -Sum).Sum
        }
        if ($SharedCatalog) {
            if ($runs[0].clusterDeadlocks -ne 0) { throw "Missing clean shared deadlock count" }
            $total['deadlocks'] = $runs[0].clusterDeadlocks
            Write-Host "[PASS] Foundation 40.2-H verified Extended Events counter, zero deadlocks through drain"
            Write-Host "[PASS] Foundation 40.2-H shared catalog, cross-world ownership and SQL drain"
        }
        $total | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $report "cluster.json")
        Write-Host "[PASS] Foundation 40.2-F $Channels channels, $($total.clients) clients, $($total.deliveries) deliveries, $($total.overlapSeconds)s overlap"
    }
} finally {
    Pop-Location
    try {
        try { foreach ($p in $probes) { Stop-PrivateProcess $p } } finally { Stop-PrivateProcess $auth }
    } finally {
        try {
            if ($created) {
                try { Invoke-PrivateLocalDb @("stop",$instance,"-k") }
                finally { Invoke-PrivateLocalDb @("delete",$instance) }
            }
        } finally { Remove-Item -LiteralPath $work -Recurse -Force }
    }
}
