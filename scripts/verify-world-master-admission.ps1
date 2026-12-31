# Windows Release integration probe. Run in a disposable process only.
param([Parameter(Mandatory)][ValidatePattern('^WorldAdmission_[0-9a-f]{32}$')][string]$Instance)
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
$null = Import-WorldAssembly NosGm.DAL.EF
$null = Import-WorldAssembly NosGm.DAL
$null = Import-WorldAssembly EntityFramework
$null = Import-WorldAssembly EntityFramework.SqlServer
$secret = [Guid]::NewGuid().ToString('N')
[string]$hash = ''
if (-not [NosGm.Core.PasswordHashService]::TryHashPassword($secret,[ref]$hash)) { throw 'Test password setup failed' }
$context = [NosGm.DAL.EF.NosGmContext]::new()
try {
    $connection = $context.Database.Connection
    if ($connection.DataSource -ne "(localdb)\$Instance" -or $connection.Database -ne 'WorldAdmission') {
        throw 'Refusing non-fixture EF database'
    }
    # This empty, per-run database needs the compiled model, not a replay
    # of production migrations. Never enable automatic migrations.
    $efDatabase = [System.Data.Entity.Database]
    $efDatabase.GetMethod('SetInitializer').MakeGenericMethod($context.GetType()).Invoke($null, [object[]]@($null))
    $adapter = [System.Data.Entity.Infrastructure.IObjectContextAdapter]
    $objectContext = $adapter.GetProperty('ObjectContext').GetValue($context,$null)
    $objectContext.CreateDatabase()
    $account = [NosGm.DAL.EF.Account]::new()
    $account.Name = 'AdmissionTest'
    $account.Password = $hash
    $account.RegistrationIP = '127.0.0.1'
    $account.Language = 'en'
    $map = [NosGm.DAL.EF.Map]::new()
    $map.MapId = 1
    $map.Name = 'Admission'
    $map.GridMapId = 1
    # Original Map format: little-endian dimensions and row-major collision bytes.
    $grid = [byte[]]::new(4+16*16)
    $grid[0] = 16
    $grid[2] = 16
    $grid[4+9*16+7] = 1
    $map.Data = $grid
    $null = $context.Map.Add($map)
    $null = $context.Account.Add($account)
    $null = $context.SaveChanges()
    $id = $account.AccountId
    foreach ($slot in 0,1) {
        $row = [NosGm.DAL.EF.Character]::new()
        $row.AccountId = $id
        $row.Name = "SqlHero$slot"
        $row.MapId = 1
        $row.MapX = 8
        $row.MapY = 9
        $row.Slot = $slot
        $row.State = $slot + 1
        $row.MinilandMessage = 'Admission'
        $row.Hp = 100
        $row.Mp = 100
        $row.Level = 1
        $row.JobLevel = 1
        $null = $context.Character.Add($row)
    }
    $null = $context.SaveChanges()
} finally { $context.Dispose() }
$dao = [NosGm.DAL.DAOFactory]::CharacterDAO
$active = $dao.LoadBySlot($id,0)
if ($null -eq $active -or $active.Name -ne 'SqlHero0' -or $active.MapId -ne 1 -or
    $active.MapX -ne 8 -or $active.MapY -ne 9 -or $null -ne $dao.LoadBySlot($id,1) -or
    $null -ne $dao.LoadBySlot(($id+1),0)) { throw 'SQL slot, owner or saved location mismatch' }

$saved = [NosGm.DAL.DAOFactory]::MapDAO.LoadById($active.MapId)
$zone = [NosGm.GameObject.Map]::new($saved.MapId,$saved.GridMapId,$saved.Data)
if ($zone.IsBlockedZone($active.MapX,$active.MapY) -or !$zone.IsBlockedZone(7,9)) {
    throw 'Original World map rejected the saved tile or missed its blocked neighbor'
}

