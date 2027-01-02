param(
    [string]$AssemblyPath = "",
    [string]$NetworkClientSourcePath = "Data/NosGm.Core/Networking/NetworkClient.cs",
    [string]$ServerClientSourcePath = "Data/NosGm.Core/Networking/Communication/Scs/Server/ScsServerClient.cs"
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

if ([string]::IsNullOrWhiteSpace($AssemblyPath)) {
    $candidates = @(
        "Data/NosGm.Core/bin/Release/NosGm.Core.dll",
        "bin/Release/World/NosGm.Core.dll",
        "bin/Release/Login/NosGm.Core.dll"
    )
    $AssemblyPath = $candidates |
        Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } |
        Select-Object -First 1
}

if ([string]::IsNullOrWhiteSpace($AssemblyPath) -or
    -not (Test-Path -LiteralPath $AssemblyPath -PathType Leaf)) {
    throw "Compiled NosGm.Core assembly was not found. Build the solution in Release first."
}

$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $AssemblyPath))
$networkClientType = $assembly.GetType("NosGm.Core.NetworkClient", $true, $false)
$serverClientType = $assembly.GetType(
    "NosGm.Core.Networking.Communication.Scs.Server.ScsServerClient",
    $true,
    $false)

$splitMethod = $networkClientType.GetMethod(
    "TrySplitInitialCustomParameterFrame",
    [Reflection.BindingFlags]::NonPublic -bor [Reflection.BindingFlags]::Static)
if ($null -eq $splitMethod) {
    throw "NetworkClient.TrySplitInitialCustomParameterFrame was not found in $AssemblyPath"
}

$baseTransform = $serverClientType.GetMethod(
    "TransformReceivedMessages",
    [Reflection.BindingFlags]::NonPublic -bor [Reflection.BindingFlags]::Instance)
$overrideTransform = $networkClientType.GetMethod(
    "TransformReceivedMessages",
    [Reflection.BindingFlags]::NonPublic -bor [Reflection.BindingFlags]::Instance)
if ($null -eq $baseTransform -or $null -eq $overrideTransform -or
    -not $baseTransform.IsVirtual -or
    $overrideTransform.GetBaseDefinition() -ne $baseTransform) {
    throw "The ordered receive-message transformation hook is not wired through ScsServerClient and NetworkClient."
}
Write-Host "[PASS] NetworkClient overrides the ordered receive-message transformation hook."

function Invoke-Split {
    param([byte[]]$Data)

    $arguments = New-Object object[] 3
    $arguments[0] = $Data
    $arguments[1] = $null
    $arguments[2] = $null
    $success = [bool]$splitMethod.Invoke($null, $arguments)
    return [pscustomobject]@{
        Success = $success
        Custom = [byte[]]$arguments[1]
        Remainder = [byte[]]$arguments[2]
    }
}

function Assert-Bytes {
    param(
        [string]$Name,
        [byte[]]$Expected,
        [byte[]]$Actual
    )

    if ($null -eq $Actual -or $Expected.Length -ne $Actual.Length) {
        throw "$Name length mismatch. Expected=$($Expected.Length) Actual=$(if ($null -eq $Actual) { '<null>' } else { $Actual.Length })"
    }

    for ($i = 0; $i -lt $Expected.Length; $i++) {
        if ($Expected[$i] -ne $Actual[$i]) {
            throw "$Name byte mismatch at index $i. Expected=$($Expected[$i]) Actual=$($Actual[$i])"
        }
    }
}

$combined = [byte[]](0x41, 0x52, 0x0E, 0x90, 0x91, 0xFF, 0x22)
$combinedResult = Invoke-Split $combined
if (-not $combinedResult.Success) {
    throw "A combined initial World frame should split at the 0x0E terminator."
}
Assert-Bytes "Combined custom parameter" ([byte[]](0x41, 0x52, 0x0E)) $combinedResult.Custom
Assert-Bytes "Combined encrypted tail" ([byte[]](0x90, 0x91, 0xFF, 0x22)) $combinedResult.Remainder
Write-Host "[PASS] Combined SessionId and encrypted tail are preserved byte-for-byte."

$exact = [byte[]](0x41, 0x52, 0x0E)
$exactResult = Invoke-Split $exact
if (-not $exactResult.Success) {
    throw "An exact initial custom-parameter frame should be accepted."
}
Assert-Bytes "Exact custom parameter" $exact $exactResult.Custom
Assert-Bytes "Exact empty tail" ([byte[]]@()) $exactResult.Remainder
Write-Host "[PASS] An exact SessionId frame produces an empty tail."

$withoutTerminator = Invoke-Split ([byte[]](0x41, 0x52, 0x53))
if ($withoutTerminator.Success) {
    throw "A fragmented custom parameter without 0x0E must remain buffered instead of being split."
}
Write-Host "[PASS] A fragmented SessionId waits for the protocol terminator."

