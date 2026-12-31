# Windows Release integration probe. Run in a disposable process only.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
function Get-FreePort {
    $socket = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $socket.Start()
    try { return $socket.LocalEndpoint.Port } finally { $socket.Stop() }
}
$world = (Resolve-Path 'bin/Release/World').Path
function Import-WorldAssembly([string]$name) {
    [Reflection.Assembly]::LoadFrom((Join-Path $world "$name.dll"))
}
$scs = Import-WorldAssembly NosGm.SCS
$core = Import-WorldAssembly NosGm.Core
$game = Import-WorldAssembly NosGm.GameObject
$handlers = Import-WorldAssembly NosGm.Handler
$packets = Import-WorldAssembly NosGm.Packets
$library = Import-WorldAssembly NosGm.Master.Library
$config = (Import-WorldAssembly NosGm.Configuration).GetType('NosGm.Configuration.ServerConfiguration', $true)
$master = [Reflection.Assembly]::LoadFrom((Resolve-Path 'bin/Release/Master/NosGm.Master.Server.exe').Path)
$rpcPort = Get-FreePort
$key = [Guid]::NewGuid().ToString('N')
$config::IPAddress = '127.0.0.1'
$config::MasterServerPort = [string]$rpcPort
$config::MasterAuthKey = $key
$endpoint = [NosGm.SCS.Communication.Scs.Communication.EndPoints.Tcp.ScsTcpEndPoint]::new('127.0.0.1', $rpcPort)
$endpoint.LoopbackOnly = $true
$server = [NosGm.SCS.Communication.ScsServices.Service.ScsServiceBuilder]::CreateService($endpoint)
$contract = $library.GetType('NosGm.Master.Library.Interface.ICommunicationService', $true)
$implementation = $master.GetType('NosGm.Master.Server.MirroredCommunicationService', $true)
$add = $scs.GetType('NosGm.SCS.Communication.ScsServices.Service.IScsServiceApplication', $true).GetMethod('AddService')
$add.MakeGenericMethod($contract,$implementation).Invoke($server,@([Activator]::CreateInstance($implementation,$true)))
$server.Start()
$manager = $null
$socket = [Net.Sockets.TcpClient]::new()
try {
    $rpc = [NosGm.Master.Library.Client.CommunicationServiceClient]::Instance
    if (-not $rpc.Authenticate($key)) { throw 'Master RPC authentication failed' }
    $state = [NosGm.GameObject.Networking.ServerManager]::Instance
    $state.WorldId = [Guid]::NewGuid()
    $state.CharacterScreenSessions = [Activator]::CreateInstance($state.GetType().GetProperty('CharacterScreenSessions').PropertyType)
    $port = Get-FreePort
    $registration = [NosGm.Master.Library.Data.SerializableWorldServer]::new($state.WorldId,'127.0.0.1',$port,1,'AdmissionTest')
    if (-not $rpc.RegisterWorldServer($registration)) { throw 'Master refused World registration' }

    $packet = $packets.GetType('NosGm.Packets.Packets.ClientPackets.NosGmEntryPointPacket',$true)
    $core.GetType('NosGm.Core.PacketFactory',$true).GetMethod('Initialize').MakeGenericMethod($packet).Invoke($null,$null)
    $type = $game.GetType('NosGm.GameObject.NetworkManager`1',$true).MakeGenericType($core.GetType('NosGm.Core.WorldCryptography',$true))
    $handler = $handlers.GetType('NosGm.Handler.PacketHandler.Command.Act4Handler',$true)
    $manager = $type.GetMethod('StartLoopbackWorld').Invoke($null,@([int]$port,$handler))
    $flags = [Reflection.BindingFlags]'NonPublic,Instance'
    $sessions = $type.BaseType.GetField('_sessions',$flags).GetValue($manager)
    $socket.Connect([Net.IPAddress]::Loopback,$port)
    $socket.GetStream().Write([byte[]](1,0x50,0x65,14),0,4)
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($timer.Elapsed.TotalSeconds -lt 6) {
        if ($sessions.Count -eq 1) {
            $session = @($sessions.Values)[0]
            if ($session.SessionId -eq 12 -and $session.GetType().GetField('_waitForPacketsAmount',$flags).GetValue($session) -eq 3) { break }
        }
        Start-Sleep -Milliseconds 20
    }
    if ($timer.Elapsed.TotalSeconds -ge 6 -or $session.IsAuthenticated) { throw 'World handshake failed' }

    # Exercise the original handler after account lookup. The temporary DTO
    # replaces the database row only. Password validation and RPCs are real.
    $entry = @($session.HandlerMethods.Values | ForEach-Object { $_.ParentHandler } |
        Where-Object { $_.GetType().Name -eq 'EntryPointPacketHandler' })[0]
    $initialize = $entry.GetType().GetMethod('CompleteAccountInitialization',$flags)
    $account = [Activator]::CreateInstance($initialize.GetParameters()[0].ParameterType)
    $account.AccountId = 710001
    $account.Name = 'AdmissionTest'
    $secret = [Guid]::NewGuid().ToString('N')
    [string]$hash = ''
    if (-not [NosGm.Core.PasswordHashService]::TryHashPassword($secret,[ref]$hash)) { throw 'Test password setup failed' }
    $account.Password = $hash
    $id = $account.AccountId
    $rpc.RegisterAccountLogin($id,12,'127.0.0.1')
    if ($rpc.IsLoginPermitted($id,13) -or !$rpc.IsLoginPermitted($id,12)) { throw 'Wrong Master session binding' }
    $parts = [string[]]::new(8)
    $parts[7] = $secret
    if (!$initialize.Invoke($entry,@($account,$parts,$false,$false)) -or !$session.IsAuthenticated -or
        $session.Account.AccountId -ne $id -or $session.HasSelectedCharacter -or
        ![object]::ReferenceEquals($state.CharacterScreenSessions[$id],$session) -or
        !$rpc.IsAccountSessionRegistered($id,12) -or $rpc.IsLoginPermitted($id,12)) {
        throw 'World account admission or replay protection failed'
    }
    $socket.Dispose()
    $timer.Restart()
    while ($timer.Elapsed.TotalSeconds -lt 12) {
        if ($sessions.IsEmpty -and $state.CharacterScreenSessions.Count -eq 0 -and !$rpc.IsAccountSessionRegistered($id,12)) {
            'WORLD_MASTER_ADMISSION_OK'
            return
        }
        Start-Sleep -Milliseconds 100
    }
    throw 'World or Master retained a disconnected account'
} finally {
    $socket.Dispose()
    if ($null -ne $manager) { $manager.StopServer() }
    $server.Stop()
}