# Session 12 uses the first client framing mode. Reuse the original World
# codec for the packet body and apply that session's byte offset.
$codec = [NosGm.Core.WorldCryptography]::new()
function Send-Frame([string]$value) {
    [byte[]]$bytes = $codec.Encrypt($value)
    for ($i=0; $i -lt $bytes.Length; $i++) { $bytes[$i] = ($bytes[$i]+76) -band 255 }
    $stream.Write($bytes,0,$bytes.Length)
}
function Assert-Frame([string]$value) {
    foreach ($expected in $codec.Encrypt($value)) {
        if ($stream.ReadByte() -ne $expected) { throw "Unexpected response for $($value.Split(' ')[0])" }
    }
}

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
$socket = $null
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
    $serverType = $state.GetType()
    $state.Configuration = [Activator]::CreateInstance($serverType.GetProperty('Configuration').PropertyType)
    # World normally allocates this registry during plugin startup.
    $state.ThreadSafeGroupList = [Activator]::CreateInstance($serverType.GetField("ThreadSafeGroupList").FieldType)
    $state.CharacterRelations = [Activator]::CreateInstance($serverType.GetProperty("CharacterRelations").PropertyType)
    $state.RefreshRanking()
    $serverType::Maps.Add($zone)
    $serverType::Maps.Add([NosGm.GameObject.Map]::new(20001,20001,$saved.Data))
    $baseMap = $serverType::GenerateMapInstance($zone.MapId,[NosGm.Domain.MapInstanceType]::BaseMapInstance,
        [NosGm.GameObject.InstanceBag]::new(),$false,$false)
    if ($null -eq $baseMap) { throw 'Base map creation failed' }
    foreach ($scenario in 'Inactive','BeforeMap','OnMap') {
        $slot = if ($scenario -eq 'Inactive') { 1 } else { 0 }
        $socket = [Net.Sockets.TcpClient]::new()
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

        $rpc.RegisterAccountLogin($id,12,'127.0.0.1')
        if ($rpc.IsLoginPermitted($id,13) -or !$rpc.IsLoginPermitted($id,12)) { throw 'Wrong Master session binding' }
        $socket.ReceiveTimeout = 30000
        $stream = $socket.GetStream()
        Send-Frame '1 AdmissionTest'
        Send-Frame "2 0 0 $secret"
        Assert-Frame 'clist_start 0'
        $gear = (@('-1') * 8) -join '.'
        $pets = (@('-1') * 26) -join '.'
        Assert-Frame "clist 0 SqlHero0 0 0 0 0 0 0 1 0 $gear 1  1 1 $pets 0 0"
        Assert-Frame 'clist_end'
        if (!$session.IsAuthenticated -or
            $session.Account.AccountId -ne $id -or $session.HasSelectedCharacter -or
            ![object]::ReferenceEquals($state.CharacterScreenSessions[$id],$session) -or
            !$rpc.IsAccountSessionRegistered($id,12) -or $rpc.IsLoginPermitted($id,12)) {
            throw 'World account admission or replay protection failed'
        }
        if ($slot -eq 1) {
            Send-Frame '3 select 1'
            try {
                if ($stream.ReadByte() -ne -1) { throw 'Inactive selection received a response' }
            } catch {
                $cause = $_.Exception.GetBaseException()
                if ($cause -isnot [Net.Sockets.SocketException] -or
                    $cause.SocketErrorCode -ne [Net.Sockets.SocketError]::ConnectionReset) { throw }
            }
            if ($session.HasSelectedCharacter -or $session.GetType().GetField('_lastPacketId',$flags).GetValue($session) -ne 3) {
                throw 'Inactive selection was not processed and rejected'
            }
        } else {
            Send-Frame '3 select 0'
            Assert-Frame 'OK'
            $online = $rpc.RetrieveOnlineCharacters($active.CharacterId)
            if (!$session.HasSelectedCharacter -or $session.Character.CharacterId -ne $active.CharacterId -or
                $online.Length -ne 1 -or $online[0][0] -ne $active.CharacterId -or
                $session.Character.MapInstanceId -ne $baseMap.MapInstanceId -or
                $session.Character.PositionX -ne 8 -or $session.Character.PositionY -ne 9 -or
                $state.CharacterScreenSessions.Count -ne 0) { throw 'Active World selection or spawn location mismatch' }
        }
        if ($scenario -eq 'OnMap') {
            $last = $session.GetType().GetField('_lastPacketId',$flags)
            $drain = $session.GetType().GetField('_receiveDrainScheduled',$flags)
            function Send-Command([int]$sequence,[string]$command) {
                Send-Frame "$sequence $command"
                $wait = [Diagnostics.Stopwatch]::StartNew()
                while ($wait.Elapsed.TotalSeconds -lt 20 -and $session.IsConnected) {
                    if ($last.GetValue($session) -eq $sequence -and $drain.GetValue($session) -eq 0) { return }
                    Start-Sleep -Milliseconds 15
                }
                throw "World did not finish command $sequence (connected=$($session.IsConnected))"
            }
            Send-Command 4 'game_start'
            if (![object]::ReferenceEquals($baseMap.GetSessionByCharacterId($active.CharacterId),$session) -or
                ![object]::ReferenceEquals($session.CurrentMapInstance,$baseMap) -or
                $session.Character.GenerateCMap() -ne 'c_map 0 1 0') {
                throw 'Original ChangeMap did not register the SQL character on the selected map'
            }
            # Verify the actual outbound map frame among the startup packets.
            $expectedMap = $codec.Encrypt('c_map 0 1 0')
            $index = 0
            $stream.ReadTimeout = 3000
            for ($n=0; $n -lt 131072 -and $index -lt $expectedMap.Length; $n++) {
                $value = $stream.ReadByte()
                if ($value -lt 0) { break }
                if ($value -eq $expectedMap[$index]) { $index++ }
                elseif ($value -eq $expectedMap[0]) { $index = 1 }
                else { $index = 0 }
            }
            if ($index -ne $expectedMap.Length) { throw 'Missing World c_map reply' }
            $player = $session.Character
            $before = $player.LastMove
            Send-Command 5 'walk 7 9 0 10'
            Send-Command 6 'walk 16 9 0 10'
            if ($player.PositionX -ne 8 -or $player.PositionY -ne 9 -or $player.LastMove -ne $before) {
                throw 'World accepted a blocked or out-of-bounds destination'
            }
            Send-Command 7 'walk 9 9 0 10'
            if ($player.PositionX -ne 9 -or $player.PositionY -ne 9 -or
                $player.MapX -ne 9 -or $player.MapY -ne 9 -or $player.LastMove -le $before) {
                throw 'Original walk did not advance the character and base map coordinates'
            }
        }
        $socket.Dispose()
        $timer.Restart()
        while ($timer.Elapsed.TotalSeconds -lt 15) {
            if ($sessions.IsEmpty -and $state.CharacterScreenSessions.Count -eq 0 -and
                $null -eq $baseMap.GetSessionByCharacterId($active.CharacterId) -and
                $null -eq $state.GetSessionByCharacterId($active.CharacterId) -and !$rpc.IsAccountSessionRegistered($id,12)) { break }
            Start-Sleep -Milliseconds 100
        }
        if ($timer.Elapsed.TotalSeconds -ge 15) {
            $inWorld = $null -ne $state.GetSessionByCharacterId($active.CharacterId)
            $inMaster = $rpc.IsAccountSessionRegistered($id,12)
            throw "Retained $scenario TCP=$($sessions.Count) screens=$($state.CharacterScreenSessions.Count) world=$inWorld master=$inMaster"
        }
    }
    'WORLD_MASTER_ADMISSION_OK'
} finally {
    if ($null -ne $socket) { $socket.Dispose() }
    if ($null -ne $manager) { $manager.StopServer() }
    $server.Stop()
}