$invalidLeadingTerminator = Invoke-Split ([byte[]](0x0E, 0x41, 0x52))
if ($invalidLeadingTerminator.Success) {
    throw "A leading 0x0E without custom-parameter content must not be accepted."
}
Write-Host "[PASS] An empty leading custom parameter is rejected."

foreach ($sourcePath in @($NetworkClientSourcePath, $ServerClientSourcePath)) {
    if (-not (Test-Path -LiteralPath $sourcePath -PathType Leaf)) {
        throw "Required source contract file was not found: $sourcePath"
    }
}

$networkSource = Get-Content -LiteralPath $NetworkClientSourcePath -Raw
$bufferPath = Join-Path (Split-Path -Parent $NetworkClientSourcePath) "InitialWorldFrameBuffer.cs"
$bufferSource = Get-Content -LiteralPath $bufferPath -Raw
$serverSource = Get-Content -LiteralPath $ServerClientSourcePath -Raw
if ($networkSource.IndexOf("MaximumInitialCustomParameterBytes", [StringComparison]::Ordinal) -lt 0 -or
    $networkSource.IndexOf("_initialWorldFrame.Append(rawMessage.MessageData)", [StringComparison]::Ordinal) -lt 0 -or
    $bufferSource.IndexOf("_pendingInitialCustomParameterBytes", [StringComparison]::Ordinal) -lt 0 -or
    $bufferSource.IndexOf("MaximumInitialCustomParameterBytes - pendingLength", [StringComparison]::Ordinal) -lt 0) {
    throw "The fragmented initial World frame is not bounded and buffered."
}
if ($serverSource.IndexOf(
        "foreach (IScsMessage transformedMessage in TransformReceivedMessages(message))",
        [StringComparison]::Ordinal) -lt 0) {
    throw "ScsServerClient does not dispatch transformed logical messages in order."
}
Write-Host "[PASS] Fragment buffering is bounded and transformed messages are dispatched in order."

Write-Host "Modern World ingress preserves the encrypted tail that shares a transport frame with the initial SessionId."

# Run the Framework implementation of the same TCP listener in an isolated
# process. Socket callbacks run in compiled code, without PowerShell runspaces.
Add-Type -ReferencedAssemblies @($assembly.Location, "System.dll", "System.Core.dll") -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using NosGm.Core;
using NosGm.Core.Networking.Modern;

public static class WorldBridgeProbe
{
    public static void Run()
    {
        var frames = new List<byte[]>();
        int closed = 0;
        var server = new ModernTcpServer(new IPEndPoint(IPAddress.Loopback, 0), true, 2, 16, 8192,
            TimeSpan.FromSeconds(5), socket => new WorldNetworkClient(socket, client =>
            {
                client.Initialize(new WorldCryptography());
                client.FrameReceived += (sender, frame) =>
                {
                    frames.Add(frame.Data);
                    if (frames.Count == 3) client.SendPacket("wopen 8");
                };
            }, client => Interlocked.Increment(ref closed)));
        try
        {
            using (var tcp = new TcpClient())
            {
                tcp.ReceiveTimeout = 10000;
                tcp.Connect(server.LocalEndPoint);
                var stream = tcp.GetStream();
                // Parameter "0 12", then two opaque frames terminated for session 12.
                stream.Write(new byte[] { 1, 0x50 }, 0, 2);
                stream.Write(new byte[] { 0x65, 14, 2, 3 }, 0, 4);
                stream.Write(new byte[] { 75, 4, 5, 75 }, 0, 4);
                foreach (byte expected in new WorldCryptography().Encrypt("wopen 8 0 0 0"))
                    if (stream.ReadByte() != expected) throw new Exception("World reply mismatch");
            }
        }
        finally
        {
            if (!server.StopAsync().Wait(10000)) throw new Exception("World bridge drain timeout");
        }
        if (closed != 1 || server.ActiveConnections != 0 || frames.Count != 3 ||
            BitConverter.ToString(frames[0]) != "01-50-65-0E" ||
            BitConverter.ToString(frames[1]) != "02-03-4B" ||
            BitConverter.ToString(frames[2]) != "04-05-4B") throw new Exception("World frame order or teardown");
    }
}
'@
[WorldBridgeProbe]::Run()
Write-Host "[PASS] Framework World bridge: loopback, ordered frames, original packet layout and single detach."

# Load the real World binaries without starting the World executable, its
# external services or a credential exchange. No gameplay is authorized.
$world = (Resolve-Path -LiteralPath "bin/Release/World").Path
$game = [Reflection.Assembly]::LoadFrom((Join-Path $world "NosGm.GameObject.dll"))
$handlers = [Reflection.Assembly]::LoadFrom((Join-Path $world "NosGm.Handler.dll"))
$entry = $handlers.GetType("NosGm.Handler.PacketHandler.Command.Act4Handler", $true)
$managerType = $game.GetType('NosGm.GameObject.NetworkManager`1', $true).MakeGenericType(
    $assembly.GetType("NosGm.Core.WorldCryptography", $true))
$packets = [Reflection.Assembly]::LoadFrom((Join-Path $world "NosGm.Packets.dll"))
$entryPacket = $packets.GetType("NosGm.Packets.Packets.ClientPackets.NosGmEntryPointPacket", $true)
$assembly.GetType("NosGm.Core.PacketFactory", $true).GetMethod("Initialize").MakeGenericMethod($entryPacket).Invoke($null, $null)
$reserve = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$reserve.Start()
try { $port = $reserve.LocalEndpoint.Port } finally { $reserve.Stop() }
$configure = $managerType.GetMethod("ConfigureWorldListener")
foreach ($case in @(
    @{ Mode = "modern-loopbak"; Address = "127.0.0.1"; Limit = 1 },
    @{ Mode = " "; Address = "127.0.0.1"; Limit = 1 },
    @{ Mode = "modern-loopback"; Address = "0.0.0.0"; Limit = 1 },
    @{ Mode = "modern-loopback"; Address = "127.0.0.1"; Limit = 0 },
    @{ Mode = "modern-loopback"; Address = "127.0.0.1"; Limit = 129 }
)) {
    try {
        $null = $configure.Invoke($null, @($case.Mode, $case.Address, $entry, $case.Limit))
        throw "Unexpected World transport configuration accepted"
    } catch {
        if ($_.Exception.GetBaseException() -isnot [ArgumentException]) { throw }
    }
}
# Preparing a listener does not bind a port or apply the lab cap to SCS.
$null = $configure.Invoke($null, @($null, "127.0.0.1", $entry, 256))
$null = $configure.Invoke($null, @("modern-loopback", "127.0.0.1", $entry, 128))
Write-Host "[PASS] World listener selection rejects unknown modes, nonlocal TCP and invalid limits before binding."
$startWorld = $managerType.GetMethod("StartLoopbackWorld", [type[]]@([int],[type],[int]))
foreach ($invalidLimit in @(0,129)) {
    try {
        $unexpected = $startWorld.Invoke($null, @([int]$port, $entry, $invalidLimit))
        $unexpected.StopServer()
        throw "World accepted an invalid session limit"
    } catch {
        if ($_.Exception.GetBaseException() -isnot [ArgumentOutOfRangeException]) { throw }
    }
}
$manager = $startWorld.Invoke($null, @([int]$port, $entry, 1))
$listener = $managerType.GetField("_modern", [Reflection.BindingFlags]"NonPublic,Instance").GetValue($manager)
$probe = [Net.Sockets.TcpClient]::new()
try {
    $sessions = $managerType.BaseType.GetField("_sessions", [Reflection.BindingFlags]"NonPublic,Instance").GetValue($manager)
    $probe.Connect([Net.IPAddress]::Loopback, $port)
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($sessions.IsEmpty -and $timer.Elapsed.TotalSeconds -lt 8) { Start-Sleep -Milliseconds 20 }
    if ($sessions.Count -ne 1) { throw "Original World session did not attach" }
    $session = @($sessions.Values)[0]
    if ($session.ListeningPort -ne $port -or $session.IsAuthenticated -or $session.HasSelectedCharacter) {
        throw "Unexpected initial World session state"
    }
    $registered = @($session.HandlerMethods.Values | ForEach-Object { $_.ParentHandler.GetType().Name })
    foreach ($name in @("SelectCharacterPacketHandler","WalkPacketHandler","UseSkillPacketHandler","GetPacketHandler","WearPacketHandler",
        "ExchangeRequestPacketHandler","BuyPacketHandler","SellPacketHandler","SayPacketHandler",
        "WhisperPacketHandler","GroupSayPacketHandler","PJoinPacketHandler","PLeavePacketHandler")) {
        if ($name -notin $registered) { throw "Original handler not registered: $name" }
    }
    $selectors = @($session.HandlerMethods.Values | Where-Object {
        $_.PacketDefinitionParameterType -and $_.PacketDefinitionParameterType.Name -eq 'SelectPacket'
    })
    if ($selectors.Count -ne 1 -or $selectors[0].ParentHandler.GetType().Name -ne 'SelectCharacterPacketHandler') {
        throw 'World must register exactly one original character selector'
    }
    $probe.GetStream().Write([byte[]](1,0x50,0x65,14),0,4)
    $timer.Restart()
    while ($session.SessionId -eq 0 -and $timer.Elapsed.TotalSeconds -lt 5) { Start-Sleep -Milliseconds 20 }
    if ($session.SessionId -ne 12 -or $session.IsAuthenticated -or $session.HasSelectedCharacter) {
        throw "Original ClientSession did not negotiate the unauthenticated parameter"
    }
    # A pending handshake occupies the only slot, even before Master admission.
    $extra = [Net.Sockets.TcpClient]::new()
    try {
        $extra.Connect([Net.IPAddress]::Loopback, $port)
        $timer.Restart()
        while ($listener.RejectedConnections -eq 0 -and $timer.Elapsed.TotalSeconds -lt 5) {
            Start-Sleep -Milliseconds 20
        }
        if ($listener.RejectedConnections -ne 1 -or $listener.ActiveConnections -ne 1 -or
            $sessions.Count -ne 1 -or ![object]::ReferenceEquals(@($sessions.Values)[0], $session)) {
            throw "World connection limit did not preserve the original session"
        }
    } finally { $extra.Dispose() }
    # Feed a refused RPC result to the compiled session. No account is registered
    # with a live Master and no credentials or authenticated state are needed.
    $complete = $session.GetType().GetMethod("CompleteAccountRegistration", [Reflection.BindingFlags]"NonPublic,Instance")
    $accountType = $session.GetType().GetProperty("Account").PropertyType
    $candidate = [Runtime.Serialization.FormatterServices]::GetUninitializedObject($accountType)
    foreach ($preserve in @($false, $true)) {
        if ($complete.Invoke($session, @($false, $candidate, $preserve)) -or
            $null -ne $session.Account -or $session.IsAuthenticated -or
            $session.PreserveAccountRegistrationOnDisconnect -or $session.HasSelectedCharacter) {
            throw "Rejected Master attachment published account state"
        }
    }
    Write-Host "[PASS] Original World session refused both account preservation modes after Master denial."
    # The original handler must reject an incomplete three-part entry before account lookup.
    # Session 12 test vectors from NosTaleWorldCodec.EncodeClientPacket for "1 A" and "2 B".
    $entryWait = $session.GetType().GetField("_waitForPacketsAmount", [Reflection.BindingFlags]"NonPublic,Instance")
    $timer.Restart()
    while ($entryWait.GetValue($session) -ne 3 -and $timer.Elapsed.TotalSeconds -lt 5) { Start-Sleep -Milliseconds 20 }
    if ($entryWait.GetValue($session) -ne 3) { throw "Entry handler did not request three parts" }
    $stream = $probe.GetStream()
    $probe.ReceiveTimeout = 5000
    $stream.Write([byte[]](79,26,43),0,3)
    $stream.Write([byte[]](10,75,79,25,43,9,75),0,7)
    try {
        if ($stream.ReadByte() -ne -1) { throw "Unexpected response to incomplete entry" }
    } catch {
        $cause = $_.Exception.GetBaseException()
        if ($cause -isnot [Net.Sockets.SocketException] -or
            $cause.SocketErrorCode -ne [Net.Sockets.SocketError]::ConnectionReset) { throw }
    }
    $lastId = $session.GetType().GetField("_lastPacketId", [Reflection.BindingFlags]"NonPublic,Instance")
    if ($lastId.GetValue($session) -ne 2 -or $session.IsAuthenticated -or $session.HasSelectedCharacter -or
        $null -ne $entryWait.GetValue($session)) { throw "Incomplete World entry was not rejected after assembly" }
    $timer.Restart()
    while ($listener.ActiveConnections -ne 0 -and $timer.Elapsed.TotalSeconds -lt 5) {
        Start-Sleep -Milliseconds 20
    }
    if ($listener.ActiveConnections -ne 0 -or !$sessions.IsEmpty) { throw "World slot was not released" }
    $replacement = [Net.Sockets.TcpClient]::new()
    try {
        $replacement.Connect([Net.IPAddress]::Loopback, $port)
        $timer.Restart()
        while ($sessions.IsEmpty -and $timer.Elapsed.TotalSeconds -lt 5) { Start-Sleep -Milliseconds 20 }
        if ($sessions.Count -ne 1 -or $listener.RejectedConnections -ne 1 -or
            [object]::ReferenceEquals(@($sessions.Values)[0], $session)) { throw "World slot not reusable" }
    } finally { $replacement.Dispose() }
    Write-Host "[PASS] World TCP session limit: invalid bounds, overflow, disconnect and reuse."
    Write-Host "[PASS] Original World entry assembled fragmented and combined frames and refused incomplete account data."
} finally {
    $probe.Dispose()
    if (-not $listener.StopAsync().Wait(10000)) { throw "Original World did not drain within 10 seconds" }
    $manager.StopServer()
}
if (-not $sessions.IsEmpty) { throw "World manager retained a disconnected session" }
Write-Host "[PASS] Original World ClientSession, 13 original handler registrations, pre-auth parameter and disconnect."

& "$PSScriptRoot/invoke-world-admission-localdb.ps1"
