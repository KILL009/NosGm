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
# Install the same async save subscription as the original World plugin.
$null = Import-WorldAssembly ChickenAPI.Events
$plugin = Get-ChildItem $world -Recurse -Filter NosGm.Plugin.BasicImplementations.dll | Select-Object -First 1
if (!$plugin) { $plugin = Get-Item 'Data/NosGm.Plugin/NosGm.Plugin.BasicImplementations/bin/Release/NosGm.Plugin.BasicImplementations.dll' }
$null = [Reflection.Assembly]::LoadFrom($plugin.FullName)
$pipeline = [ChickenAPI.Events.BasicEventPipelineAsync]::new()
$save = [Plugins.BasicImplementations.Event.Characters.CharacterSaveEventHandler]::new()
$pipeline.RegisterPostProcessorAsync($save,[NosGm.GameObject.Characters.Events.CharacterSaveEvent]).GetAwaiter().GetResult()
[NosGm.GameObject._Event.EventEntity]::InitializeEventPipeline($pipeline)
$secret = [Guid]::NewGuid().ToString('N')
[string]$hash = ''
if (-not [NosGm.Core.PasswordHashService]::TryHashPassword($secret,[ref]$hash)) { throw 'Test password setup failed' }
$context = [NosGm.DAL.EF.NosGmContext]::new()
try {
    $connection = $context.Database.Connection
    $automatic = $env:NOSGM_AUTO_LOOT_ENABLED -eq 'true'
    if ([NosGm.Configuration.WorldPolicyConfiguration]::EnableAutoLoot -ne $automatic) {
        throw 'Unexpected auto-loot policy'
    }
    $legacy = $env:NOSGM_TEST_WORLD_LISTENER -eq 'legacy'
    $catalog = if ($legacy) { 'WorldAdmissionLegacy' } elseif ($automatic) { 'WorldAdmissionAuto' } else { 'WorldAdmission' }
    if ($connection.DataSource -ne "(localdb)\$Instance" -or $connection.Database -ne $catalog) {
        throw 'Refusing non-fixture EF database'
    }
    # This empty, per-run database needs the compiled model, not a replay
    # of production migrations. Never enable automatic migrations.
    $efDatabase = [System.Data.Entity.Database]
    $efDatabase.GetMethod('SetInitializer').MakeGenericMethod($context.GetType()).Invoke($null, [object[]]@($null))
    $adapter = [System.Data.Entity.Infrastructure.IObjectContextAdapter]
    $objectContext = $adapter.GetProperty('ObjectContext').GetValue($context,$null)
    $objectContext.CreateDatabase()
    $migration = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../Database/Migrations/20260720_TradeOperation.sql')
    $null = $context.Database.ExecuteSqlCommand([System.Data.Entity.TransactionalBehavior]::DoNotEnsureTransaction,$migration,[object[]]@())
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
    $peer = [NosGm.DAL.EF.Account]::new()
    $peer.Name = 'ObserverTest'
    $peer.Password = $hash
    $peer.RegistrationIP = '127.0.0.1'
    $peer.Language = 'en'
    $null = $context.Account.Add($peer)
    $third = [NosGm.DAL.EF.Account]::new()
    $third.Name = 'WitnessTest'
    $third.Password = $hash
    $third.RegistrationIP = '127.0.0.1'
    $third.Language = 'en'
    $null = $context.Account.Add($third)
    $null = $context.Account.Add($account)
    $null = $context.SaveChanges()
    foreach ($slot in 0,1,2,3) {
        $row = [NosGm.DAL.EF.Character]::new()
        $row.AccountId = $account.AccountId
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
        if ($slot -ge 2) { $row.Gold = 100 }
        if ($slot -eq 2) {
            $row.AccountId = $peer.AccountId
            $row.Name = 'SqlPeer'
            $row.MapX = 10
            $row.Slot = 0
            $row.State = 1
        }
        if ($slot -eq 3) {
            $row.AccountId = $third.AccountId
            $row.Name = 'SqlWitness'
            $sellerRow = $row
            $row.MapX = 12
            $row.Slot = 0
            $row.State = 1
        }
        if ($slot -eq 0) { $hero = $row }
        $null = $context.Character.Add($row)
    }
    $null = $context.SaveChanges()
    $petDefinition = [NosGm.DAL.EF.NpcMonster]::new()
    $petDefinition.NpcMonsterVNum = 29016
    $petDefinition.Name = 'WitnessPet'
    $petDefinition.Speed = 10
    $petDefinition.MaxHP = 50
    $petDefinition.MaxMP = 50
    $null = $context.NpcMonster.Add($petDefinition)
    $petRow = [NosGm.DAL.EF.Entities.Mate]::new()
    $petRow.CharacterId = $sellerRow.CharacterId
    $petRow.NpcMonsterVNum = $petDefinition.NpcMonsterVNum
    $petRow.Name = 'WitnessPet'
    $petRow.Skin = 9
    $petRow.MateType = [NosGm.Domain.MateType]::Pet
    $petRow.Level = 1
    $petRow.Loyalty = 1000
    $petRow.Hp = 50
    $petRow.Mp = 50
    $petRow.IsTeamMember = $true
    $petRow.MapX = 12
    $petRow.MapY = 10
    $null = $context.Mate.Add($petRow)
    # A colored hat and a skin distinguish clist from the original map appearance.
    $outfit = @{}
    foreach ($part in 'Hat','MainWeapon','WeaponSkin') {
        $piece = [NosGm.DAL.EF.Item]::new()
        $piece.VNum = 29013 + $outfit.Count
        $piece.Name = "Witness$part"
        $piece.Type = [byte][NosGm.Domain.InventoryType]::Equipment
        $piece.ItemType = if ($part -eq 'MainWeapon') { [byte][NosGm.Domain.ItemType]::Weapon } else { [byte][NosGm.Domain.ItemType]::Fashion }
        $piece.EquipmentSlot = [NosGm.Domain.EquipmentType]$part
        $piece.IsColored = $part -eq 'Hat'
        $piece.Class = 1
        $piece.LevelMinimum = 1
        $null = $context.Item.Add($piece)
        $wearRow = [NosGm.DAL.EF.ItemInstance]::new()
        $wearRow.Id = [Guid]::NewGuid()
        $wearRow.CharacterId = $sellerRow.CharacterId
        $wearRow.Type = [NosGm.Domain.InventoryType]::Wear
        $wearRow.Slot = [int16]$piece.EquipmentSlot
        $wearRow.ItemVNum = $piece.VNum
        $wearRow.Amount = 1
        if ($piece.IsColored) { $wearRow.Design = 7 }
        $null = $context.ItemInstance.Add($wearRow)
        $outfit[$part] = $wearRow
    }
    $goods = [NosGm.DAL.EF.Item]::new()
    $goods.VNum = 29010
    $goods.Name = 'AdmissionTrade'
    $goods.Type = [byte][NosGm.Domain.InventoryType]::Main
    $goods.ItemType = [byte][NosGm.Domain.ItemType]::Main
    $goods.IsTradable = $true
    $null = $context.Item.Add($goods)
    $unit = [NosGm.DAL.EF.ItemInstance]::new()
    $unit.Id = [Guid]::NewGuid()
    $unit.CharacterId = $sellerRow.CharacterId
    $unit.Type = [NosGm.Domain.InventoryType]::Main
    $unit.Slot = 6
    $unit.ItemVNum = $goods.VNum
    $unit.Amount = 1
    $null = $context.ItemInstance.Add($unit)
    $supply = [NosGm.DAL.EF.Item]::new()
    $supply.VNum = 29009
    $supply.Name = 'AdmissionSupply'
    $supply.Type = [byte][NosGm.Domain.InventoryType]::Main
    $supply.ItemType = [byte][NosGm.Domain.ItemType]::Main
    $supply.IsSoldable = $true
    $supply.Price = 10
    $supply.SellToNpcPrice = 4
    $null = $context.Item.Add($supply)
    $potion = [NosGm.DAL.EF.Item]::new()
    $potion.VNum = 29008
    $potion.Name = 'AdmissionMana'
    $potion.Type = [byte][NosGm.Domain.InventoryType]::Main
    $potion.ItemType = [byte][NosGm.Domain.ItemType]::Potion
    $potion.Mp = 20
    $null = $context.Item.Add($potion)
    $dose = [NosGm.DAL.EF.ItemInstance]::new()
    $dose.Id = [Guid]::NewGuid()
    $dose.CharacterId = $hero.CharacterId
    $dose.Type = [NosGm.Domain.InventoryType]::Main
    $dose.Slot = 1
    $dose.ItemVNum = $potion.VNum
    $dose.Amount = 1
    $null = $context.ItemInstance.Add($dose)
    $material = [NosGm.DAL.EF.Item]::new()
    $material.VNum = 29003
    $material.Name = 'AdmissionMaterial'
    $material.Type = [byte][NosGm.Domain.InventoryType]::Etc
    $material.ItemType = [byte][NosGm.Domain.ItemType]::Production
    $null = $context.Item.Add($material)
    $stockItem = [NosGm.DAL.EF.Item]::new()
    $stockItem.VNum = 29011
    $stockItem.Name = 'AdmissionStock'
    $stockItem.Type = $material.Type
    $stockItem.ItemType = $material.ItemType
    $null = $context.Item.Add($stockItem)
    $stockRow = [NosGm.DAL.EF.ItemInstance]::new()
    $stockRow.Id = [Guid]::NewGuid()
    $stockRow.CharacterId = $hero.CharacterId
    $stockRow.Type = [NosGm.Domain.InventoryType]::Etc
    $stockRow.Slot = 38
    $stockRow.ItemVNum = $stockItem.VNum
    $stockRow.Amount = 25
    $null = $context.ItemInstance.Add($stockRow)
    $shared = [NosGm.DAL.EF.Item]::new()
    $shared.VNum = 29004
    $shared.Name = 'PartyMaterial'
    $shared.Type = $material.Type
    $shared.ItemType = $material.ItemType
    $null = $context.Item.Add($shared)
    $ring = [NosGm.DAL.EF.Item]::new()
    $ring.VNum = 29005
    $ring.Name = 'AdmissionRing'
    $ring.Type = [byte][NosGm.Domain.InventoryType]::Equipment
    $ring.ItemType = [byte][NosGm.Domain.ItemType]::Jewelery
    $ring.EquipmentSlot = [NosGm.Domain.EquipmentType]::Ring
    $ring.LevelMinimum = 1
    $ring.FireResistance = 7
    $null = $context.Item.Add($ring)
    $alternate = [NosGm.DAL.EF.Item]::new()
    $alternate.VNum = 29006
    $alternate.Name = 'AlternateRing'
    $alternate.Type = $ring.Type
    $alternate.ItemType = $ring.ItemType
    $alternate.EquipmentSlot = $ring.EquipmentSlot
    $alternate.LevelMinimum = 1
    $alternate.FireResistance = 13
    $null = $context.Item.Add($alternate)
    $weapon = [NosGm.DAL.EF.Item]::new()
    $weapon.VNum = 29007
    $weapon.Name = 'AdmissionWeapon'
    $weapon.Type = [byte][NosGm.Domain.InventoryType]::Equipment
    $weapon.ItemType = [byte][NosGm.Domain.ItemType]::Weapon
    $weapon.EquipmentSlot = [NosGm.Domain.EquipmentType]::MainWeapon
    $weapon.Class = 1
    $weapon.LevelMinimum = 1
    $weapon.DamageMinimum = 11
    $weapon.DamageMaximum = 17
    $null = $context.Item.Add($weapon)
    # One isolated, single-target magic skill. Damage comes from World.
    $spell = [NosGm.DAL.EF.Skill]::new()
    $spell.SkillVNum = 29001
    $spell.Name = 'AdmissionSpell'
    $spell.CastId = 0
    $spell.Type = 2
    $spell.SkillType = 1
    $spell.Range = 3
    $spell.MpCost = 2
    $spell.Cooldown = 100
    $null = $context.Skill.Add($spell)
    $learned = [NosGm.DAL.EF.CharacterSkill]::new()
    $learned.Id = [Guid]::NewGuid()
    $learned.SkillVNum = $spell.SkillVNum
    $learned.CharacterId = $hero.CharacterId
    $null = $context.CharacterSkill.Add($learned)
    $null = $context.SaveChanges()
} finally { $context.Dispose() }
$dao = [NosGm.DAL.DAOFactory]::CharacterDAO
$id = $account.AccountId
$active = $dao.LoadBySlot($id,0)
if ($null -eq $active -or $active.Name -ne 'SqlHero0' -or $active.MapId -ne 1 -or
    $active.MapX -ne 8 -or $active.MapY -ne 9 -or $null -ne $dao.LoadBySlot($id,1) -or
    $null -ne $dao.LoadBySlot(($id+100),0)) { throw 'SQL slot, owner or saved location mismatch' }

$saved = [NosGm.DAL.DAOFactory]::MapDAO.LoadById($active.MapId)
$zone = [NosGm.GameObject.Map]::new($saved.MapId,$saved.GridMapId,$saved.Data)
if ($zone.IsBlockedZone($active.MapX,$active.MapY) -or !$zone.IsBlockedZone(7,9)) {
    throw 'Original World map rejected the saved tile or missed its blocked neighbor'
}

# Sessions 12 through 15 use the first client framing mode. Reuse the original World
# codec for the packet body and apply that session's byte offset.
$codec = [NosGm.Core.WorldCryptography]::new()
function Send-Frame([string]$value,$outputStream=$stream,[int]$sessionNumber=$sid) {
    [byte[]]$bytes = $codec.Encrypt($value)
    for ($i=0; $i -lt $bytes.Length; $i++) { $bytes[$i] = ($bytes[$i]+64+$sessionNumber) -band 255 }
    $outputStream.Write($bytes,0,$bytes.Length)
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
$whisperHandler = $null
$observer = $null
$witness = $null
$socket = $null
try {
    $rpc = [NosGm.Master.Library.Client.CommunicationServiceClient]::Instance
    if (-not $rpc.Authenticate($key)) { throw 'Master RPC authentication failed' }
    $state = [NosGm.GameObject.Networking.ServerManager]::Instance
    $state.WorldId = [Guid]::NewGuid()
    # Bind the same CLR callback as World without running PowerShell on the RPC thread.
    $whisperHandler = [Delegate]::CreateDelegate([EventHandler],$state,'OnMessageSentToCharacter')
    $rpc.add_MessageSentToCharacter($whisperHandler)
    $state.CharacterScreenSessions = [Activator]::CreateInstance($state.GetType().GetProperty('CharacterScreenSessions').PropertyType)
    $port = Get-FreePort
    $sessionLimit = 3
    $packet = $packets.GetType('NosGm.Packets.Packets.ClientPackets.NosGmEntryPointPacket',$true)
    $core.GetType('NosGm.Core.PacketFactory',$true).GetMethod('Initialize').MakeGenericMethod($packet).Invoke($null,$null)
    $type = $game.GetType('NosGm.GameObject.NetworkManager`1',$true).MakeGenericType($core.GetType('NosGm.Core.WorldCryptography',$true))
    $handler = $handlers.GetType('NosGm.Handler.PacketHandler.Command.Act4Handler',$true)
    $listenerMode = if ($legacy) { "" } else { 'modern-loopback' }
    $startListener = $type.GetMethod('ConfigureWorldListener').Invoke($null,
        @($listenerMode,'127.0.0.1',$handler,$sessionLimit))
    # Exercise the compiled rollback with controlled registration outcomes.
    # Each next bind uses the same port, including the real Master registration.
    foreach ($failure in 'refused','exception') {
        $trial = $startListener.Invoke([int]$port)
        $reason = if ($failure -eq 'refused') { 'Master refused World registration.' } else { 'Test RPC failure' }
        try {
            $null = $trial.RegisterWorldOrStop([Func[int,Nullable[int]]]{
                param($boundPort)
                if ($boundPort -ne $port) { throw 'Wrong World port' }
                if ($failure -eq 'exception') { throw 'Test RPC failure' }
                return $null
            })
            throw 'World accepted a failed registration'
        } catch {
            if (!$_.Exception.ToString().Contains($reason)) { throw }
        }
    }
    $manager = $startListener.Invoke([int]$port)
    $channelId = $manager.RegisterWorldOrStop([Func[int,Nullable[int]]]{
        param($boundPort)
        if ($boundPort -ne $port) { throw 'Wrong World port' }
        $registration = [NosGm.Master.Library.Data.SerializableWorldServer]::new(
            $state.WorldId,'127.0.0.1',$boundPort,$sessionLimit,'AdmissionTest')
        return $rpc.RegisterWorldServer($registration)
    })
    if ($channelId -le 0) { throw 'Expected a positive channel ID' }
    $flags = [Reflection.BindingFlags]'NonPublic,Instance'
    $sessions = $type.BaseType.GetField('_sessions',$flags).GetValue($manager)
    $serverType = $state.GetType()
    $state.Configuration = [Activator]::CreateInstance($serverType.GetProperty('Configuration').PropertyType)
    # World normally allocates this registry during plugin startup.
    $state.ThreadSafeGroupList = [Activator]::CreateInstance($serverType.GetField("ThreadSafeGroupList").FieldType)
    $state.CharacterRelations = [Activator]::CreateInstance($serverType.GetProperty("CharacterRelations").PropertyType)
    foreach ($wearRow in $outfit.Values) {
        $definitionDto = [NosGm.DAL.DAOFactory]::ItemDAO.LoadById($wearRow.ItemVNum)
        $serverType::Items.Add([NosGm.GameObject.WearableItem]::new($definitionDto))
    }
    $petNpc = [NosGm.GameObject.NpcMonster]::new()
    $petNpc.NpcMonsterVNum = $petDefinition.NpcMonsterVNum
    $petNpc.Name = $petDefinition.Name
    $petNpc.Level = 1
    $petNpc.Speed = $petDefinition.Speed
    $petNpc.MaxHP = $petDefinition.MaxHP
    $petNpc.MaxMP = $petDefinition.MaxMP
    foreach ($field in 'BCards','Skills','Drops','Teleporters') {
        $petNpc.$field = [Activator]::CreateInstance($petNpc.GetType().GetProperty($field).PropertyType)
    }
    $serverType::Npcs.Add($petNpc)
    $goodsDto = [NosGm.DAL.DAOFactory]::ItemDAO.LoadById($goods.VNum)
    $serverType::Items.Add([NosGm.GameObject.NoFunctionItem]::new($goodsDto))
    $supplyDto = [NosGm.DAL.DAOFactory]::ItemDAO.LoadById($supply.VNum)
    $serverType::Items.Add([NosGm.GameObject.NoFunctionItem]::new($supplyDto))
    $potionDto = [NosGm.DAL.DAOFactory]::ItemDAO.LoadById($potion.VNum)
    $serverType::Items.Add([NosGm.GameObject.PotionItem]::new($potionDto))
    $weaponDto = [NosGm.DAL.DAOFactory]::ItemDAO.LoadById($weapon.VNum)
    $serverType::Items.Add([NosGm.GameObject.WearableItem]::new($weaponDto))
    $alternateDto = [NosGm.DAL.DAOFactory]::ItemDAO.LoadById($alternate.VNum)
    $serverType::Items.Add([NosGm.GameObject.WearableItem]::new($alternateDto))
    $ringDto = [NosGm.DAL.DAOFactory]::ItemDAO.LoadById($ring.VNum)
    $serverType::Items.Add([NosGm.GameObject.WearableItem]::new($ringDto))
    $stockDto = [NosGm.DAL.DAOFactory]::ItemDAO.LoadById($stockItem.VNum)
    $serverType::Items.Add([NosGm.GameObject.NoFunctionItem]::new($stockDto))
    $sharedDto = [NosGm.DAL.DAOFactory]::ItemDAO.LoadById($shared.VNum)
    $serverType::Items.Add([NosGm.GameObject.NoFunctionItem]::new($sharedDto))
    $materialDto = [NosGm.DAL.DAOFactory]::ItemDAO.LoadById($material.VNum)
    $serverType::Items.Add([NosGm.GameObject.NoFunctionItem]::new($materialDto))
    $skillDto = [NosGm.DAL.DAOFactory]::SkillDAO.LoadById($spell.SkillVNum)
    $serverType::Skills.Add([NosGm.GameObject.Skill]::new($skillDto))
    $state.PenaltyLogs = [Activator]::CreateInstance($serverType.GetProperty("PenaltyLogs").PropertyType)
    foreach ($penalty in [NosGm.DAL.DAOFactory]::PenaltyLogDAO.LoadAll()) { $state.PenaltyLogs.Add($penalty) }
    $state.RefreshRanking()
    # Gold and XP share the death path. Supply the normal act metadata for this base map.
    $act = [NosGm.Data.MapTypeDTO]::new()
    $act.MapTypeId = [Int16][NosGm.Domain.MapTypeEnum]::Act1
    $act.MapTypeName = "Act1"
    $zone.MapTypes.Add($act)
    $serverType::Maps.Add($zone)
    $serverType::Maps.Add([NosGm.GameObject.Map]::new(20001,20001,$saved.Data))
    $baseMap = $serverType::GenerateMapInstance($zone.MapId,[NosGm.Domain.MapInstanceType]::BaseMapInstance,
        [NosGm.GameObject.InstanceBag]::new(),$false,$false)
    if ($null -eq $baseMap) { throw 'Base map creation failed' }
    # The original battle rules consult both arena registries even on base maps.
    $state.ArenaInstance = $serverType::GenerateMapInstance(20001,[NosGm.Domain.MapInstanceType]::ArenaInstance,
        [NosGm.GameObject.InstanceBag]::new(),$false,$true)
    $state.FamilyArenaInstance = $serverType::GenerateMapInstance(20001,[NosGm.Domain.MapInstanceType]::ArenaInstance,
        [NosGm.GameObject.InstanceBag]::new(),$false,$true)
    # Compare encrypted frame prefixes, ignoring the variable chunk length.
    # Read whole frames so a partial or unrelated startup packet cannot match.
    function Wait-Reply($inputStream,[string]$prefix,[string]$forbidden = '',[switch]$exact,[switch]$rejectWhispers) {
        if ($rejectWhispers) { $forbidden = 'spk ' }
        $excluded = if ($forbidden) { $codec.Encrypt($forbidden) }
        $expected = $codec.Encrypt($prefix)
        $inputStream.ReadTimeout = 5000
        for ($n = 0; $n -lt 1024; $n++) {
            $first = $inputStream.ReadByte()
            if ($first -lt 0) { break }
            $echo = [bool]$forbidden
            $match = $first -ge ($expected.Length - 2)
            for ($j = 1; $j -le 65536; $j++) {
                $value = $inputStream.ReadByte()
                if ($value -lt 0) { throw 'Truncated World reply' }
                if ($value -eq 255) { break }
                if ($echo -and $rejectWhispers -and $j -eq $excluded.Length - 1) {
                    throw 'Third client received a private spk frame'
                }
                if ($echo -and ($j -ge $excluded.Length - 1 -or $excluded[$j] -ne $value)) { $echo = $false }
                if ($j -lt $expected.Length - 1 -and $expected[$j] -ne $value) { $match = $false }
            }
            if ($j -gt 65536) { throw 'Oversized World reply' }
            if ($echo -and $j -eq $excluded.Length - 1) { throw "Unexpected chat delivery: $forbidden" }
            if ($match -and $j -ge $expected.Length - 1 -and (!$exact -or $j -eq $expected.Length - 1)) { return }
        }
        throw "Missing peer reply: $prefix"
    }
    function Assert-Equipment($rows,$expectedType,$expectedSlot,$vnum=$ring.VNum,$instanceId=$ringId) {
        $matchesRing = @($rows | Where-Object { $_.ItemVNum -eq $vnum })
        if ($matchesRing.Count -ne 1 -or $matchesRing[0].Id -ne $instanceId -or
            $matchesRing[0].Amount -ne 1 -or $matchesRing[0].CharacterId -ne $hero.CharacterId -or
            $matchesRing[0].Type -ne $expectedType -or $matchesRing[0].Slot -ne $expectedSlot) {
            throw "Expected equipment $instanceId in $expectedType slot $expectedSlot, found $($matchesRing.Count)"
        }
    }
    function Assert-Resistance($character,[int]$bonus) {
        $null = $character.GenerateStatChar()
        if ($character.FireResistance -ne ($baseFire + $bonus)) {
            throw "Fire resistance $($character.FireResistance), expected base $baseFire plus $bonus"
        }
    }
    function Assert-Pair($rows,$firstType,$firstSlot) {
        Assert-Equipment $rows $firstType $firstSlot
        Assert-Equipment $rows $bag $alternateSlot $alternate.VNum $alternateId
    }
    function Assert-ShopStack($rows) {
        $stock = @($rows | Where-Object { $_.ItemVNum -eq $supply.VNum })
        if ($stock.Count -ne 1 -or $stock[0].Amount -ne 1 -or $stock[0].Id -ne $purchaseId -or
            $stock[0].CharacterId -ne $hero.CharacterId -or $stock[0].Slot -ne $purchaseSlot -or
            $stock[0].Type -ne $main) { throw 'Unexpected NPC purchase identity or quantity' }
    }
    function Assert-ShopSave {
        Assert-ShopStack ($itemDao.LoadByCharacterId($hero.CharacterId))
        if ($dao.LoadBySlot($account.AccountId,0).Gold -ne 48 -or
            $dao.LoadBySlot($peer.AccountId,0).Gold -ne $peerGold -or
            @($itemDao.LoadByCharacterId($peerId) | Where-Object { $_.ItemVNum -eq $supply.VNum }).Count) {
            throw 'NPC trade changed the wrong wallet or inventory'
        }
    }
    function Assert-Stock($rows,[bool]$withSplit) {
        $items = @($rows | Where-Object { $_.ItemVNum -eq $stockItem.VNum } | Sort-Object Slot)
        if ($items.Count -ne (1 + [int]$withSplit) -or $items[0].Id -ne $stockRow.Id -or
            $items[0].CharacterId -ne $hero.CharacterId -or $items[0].Slot -ne 38 -or
            $items[0].Type -ne $stockRow.Type -or $items[0].Amount -ne 23) { throw 'Stock identity or quantity changed' }
        if ($withSplit -and ($items[1].Id -ne $splitId -or $items[1].Slot -ne 39 -or
            $items[1].CharacterId -ne $hero.CharacterId -or $items[1].Type -ne $stockRow.Type -or
            $items[1].Amount -ne 2)) { throw 'Unexpected stock split' }
    }
    function Assert-SavedPickup {
        $items = [NosGm.DAL.DAOFactory]::ItemInstanceDAO
        $owned = @($items.LoadByCharacterId($hero.CharacterId) | Where-Object { $_.ItemVNum -eq $material.VNum })
        $other = @($items.LoadByCharacterId($peerId) | Where-Object { $_.ItemVNum -eq $material.VNum })
        if ($owned.Count -ne 1 -or $owned[0].Id -ne $pickupId -or $owned[0].Amount -ne $loot.Amount -or
            $owned[0].Slot -ne $pickupSlot -or $owned[0].Type -ne [NosGm.Domain.InventoryType]::Etc -or $other.Count) {
            throw "SQL pickup mismatch owner=$($owned.Count) observer=$($other.Count)"
        }
    }
    foreach ($scenario in 'Inactive','BeforeMap','Observer','OnMap','Witness','Reconnect') {
        $slot = if ($scenario -eq 'Inactive') { 1 } else { 0 }
        $watching = $scenario -eq 'Observer'
        $joining = $scenario -eq 'Witness'
        $owner = if ($joining) { $third } elseif ($watching) { $peer } else { $account }
        $id = $owner.AccountId
        $sid = if ($joining) { 15 } elseif ($watching) { 13 } elseif ($scenario -eq 'Reconnect') { 14 } else { 12 }
        $spawnX = if ($joining) { 12 } elseif ($watching) { 10 } elseif ($scenario -eq 'Reconnect') { 9 } else { 8 }
        $active = $dao.LoadBySlot($id,0)
        if ($active.MapX -ne $spawnX -or $active.MapY -ne 9) { throw "Unexpected SQL spawn for $scenario" }
        $count = if ($null -ne $witness) { 3 } elseif ($null -ne $observer) { 2 } else { 1 }
        $socket = [Net.Sockets.TcpClient]::new()
        $socket.Connect([Net.IPAddress]::Loopback,$port)
        $socket.GetStream().Write([byte[]](1,0x50,(0x59+$sid),14),0,4)
        $timer = [Diagnostics.Stopwatch]::StartNew()
        while ($timer.Elapsed.TotalSeconds -lt 6) {
            if ($sessions.Count -eq $count) {
                $session = $sessions.Values | Where-Object { $_.SessionId -eq $sid } | Select-Object -First 1
                if ($null -ne $session -and $session.SessionId -eq $sid -and $session.GetType().GetField('_waitForPacketsAmount',$flags).GetValue($session) -eq 3) { break }
            }
            Start-Sleep -Milliseconds 20
        }
        if ($timer.Elapsed.TotalSeconds -ge 6 -or $session.IsAuthenticated) { throw 'World handshake failed' }

        $client = $session.GetType().GetField('_client',$flags).GetValue($session)
        $expectedClient = if ($legacy) { 'NosGm.Core.NetworkClient' } else { 'NosGm.Core.Networking.Modern.WorldNetworkClient' }
        if ($client.GetType().FullName -ne $expectedClient) { throw 'Unexpected World transport' }

        $rpc.RegisterAccountLogin($id,$sid,'127.0.0.1')
        if ($rpc.IsLoginPermitted($id,99) -or !$rpc.IsLoginPermitted($id,$sid)) { throw 'Wrong Master session binding' }
        $socket.ReceiveTimeout = 30000
        $stream = $socket.GetStream()
        Send-Frame "1 $($owner.Name)"
        Send-Frame "2 0 0 $secret"
        Assert-Frame 'clist_start 0'
        $gear = if ($joining) { '29013.-1.29015.-1.-1.-1.-1.-1' } else { (@('-1') * 8) -join '.' }
        $dye = if ($joining) { 7 } else { 0 }
        $pets = if ($joining) { '9.29016.' + ((@('-1') * 25) -join '.') } else { (@('-1') * 26) -join '.' }
        Assert-Frame "clist 0 $($active.Name) 0 0 0 0 0 0 $($active.Level) 0 $gear 1  1 1 $pets $dye 0"
        Assert-Frame 'clist_end'
        if (!$session.IsAuthenticated -or
            $session.Account.AccountId -ne $id -or $session.HasSelectedCharacter -or
            ![object]::ReferenceEquals($state.CharacterScreenSessions[$id],$session) -or
            !$rpc.IsAccountSessionRegistered($id,$sid) -or $rpc.IsLoginPermitted($id,$sid)) {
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
                $online.Length -ne $count -or $active.CharacterId -notin @($online | ForEach-Object { $_[0] }) -or
                $session.Character.MapInstanceId -ne $baseMap.MapInstanceId -or
                $session.Character.PositionX -ne $spawnX -or $session.Character.PositionY -ne 9 -or
                $state.CharacterScreenSessions.Count -ne 0) { throw 'Active World selection or spawn location mismatch' }
        }
        if ($scenario -in 'OnMap','Observer','Witness','Reconnect') {
            $last = $session.GetType().GetField('_lastPacketId',$flags)
            $drain = $session.GetType().GetField('_receiveDrainScheduled',$flags)
            function Send-Command([int]$sequence,[string]$command,$sender=$session,$wire=$stream) {
                Send-Frame "$sequence $command" $wire $sender.SessionId
                Wait-Command $sequence $sender
            }
            function Wait-Command([int]$sequence,$sender) {
                $wait = [Diagnostics.Stopwatch]::StartNew()
                while ($wait.Elapsed.TotalSeconds -lt 20 -and $sender.IsConnected) {
                    if ($last.GetValue($sender) -eq $sequence -and $drain.GetValue($sender) -eq 0) { return }
                    Start-Sleep -Milliseconds 15
                }
                throw "World did not finish command $sequence (connected=$($sender.IsConnected))"
            }
            Send-Command 4 'game_start'
            if (![object]::ReferenceEquals($baseMap.GetSessionByCharacterId($active.CharacterId),$session) -or
                ![object]::ReferenceEquals($session.CurrentMapInstance,$baseMap) -or
                $session.Character.GenerateCMap() -ne 'c_map 0 1 0') {
                throw 'Original ChangeMap did not register the SQL character on the selected map'
            }
            # Check the original ChangeMap frames in order on the selecting socket.
            $selectedId = $active.CharacterId
            Wait-Reply $stream "c_info $($active.Name) - -1 -1 - $selectedId "
            $equipment = $session.Character.GenerateEq()
            if ($joining) {
                $parts = $equipment.Split(' ')
                if ($parts[5] -ne '7' -or $parts[7] -ne '29013.-1.29014.-1.-1.-1.-1.-1.29015.-1.-1') {
                    throw "Unexpected equipped slots: $equipment"
                }
            }
            Wait-Reply $stream $equipment -Exact
            Wait-Reply $stream "at $selectedId 1 $spawnX 9 "
            Wait-Reply $stream 'c_map 0 1 0' -Exact
            if ($joining) {
                $seller = $session
                $witness = $socket
                $witnessId = $active.CharacterId
                $appearance = $seller.Character.GenerateIn()
                $fields = $appearance.Split(' ')
                if (!$appearance.StartsWith("in 1 SqlWitness - $witnessId 12 9 ") -or
                    $fields[11] -ne '7' -or $fields[13] -ne '29013.-1.29014.-1.-1.-1.-1.-1.29015.-1.-1') {
                    throw "Unexpected witness appearance: $appearance"
                }
                $visibleGear = ($fields[0..13] -join ' ') + ' '
                Wait-Reply ($observer.GetStream()) $visibleGear
                $team = @($seller.Character.Mates | Where-Object { $_.IsTeamMember })
                if ($team.Count -ne 1 -or $team[0].MateId -ne $petRow.MateId -or
                    $team[0].CharacterId -ne $witnessId -or !$team[0].IsAlive) { throw 'SQL pet admission failed' }
                $pet = $team[0]
                $petId = $pet.MateTransportId
                $petSpawn = $pet.GenerateIn()
                if (!$petSpawn.StartsWith("in 2 29016 $petId ") -or
                    !$petSpawn.Contains(" 3 $witnessId 1 0 9 WitnessPet 2 ")) { throw "Unexpected pet: $petSpawn" }
                Wait-Reply ($observer.GetStream()) "in 2 29016 $petId "
                continue
            }
            if ($watching) {
                $observer = $socket
                $peerSession = $session
                $peerId = $active.CharacterId
                continue
            }
            if ($scenario -eq 'Reconnect') {
                Wait-Reply $stream $visibleGear
            } else {
                Wait-Reply $stream "in 1 SqlPeer - $peerId 10 9 "
            }
            Wait-Reply ($observer.GetStream()) "in 1 SqlHero0 - $($active.CharacterId) $spawnX 9 "
        }
        # DamageHelper applies the login protection window to PvE and PvP.
        if ($scenario -in 'OnMap','Reconnect') {
            $ready = $session.Character.LastPVPRevive.AddSeconds(10.2)
            $delay = ($ready - [DateTime]::Now).TotalMilliseconds
            if ($delay -gt 0) { Start-Sleep -Milliseconds ([int]$delay) }
        }
        if ($scenario -eq 'OnMap') {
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
        if ($scenario -eq 'OnMap') {
            Wait-Reply ($observer.GetStream()) "mv 1 $($active.CharacterId) 9 9 $($player.Speed)"
            # The test process has no global monster worker. Run one original
            # life tick after the TCP handler enqueues the attack.
            $definition = [NosGm.GameObject.NpcMonster]::new()
            $definition.NpcMonsterVNum = 29002
            $definition.Name = 'AdmissionMob'
            $definition.Level = 1
            $definition.MaxHP = 1
            $definition.MaxMP = 10
            $definition.XP = 2
            $definition.JobXP = 1
            foreach ($field in 'BCards','Skills','Drops','Teleporters') {
                $definition.$field = [Activator]::CreateInstance($definition.GetType().GetProperty($field).PropertyType)
            }
            $loot = [NosGm.Data.DropDTO]::new()
            $loot.MonsterVNum = $definition.NpcMonsterVNum
            $loot.ItemVNum = $material.VNum
            $loot.Amount = 2
            $loot.DropChance = 100000
            $definition.Drops.Add($loot)
            $serverType::Npcs.Add($definition)
            $state.MapBossVNums = [Activator]::CreateInstance($serverType.GetProperty('MapBossVNums').PropertyType)
            $mob = [NosGm.GameObject.MapMonster]::new()
            $mob.MonsterVNum = $definition.NpcMonsterVNum
            $mob.MapMonsterId = $baseMap.GetNextMonsterId()
            $mob.MapId = $zone.MapId
            $mob.MapX = 9
            $mob.MapY = 10
            $mob.ShouldRespawn = $true
            $mob.Initialize($baseMap)
            $baseMap.AddMonster($mob)
            $baseMap.Broadcast($mob.GenerateIn())
            $spawn = "in 3 $($mob.MonsterVNum) $($mob.MapMonsterId) 9 10 "
            Wait-Reply $stream $spawn
            Wait-Reply ($observer.GetStream()) $spawn
            # Supply a deterministic hit to the original monster damage path.
            $victim = $peerSession.Character
            $victimHp = $victim.Hp
            $victimMp = $victim.Mp
            $otherHp = $player.Hp
            $mob.TargetHit2($victim.BattleEntity,$null,1,0)
            if ($victim.Hp -ne ($victimHp - 1) -or $victim.Mp -ne $victimMp -or $player.Hp -ne $otherHp) {
                throw 'Monster hit changed unexpected player stats'
            }
            $privateStat = $victim.GenerateStat()
            $monsterStrike = "su 3 $($mob.MapMonsterId) 1 $peerId "
            Wait-Reply ($observer.GetStream()) $privateStat -Exact
            Wait-Reply ($observer.GetStream()) $monsterStrike
            Wait-Reply $stream $monsterStrike -Forbidden $privateStat
            # Manual runs cross the original threshold. Auto-loot keeps the
            # ordinary XP gain case without overriding the production rates.
            $startLevel = $player.Level
            $peerLevel = $peerSession.Character.Level
            if (!$automatic) { $player.LevelXp = [long]$player.XpLoad() - 1 }
            $xpBefore = $player.LevelXp
            $peerXp = $peerSession.Character.LevelXp
            $kills = $baseMap.InstanceBag.MonstersKilled
            $strike = "u_s 0 3 $($mob.MapMonsterId) 9 10"
            Send-Command 8 $strike
            if ($mob.HitQueue.Count -ne 1) { throw "Expected one queued monster hit, got $($mob.HitQueue.Count)" }
            $mob.StartLife()
            if ($mob.IsAlive -or $mob.CurrentHp -ne 0 -or $baseMap.InstanceBag.MonstersKilled -ne ($kills+1)) {
                throw "Monster death mismatch HP=$($mob.CurrentHp) kills=$($baseMap.InstanceBag.MonstersKilled)"
            }
            $earned = $player.LevelXp
            $earnedLevel = $player.Level
            if (($automatic -and $earned -le $xpBefore) -or
                (!$automatic -and $earnedLevel -ne ($startLevel + 1)) -or
                $earned -lt 0 -or $earned -ge $player.XpLoad() -or
                $peerSession.Character.Level -ne $peerLevel -or $peerSession.Character.LevelXp -ne $peerXp) {
                throw "XP attribution mismatch before=$xpBefore after=$earned"
            }
            $mob.StartLife()
            if ($mob.IsAlive -or $baseMap.InstanceBag.MonstersKilled -ne ($kills+1) -or
                $player.Level -ne $earnedLevel -or $player.LevelXp -ne $earned) {
                throw 'Second monster tick repeated death or XP'
            }
            $hit = "su 1 $($player.CharacterId) 3 $($mob.MapMonsterId) $($spell.SkillVNum) "
            Wait-Reply $stream $hit
            Wait-Reply ($observer.GetStream()) $hit
            $waitLoot = [Diagnostics.Stopwatch]::StartNew()
            $peerInventory = $peerSession.Character.Inventory
            if ($automatic) {
                while (!$player.Inventory.CountItem($material.VNum) -and $waitLoot.Elapsed.TotalSeconds -lt 5) {
                    Start-Sleep -Milliseconds 50
                }
                if ($peerInventory.CountItem($material.VNum)) { throw 'Observer received solo loot' }
            } else {
                do {
                    Start-Sleep -Milliseconds 50
                    $drops = @($baseMap.DroppedList.GetAllItems() | Where-Object { $_.ItemVNum -eq $loot.ItemVNum })
                } while (!$drops.Count -and $waitLoot.Elapsed.TotalSeconds -lt 5)
                if ($drops.Count -ne 1 -or $drops[0].Amount -ne $loot.Amount -or $drops[0].OwnerId -ne $player.CharacterId) {
                    throw "Expected one owned monster drop, found $($drops.Count)"
                }
                $drop = $drops[0]
                $notice = "drop $($loot.ItemVNum) $($drop.TransportId) $($drop.PositionX) $($drop.PositionY) $($loot.Amount) 0 $($player.CharacterId)"
                Wait-Reply $stream $notice
                Wait-Reply ($observer.GetStream()) $notice

                # Respect the post-attack pickup delay. Exercise the ownership
                # check with a second authenticated socket inside the reserve window.
                $delay = ($player.LastSkillUse.AddMilliseconds(1100) - [DateTime]::Now).TotalMilliseconds
                if ($delay -gt 0) { Start-Sleep -Milliseconds ([int]$delay) }
                $transport = $drop.TransportId
                if ($drop.CreatedDate.AddSeconds(30) -le [DateTime]::Now -or
                    !$peerSession.Character.IsInRange($drop.PositionX,$drop.PositionY,8)) { throw 'Invalid pickup preconditions' }
                Send-Command 5 "get 1 $peerId $transport" $peerSession ($observer.GetStream())
                if (![object]::ReferenceEquals($baseMap.DroppedList[$transport],$drop) -or
                    $peerInventory.CountItem($material.VNum) -ne 0 -or $player.Inventory.CountItem($material.VNum) -ne 0) {
                    throw 'Reserved drop changed during non-owner pickup'
                }
                $pickup = "get 1 $($player.CharacterId) $transport"
                Send-Command 9 $pickup
                Wait-Reply $stream "$pickup 0"
                Wait-Reply ($observer.GetStream()) "$pickup 0"
            }
            $remaining = @($baseMap.DroppedList.GetAllItems() | Where-Object { $_.ItemVNum -eq $material.VNum })
            $stack = @($player.Inventory.GetAllItems() | Where-Object { $_.ItemVNum -eq $material.VNum })
            if ($remaining.Count -or $stack.Count -ne 1 -or
                $stack[0].Amount -ne $loot.Amount -or $stack[0].CharacterId -ne $player.CharacterId -or
                $stack[0].Id -eq [Guid]::Empty) { throw 'Pickup did not transfer exactly one stack' }
            $pickupId = $stack[0].Id
            $pickupSlot = $stack[0].Slot
            if (!$automatic) {
                # Fresh packet IDs ensure the original get handler sees both retries.
                Send-Command 10 $pickup
                Send-Command 6 "get 1 $peerId $transport" $peerSession ($observer.GetStream())
                if ($player.Inventory.CountItem($material.VNum) -ne $loot.Amount -or
                    $peerInventory.CountItem($material.VNum) -ne 0) { throw 'Repeated pickup changed inventory' }
            }

            # Use the original group and drop types. Only the fixture creates the
            # party. Manual claims use TCP, automatic drops use the map method.
            $party = [NosGm.GameObject.Group]::new()
            $party.GroupType = [NosGm.Domain.GroupType]::Group
            $state.AddGroup($party)
            try {
                if (!$party.JoinGroup($session) -or !$party.JoinGroup($peerSession)) { throw 'Party join failed' }
                $party.SharingMode = [byte][NosGm.Domain.GroupSharingType]::ByOrder
                if ($automatic) {
                    # Exercise the production map delivery path with fixed quantities.
                    # Check both inventories after every drop, including the wrap.
                    function Assert-Delivery([int]$quantity,[bool]$quest,[int]$heroTotal,[int]$peerTotal,[long]$ownerId=$player.CharacterId) {
                        $reward = [NosGm.Data.DropDTO]::new()
                        $reward.ItemVNum = $shared.VNum
                        $reward.Amount = $quantity
                        $baseMap.DropItemByMonster($ownerId,$reward,9,9,$quest)
                        $ground = @($baseMap.DroppedList.GetAllItems() | Where-Object { $_.ItemVNum -eq $shared.VNum })
                        $mine = $player.Inventory.CountItem($shared.VNum)
                        $theirs = $peerInventory.CountItem($shared.VNum)
                        if ($ground.Count -or $mine -ne $heroTotal -or $theirs -ne $peerTotal) {
                            throw "Auto-loot amount=$quantity quest=$quest hero=$mine peer=$theirs ground=$($ground.Count)"
                        }
                    }
                    # A quest drop belongs to the original owner and must not advance the turn.
                    Assert-Delivery 1 $true 1 0
                    Assert-Delivery 2 $false 1 2
                    Assert-Delivery 3 $false 4 2
                    Assert-Delivery 4 $false 4 6
                    $party.SharingMode = [byte][NosGm.Domain.GroupSharingType]::Everyone
                    # The peer owns this drop. ByOrder would have selected the hero next.
                    $heroAmount = 4
                    $peerAmount = 11
                    Assert-Delivery 5 $false $heroAmount $peerAmount $peerId
                } else {
                    $reserved = [NosGm.GameObject.MonsterMapItem]::new(9,9,$shared.VNum,3,$player.CharacterId)
                    $key = $reserved.TransportId
                    $baseMap.DroppedList[$key] = $reserved
                    $claim = "get 1 $peerId $key"
                    Send-Command 7 $claim $peerSession ($observer.GetStream())
                    if (![object]::ReferenceEquals($baseMap.DroppedList[$key],$reserved) -or
                        $peerInventory.CountItem($shared.VNum) -or $player.Inventory.CountItem($shared.VNum)) {
                        throw 'ByOrder lost the assigned drop'
                    }
                    $party.SharingMode = [byte][NosGm.Domain.GroupSharingType]::Everyone
                    Send-Command 8 $claim $peerSession ($observer.GetStream())
                    if ($reserved.CreatedDate.AddSeconds(30) -le [DateTime]::Now -or
                        $baseMap.DroppedList.ContainsKey($key) -or $peerInventory.CountItem($shared.VNum) -ne 3 -or
                        $player.Inventory.CountItem($shared.VNum)) { throw 'Everyone pickup failed during reservation' }
                    Wait-Reply $stream "$claim 0"
                    Wait-Reply ($observer.GetStream()) "$claim 0"

                    $race = [NosGm.GameObject.MonsterMapItem]::new(9,9,$shared.VNum,5,$player.CharacterId)
                    $key = $race.TransportId
                    $floor = $baseMap.DroppedList
                    $floor[$key] = $race
                    # GetPacketHandler locks this collection after sequence validation.
                    # Hold it until both receive loops have accepted their commands.
                    [Threading.Monitor]::Enter($floor)
                    try {
                        Send-Frame "11 get 1 $($player.CharacterId) $key"
                        Send-Frame "9 get 1 $peerId $key" ($observer.GetStream()) $peerSession.SessionId
                        $barrier = [Diagnostics.Stopwatch]::StartNew()
                        while ($last.GetValue($session) -ne 11 -or $last.GetValue($peerSession) -ne 9) {
                            if ($barrier.Elapsed.TotalSeconds -gt 10) { throw 'Pickup requests did not overlap' }
                            Start-Sleep -Milliseconds 10
                        }
                        if (!$drain.GetValue($session) -or !$drain.GetValue($peerSession)) {
                            throw 'A pickup completed before contention'
                        }
                    } finally { [Threading.Monitor]::Exit($floor) }
                    Wait-Command 11 $session
                    Wait-Command 9 $peerSession
                    $heroAmount = $player.Inventory.CountItem($shared.VNum)
                    $peerAmount = $peerInventory.CountItem($shared.VNum)
                    if ($floor.ContainsKey($key) -or $heroAmount -notin 0,5 -or $heroAmount + $peerAmount -ne 8) {
                        throw "Concurrent pickup mismatch hero=$heroAmount peer=$peerAmount"
                    }
                    $winner = if ($heroAmount) { $player.CharacterId } else { $peerId }
                    Wait-Reply $stream "get 1 $winner $key 0"
                    Wait-Reply ($observer.GetStream()) "get 1 $winner $key 0"
                }
            } finally {
                if ($party.IsMemberOfGroup($peerSession)) { $party.LeaveGroup($peerSession) }
                if ($party.IsMemberOfGroup($session)) { $party.LeaveGroup($session) }
                $null = $state.ThreadSafeGroupList.Remove($party.GroupId)
                $party.Dispose()
            }

            # Seed only the bag. World must move the same instance through wear and remove.
            $bag = [NosGm.Domain.InventoryType]::Equipment
            $worn = [NosGm.Domain.InventoryType]::Wear
            $finger = [int16]$ring.EquipmentSlot
            $added = @($player.Inventory.AddNewToInventory($ring.VNum,1,$bag))
            if ($added.Count -ne 1 -or $added[0].Id -eq [Guid]::Empty) { throw 'Ring seed failed' }
            $ringId = $added[0].Id
            $bagSlot = $added[0].Slot
            $second = @($player.Inventory.AddNewToInventory($alternate.VNum,1,$bag))
            if ($second.Count -ne 1 -or $second[0].Id -eq [Guid]::Empty -or $second[0].Id -eq $ringId) {
                throw 'Second ring seed failed'
            }
            $alternateId = $second[0].Id
            $alternateSlot = $second[0].Slot
            Assert-Pair ($player.Inventory.GetAllItems()) $bag $bagSlot
            $null = $player.GenerateStatChar()
            $baseFire = $player.FireResistance
            $wearSequence = if ($automatic) { 9 } else { 12 }
            Send-Command $wearSequence "wear $bagSlot 0"
            Assert-Pair ($player.Inventory.GetAllItems()) $worn $finger
            Assert-Resistance $player 7
            Send-Command ($wearSequence+1) "wear $alternateSlot 0"
            Assert-Equipment ($player.Inventory.GetAllItems()) $bag $alternateSlot
            Assert-Equipment ($player.Inventory.GetAllItems()) $worn $finger $alternate.VNum $alternateId
            Assert-Resistance $player 13
            Send-Command ($wearSequence+2) "wear $alternateSlot 0"
            Assert-Pair ($player.Inventory.GetAllItems()) $worn $finger
            Assert-Resistance $player 7

            # Consume a persisted dose through the normal World use-item handler.
            $main = [NosGm.Domain.InventoryType]::Main
            $drink = "u_i 1 $($player.CharacterId) $([byte]$main) $($dose.Slot)"
            $cap = [int][Math]::Floor($player.MPLoad())
            if ($cap -le 15 -or $player.HPLoad() -le 1) { throw 'Invalid potion fixture stats' }
            $player.Mp = $cap - 15
            $player.Hp = [int][Math]::Floor($player.HPLoad()) - 1
            $hpBefore = $player.Hp
            $peerMp = $peerSession.Character.Mp
            $peerSequence = if ($automatic) { 5 } else { 10 }
            Send-Command $peerSequence $drink $peerSession ($observer.GetStream())
            $held = $player.Inventory.LoadBySlotAndType($dose.Slot,$main)
            if (!$held -or $held.Id -ne $dose.Id -or $held.Amount -ne 1 -or
                $peerSession.Character.Mp -ne $peerMp -or $player.Mp -ne ($cap - 15)) {
                throw 'Other session changed the reserved potion or mana'
            }
            Send-Command ($wearSequence+3) $drink
            if ($player.Mp -ne $cap -or $player.Hp -ne $hpBefore -or
                $player.Inventory.CountItem($potion.VNum) -ne 0) { throw 'Mana cap, HP or potion consumption mismatch' }
            Wait-Reply $stream ($player.GenerateStat())
            $ready = $player.LastDelayRecovery.AddMilliseconds(100)
            $delay = ($ready - [DateTime]::Now).TotalMilliseconds
            if ($delay -gt 0) { Start-Sleep -Milliseconds ([int]$delay) }
            $player.Mp = $cap - 5
            $usedAt = $player.LastPotion
            Send-Command ($wearSequence+4) $drink
            if ($player.Mp -ne ($cap - 5) -or $player.Hp -ne $hpBefore -or
                $player.LastPotion -ne $usedAt -or $player.Inventory.CountItem($potion.VNum) -ne 0) {
                throw 'Spent potion reused after recovery delay'
            }

            # Only the listing and starting funds are fixtures. World handles
            # pricing, distance, ownership and stock changes through TCP.
            $vendorDefinition = [NosGm.GameObject.NpcMonster]::new()
            $vendorDefinition.NpcMonsterVNum = 29012
            $vendorDefinition.Name = 'AdmissionVendor'
            $serverType::Npcs.Add($vendorDefinition)
            $vendor = [NosGm.GameObject.MapNpc]::new()
            $vendor.Npc = $vendorDefinition
            $vendor.NpcVNum = $vendorDefinition.NpcMonsterVNum
            $vendor.IsAlive = $true
            $vendor.Dialog = 1
            $vendor.MapNpcId = 602
            $vendor.MapId = $zone.MapId
            $vendor.MapX = 15
            $vendor.MapY = 9
            $shop = [NosGm.GameObject.Shop]::new()
            $shop.MapNpcId = $vendor.MapNpcId
            $shop.ShopId = 1
            $shop.ShopSkills = [Collections.Generic.List[NosGm.Data.ShopSkillDTO]]::new()
            $shop.ShopItems = [Collections.Generic.List[NosGm.Data.ShopItemDTO]]::new()
            $listing = [NosGm.Data.ShopItemDTO]::new()
            $listing.ShopId = $shop.ShopId
            $listing.ItemVNum = $supply.VNum
            $listing.Slot = 0
            $shop.ShopItems.Add($listing)
            $vendor.Shop = $shop
            $player.Gold = 70
            $peerGold = $peerSession.Character.Gold
            $seq = $wearSequence + 5
            $baseMap.AddNPC($vendor)
            try {
                $vendorIn = $vendor.GenerateIn()
                if (!$vendorIn.StartsWith('in 2 29012 602 15 9 ')) { throw "Invalid NPC spawn: $vendorIn" }
                $baseMap.Broadcast($vendorIn)
                Wait-Reply $stream $vendorIn -Exact
                Wait-Reply ($observer.GetStream()) $vendorIn -Exact
                # The hero is at (9,9). Reject six cells, then allow five.
                Send-Command $seq 'buy 2 602 0 3'
                if ($player.Gold -ne 70 -or $player.Inventory.CountItem($supply.VNum)) {
                    throw 'Out-of-range NPC purchase accepted'
                }
                $baseMap.Broadcast($vendor.GenerateOut())
                Wait-Reply $stream 'out 2 602' -Exact
                Wait-Reply ($observer.GetStream()) 'out 2 602' -Exact
                $vendor.MapX = 14
                $vendorIn = $vendor.GenerateIn()
                if (!$vendorIn.StartsWith('in 2 29012 602 14 9 ')) { throw 'Stale vendor position' }
                $baseMap.Broadcast($vendorIn)
                Wait-Reply $stream $vendorIn -Exact
                Wait-Reply ($observer.GetStream()) $vendorIn -Exact
                foreach ($invalid in 'buy 2 603 0 3','buy 2 602 1 3','buy 2 602 0 0','buy 2 602 0 8') {
                    $seq++
                    Send-Command $seq $invalid
                    if ($player.Gold -ne 70 -or $player.Inventory.CountItem($supply.VNum)) {
                        throw "Rejected purchase changed state: $invalid"
                    }
                }
                $seq++
                Send-Command $seq 'buy 2 602 0 3'
                $bought = @($player.Inventory.GetAllItems() | Where-Object { $_.ItemVNum -eq $supply.VNum })
                if ($player.Gold -ne 40 -or $bought.Count -ne 1 -or $bought[0].Amount -ne 3 -or
                    $bought[0].Id -eq [Guid]::Empty -or $bought[0].Type -ne $main) {
                    throw "NPC purchase failed gold=$($player.Gold) stacks=$($bought.Count)"
                }
                Wait-Reply $stream ($player.GenerateGold())
                $purchaseId = $bought[0].Id
                $purchaseSlot = $bought[0].Slot
                $sell = "sell 1 $($player.CharacterId) $([byte]$main) $purchaseSlot"
                $seq++
                Send-Command $seq "$sell 4"
                if ($player.Gold -ne 40 -or $player.Inventory.CountItem($supply.VNum) -ne 3) {
                    throw 'NPC sale exceeded available quantity'
                }
                foreach ($attempt in 1,2) {
                    $seq++
                    Send-Command $seq "$sell 2"
                    if ($player.Gold -ne 48) { throw "Unexpected sale balance $($player.Gold)" }
                    Assert-ShopStack ($player.Inventory.GetAllItems())
                    if ($attempt -eq 1) { Wait-Reply $stream ($player.GenerateGold()) }
                }
            } finally { $baseMap.RemoveNpc($vendor) }
            $baseMap.Broadcast($vendor.GenerateOut())
            Wait-Reply $stream 'out 2 602' -Exact
            Wait-Reply ($observer.GetStream()) 'out 2 602' -Exact

            $stockTab = [byte]$stockRow.Type
            $peerSequence++
            Send-Command $peerSequence "mvi $stockTab 38 2 39" $peerSession ($observer.GetStream())
            if ($peerInventory.CountItem($stockItem.VNum)) { throw 'Peer moved another character stock' }
            foreach ($move in '38 0 39','38 26 39','38 1 38','38 1 48','39 1 38') {
                $seq++
                Send-Command $seq "mvi $stockTab $move"
                $originalStock = $player.Inventory.LoadBySlotAndType(38,$stockRow.Type)
                if (!$originalStock -or $originalStock.Id -ne $stockRow.Id -or $originalStock.Amount -ne 25 -or
                    $player.Inventory.CountItem($stockItem.VNum) -ne 25) { throw "Invalid stock move accepted: $move" }
            }
            Send-Command ($seq + 1) "mvi $stockTab 38 2 39"
            $splitStock = $player.Inventory.LoadBySlotAndType(39,$stockRow.Type)
            if (!$splitStock -or $splitStock.Id -eq [Guid]::Empty -or $splitStock.Id -eq $stockRow.Id) {
                throw 'Expected a new stock identity'
            }
            $splitId = $splitStock.Id
            Assert-Stock ($player.Inventory.GetAllItems()) $true

            # No background monster worker in this process. Tick after the normal respawn delay.
            $untilRespawn = ($mob.Death.AddSeconds(8.2) - [DateTime]::Now).TotalMilliseconds
            if ($untilRespawn -gt 0) { Start-Sleep -Milliseconds ([int]$untilRespawn) }
            $mob.StartLife()
            if (!$mob.IsAlive -or $mob.CurrentHp -ne $definition.MaxHP -or $mob.CurrentMp -ne $definition.MaxMP -or
                $mob.MapX -ne 9 -or $mob.MapY -ne 10 -or $mob.Target -or $mob.DamageList.Count -or
                $mob.AggroList.Count -or $mob.HitQueue.Count -or $baseMap.InstanceBag.MonstersKilled -ne ($kills+1) -or
                $player.Level -ne $earnedLevel -or $player.LevelXp -ne $earned) {
                throw "World respawn mismatch alive=$($mob.IsAlive) hp=$($mob.CurrentHp) mp=$($mob.CurrentMp)"
            }
            Wait-Reply $stream $spawn
            Wait-Reply ($observer.GetStream()) $spawn
        }
        if ($scenario -eq 'Reconnect') {
            if ($active.Level -ne $earnedLevel -or $session.Character.Level -ne $earnedLevel -or
                $active.LevelXp -ne $earned -or $session.Character.LevelXp -ne $earned) {
                throw 'Monster XP was not preserved in SQL and on reconnect'
            }
            Assert-SavedPickup
            $itemDao = [NosGm.DAL.DAOFactory]::ItemInstanceDAO
            Assert-ShopSave
            Assert-Stock ($itemDao.LoadByCharacterId($hero.CharacterId)) $true
            Assert-Stock ($session.Character.Inventory.GetAllItems()) $true
            Assert-ShopStack ($session.Character.Inventory.GetAllItems())
            if ($session.Character.Gold -ne 48) { throw 'NPC balance changed on reconnect' }
            if ($session.Character.Inventory.CountItem($potion.VNum) -or $itemDao.LoadById($dose.Id)) {
                throw 'Consumed potion returned after reconnect'
            }
            Assert-Pair ($itemDao.LoadByCharacterId($hero.CharacterId)) $worn $finger
            Assert-Pair ($session.Character.Inventory.GetAllItems()) $worn $finger
            Assert-Resistance $session.Character 7
            $restored = $session.Character.Inventory.GetItemInstanceById($pickupId)
            if (!$restored -or $restored.Slot -ne $pickupSlot -or $restored.Amount -ne $loot.Amount -or
                $session.Character.Inventory.CountItem($material.VNum) -ne $loot.Amount) {
                throw 'Reconnected inventory lost or duplicated the drop'
            }
            if ($session.Character.Inventory.CountItem($shared.VNum) -ne $heroAmount) {
                throw 'Party loot changed on reconnect'
            }
            $caster = $session.Character
            $target = $peerSession.Character
            $skill = $caster.GetSkill($spell.SkillVNum)
            if (!$skill -or !$skill.CanBeUsed() -or $target.GetSkill($spell.SkillVNum)) {
                throw 'Unexpected SQL skill ownership or cooldown'
            }
            $mana = $caster.Mp
            $targetMana = $target.Mp
            $hp = $target.Hp
            $used = $skill.LastUse
            $attack = "u_s 0 1 $peerId 2 3"
            $baseMap.IsPVP = $false
            Send-Command 5 $attack
            if ($caster.Mp -ne $mana -or $target.Hp -ne $hp -or $skill.LastUse -ne $used) { throw 'Non-PvP attack accepted' }
            $baseMap.IsPVP = $true
            try {
                if (!$caster.BattleEntity.CanAttackEntity($target.BattleEntity,$false,$null)) { throw 'PvP target unavailable' }
                Send-Command 6 $attack
                $after = $target.Hp
                if ($after -le 0 -or $after -ge $hp -or $skill.LastUse -le $used -or $skill.CanBeUsed()) {
                    throw "Expected nonlethal skill damage and cooldown. HP $hp to $after, MP $($caster.Mp), cast=$($skill.LastUse -gt $used)"
                }
                if ($caster.Mp -ne ($mana - $spell.MpCost) -or $target.Mp -ne $targetMana) {
                    throw "Unexpected skill MP cost before=$mana after=$($caster.Mp) cost=$($spell.MpCost)"
                }
                $cast = $skill.LastUse
                Send-Command 7 $attack
                if ($caster.Mp -ne ($mana - $spell.MpCost) -or $target.Hp -ne $after -or $skill.LastUse -ne $cast) { throw 'Cooldown allowed a repeated hit' }
                if ($caster.PositionX -ne 9 -or $caster.PositionY -ne 9 -or $caster.MapX -ne 9 -or $caster.MapY -ne 9) {
                    throw 'Targeting coordinates moved the caster'
                }
                $reply = "su 1 $($caster.CharacterId) 1 $peerId $($spell.SkillVNum) "
                Wait-Reply $stream $reply
                Wait-Reply ($observer.GetStream()) $reply
            } finally { $baseMap.IsPVP = $false }
            foreach ($seq in 8,9) {
                Send-Command $seq "remove $finger 0"
                Assert-Pair ($caster.Inventory.GetAllItems()) $bag $bagSlot
                Assert-Resistance $caster 0
            }

            # The original mvi handler locks this inventory. Hold it while a TCP
            # request to move both units enters dispatch, then split one unit
            # reentrantly through the same handler. The queued request is stale.
            $inventory = $caster.Inventory
            $etc = [NosGm.Domain.InventoryType]::Etc
            $tab = [byte]$etc
            if ($inventory.LoadBySlotAndType(40,$etc) -or $inventory.LoadBySlotAndType(41,$etc)) {
                throw 'Expected empty move destinations'
            }
            $split = [NosGm.Packets.Packets.ClientPackets.MviPacket]::new()
            $split.InventoryType = $etc
            $split.Slot = $pickupSlot
            $split.Amount = 1
            $split.DestinationSlot = 40
            $moveHandler = [NosGm.Handler.PacketHandler.Inventory.MviPacketHandler]::new($session)
            [Threading.Monitor]::Enter($inventory)
            try {
                Send-Frame "10 mvi $tab $pickupSlot 2 41"
                $barrier = [Diagnostics.Stopwatch]::StartNew()
                while ($last.GetValue($session) -ne 10) {
                    if ($barrier.Elapsed.TotalSeconds -gt 10) { throw 'TCP move never arrived' }
                    Start-Sleep -Milliseconds 10
                }
                $moveHandler.MoveItem($split)
                if (!$drain.GetValue($session)) { throw 'TCP move did not overlap split' }
            } finally { [Threading.Monitor]::Exit($inventory) }
            Wait-Command 10 $session
            $original = $inventory.LoadBySlotAndType($pickupSlot,$etc)
            $fragment = $inventory.LoadBySlotAndType(40,$etc)
            if (!$original -or !$fragment -or $original.Id -ne $pickupId -or $fragment.Id -eq $pickupId -or
                $fragment.Id -eq [Guid]::Empty -or $original.Amount -ne 1 -or $fragment.Amount -ne 1 -or
                $fragment.ItemVNum -ne $material.VNum -or $inventory.LoadBySlotAndType(41,$etc) -or
                $inventory.CountItem($material.VNum) -ne 2) { throw 'Competing moves changed the split' }
            Send-Command 11 "mvi $tab 40 1 $pickupSlot"
            $merged = $inventory.LoadBySlotAndType($pickupSlot,$etc)
            if (!$merged -or $merged.Id -ne $pickupId -or $merged.Amount -ne 2 -or
                $inventory.LoadBySlotAndType(40,$etc) -or $inventory.CountItem($material.VNum) -ne 2) {
                throw 'TCP stack merge did not restore original inventory'
            }

            # Measure main-hand attack after PvP to keep its damage fixture unchanged.
            $weapons = @($inventory.AddNewToInventory($weapon.VNum,1,$bag))
            if ($weapons.Count -ne 1 -or $weapons[0].Id -eq [Guid]::Empty) { throw 'Weapon seed failed' }
            $weaponId = $weapons[0].Id
            $weaponSlot = $weapons[0].Slot
            $hand = [int16]$weapon.EquipmentSlot
            $null = $caster.GenerateStatChar()
            $minBefore = $caster.MinHit
            $maxBefore = $caster.MaxHit
            Send-Command 12 "wear $weaponSlot 0"
            Assert-Equipment ($inventory.GetAllItems()) $worn $hand $weapon.VNum $weaponId
            $null = $caster.GenerateStatChar()
            if ($caster.MinHit -ne ($minBefore + 11) -or $caster.MaxHit -ne ($maxBefore + 17)) {
                throw "Unexpected main-hand attack range $($caster.MinHit) to $($caster.MaxHit)"
            }
            Send-Command 13 "remove $hand 0"
            Assert-Equipment ($inventory.GetAllItems()) $bag $weaponSlot $weapon.VNum $weaponId
            $null = $caster.GenerateStatChar()
            if ($caster.MinHit -ne $minBefore -or $caster.MaxHit -ne $maxBefore) {
                throw 'Attack range did not return to baseline'
            }

            # Use the other client's reply and then departure as ordered read boundaries.
            $heroLine = "say 1 $($active.CharacterId) 0 back on map"
            $peerLine = "say 1 $peerId 0 welcome back"
            # Separate the sender using existing instance registries, not a portal.
            $away = $state.ArenaInstance
            $heroId = $active.CharacterId
            $hiddenLine = "say 1 $heroId 0 other instance"
            $baseMap.UnregisterSession([long]$heroId)
            try {
                $session.CurrentMapInstance = $away
                $away.RegisterSession($session)
                if ($null -ne $baseMap.GetSessionByCharacterId($heroId) -or
                    $away.GetSessionByCharacterId($heroId) -ne $session -or
                    $baseMap.GetSessionByCharacterId($peerId) -ne $peerSession -or
                    $null -ne $away.GetSessionByCharacterId($peerId)) { throw 'Chat isolation setup failed' }
                Send-Command 14 'say other instance'
                if ($caster.SayRequests -ne 1 -or $target.SayRequests -ne 0) { throw 'Unexpected isolated say counters' }
            } finally {
                $away.UnregisterSession([long]$heroId)
                $session.CurrentMapInstance = $baseMap
                $baseMap.RegisterSession($session)
            }
            Send-Command 15 'say back on map'
            Wait-Reply ($observer.GetStream()) $heroLine -Forbidden $hiddenLine -Exact
            Send-Command ($peerSequence + 1) 'say welcome back' $peerSession ($observer.GetStream())
            Wait-Reply $stream $peerLine -Forbidden $heroLine -Exact
            if ($caster.SayRequests -ne 2 -or $target.SayRequests -ne 1) { throw 'Unexpected per-player say counters' }
            $clock = [Diagnostics.Stopwatch]::StartNew()
            while (($caster.SayRequests -or $target.SayRequests) -and $clock.Elapsed.TotalSeconds -lt 10) {
                Start-Sleep -Milliseconds 100
            }
            if ($caster.SayRequests -or $target.SayRequests) { throw 'World say counters did not reset' }

            # After reconnect all three clients must observe each authoritative step.
            $serverSpeed = $caster.Speed
            if ($serverSpeed -eq 99) { throw 'Expected a distinct client speed' }
            for ($step = 0; $step -lt 32; $step++) {
                $y = 13 - [Math]::Abs(($step % 8) + 1 - 4)
                Send-Command (16 + $step) "walk 9 $y 0 99"
                if ($caster.PositionX -ne 9 -or $caster.PositionY -ne $y -or
                    $caster.MapX -ne 9 -or $caster.MapY -ne $y -or $caster.Speed -ne $serverSpeed) {
                    throw "Unexpected World position or speed at step $step"
                }
                $move = "mv 1 $heroId 9 $y $serverSpeed"
                Wait-Reply $stream $move -Exact
                Wait-Reply ($observer.GetStream()) $move -Forbidden $peerLine -Exact
                Wait-Reply ($witness.GetStream()) $move -Exact
            }
            # Bracket private traffic with original World-wide notices.
            $noticeStart = 'info before whispers'
            $state.Broadcast($noticeStart)
            Wait-Reply $stream $noticeStart -Exact
            Wait-Reply ($observer.GetStream()) $noticeStart -Forbidden $peerLine -Exact
            Wait-Reply ($witness.GetStream()) $noticeStart -Exact

            # A sender copy precedes recipient lookup. It cannot prove delivery.
            $offlineInfo = [NosGm.GameObject.Helpers.UserInterfaceHelper]::GenerateInfo(
                [NosGm.Core.Language]::Instance.GetMessageFromKey('USER_NOT_CONNECTED'))
            Send-Command 48 '/AbsentHero not for peer'
            $missingCopy = "spk 1 $heroId 5 SqlHero0 not for peer"
            Wait-Reply $stream $missingCopy -Exact
            Wait-Reply $stream $offlineInfo -Exact
            Send-Command 49 '/SqlPeer private hello'
            $whisper = "spk 1 $heroId 5 SqlHero0 private hello"
            Wait-Reply $stream $whisper -Exact
            Wait-Reply ($observer.GetStream()) $whisper -Forbidden $missingCopy -Exact
            Send-Command ($peerSequence + 2) '/SqlHero0 private reply' $peerSession ($observer.GetStream())
            $answer = "spk 1 $peerId 5 SqlPeer private reply"
            Wait-Reply ($observer.GetStream()) $answer -Exact
            Wait-Reply $stream $answer -Exact

            # Exercise the original slot deletion directly, then replay a move from the empty slot.
            $caster.DeleteItem($stockRow.Type,39)
            Assert-Stock ($inventory.GetAllItems()) $false
            Send-Command 50 "mvi $stockTab 39 2 38"
            Assert-Stock ($inventory.GetAllItems()) $false

            # Respect the original twenty-second combat restriction.
            foreach ($participant in $caster,$target,$seller.Character) {
                foreach ($stamp in $participant.LastSkillUse,$participant.LastDefence) {
                    $delay = ($stamp.AddSeconds(20.2) - [DateTime]::Now).TotalMilliseconds
                    if ($delay -gt 0) { Start-Sleep -Milliseconds ([int]$delay) }
                }
            }
            $sellerWire = $witness.GetStream()
            function Open-Offer($buyer,$buyerWire,[int]$startSeller,[int]$startBuyer) {
                $buyerId = $buyer.Character.CharacterId
                Send-Command $startSeller "req_exc 1 $buyerId" $seller $sellerWire
                Send-Command $startBuyer "req_exc 2 $witnessId" $buyer $buyerWire
                $deal = $seller.Character.ExchangeInfo
                if (!$deal -or $deal.OperationId -eq [Guid]::Empty -or !$buyer.Character.ExchangeInfo -or
                    $deal.OperationId -ne $buyer.Character.ExchangeInfo.OperationId) { throw 'Exchange handshake failed' }
                Send-Command ($startSeller + 1) 'exc_list 0 0 1 6 1' $seller $sellerWire
                Send-Command ($startBuyer + 1) 'exc_list 30 0' $buyer $buyerWire
                if (!$deal.Validated -or !$buyer.Character.ExchangeInfo.Validated -or
                    $deal.ExchangeList.Count -ne 1 -or $buyer.Character.ExchangeInfo.Gold -ne 30) { throw 'Exchange offer failed' }
                Send-Command ($startSeller + 2) "req_exc 3 $buyerId" $seller $sellerWire
                if (!$deal.Confirmed -or $buyer.Character.ExchangeInfo.Confirmed -or
                    $seller.Character.Inventory.CountItem($goods.VNum) -ne 1 -or $seller.Character.Gold -ne 100) {
                    throw 'Exchange changed before bilateral confirmation'
                }
                return $deal.OperationId
            }
            $abandoned = Open-Offer $session $stream 5 51
        }
        $socket.Dispose()
        if ($count -ge 2) {
            $excludedLine = if ($scenario -eq 'Reconnect') { $peerLine } else { '' }
            Wait-Reply ($observer.GetStream()) "out 1 $($active.CharacterId)" -Forbidden $excludedLine
            if (!$peerSession.IsConnected -or $peerSession.Character.PositionX -ne 10) { throw 'Observer state changed' }
        }
        $timer.Restart()
        while ($timer.Elapsed.TotalSeconds -lt 15) {
            if ($sessions.Count -eq ($count-1) -and $state.CharacterScreenSessions.Count -eq 0 -and
                $null -eq $baseMap.GetSessionByCharacterId($active.CharacterId) -and
                $null -eq $state.GetSessionByCharacterId($active.CharacterId) -and !$rpc.IsAccountSessionRegistered($id,$sid)) { break }
            Start-Sleep -Milliseconds 100
        }
        if ($timer.Elapsed.TotalSeconds -ge 15) {
            $inWorld = $null -ne $state.GetSessionByCharacterId($active.CharacterId)
            $inMaster = $rpc.IsAccountSessionRegistered($id,$sid)
            throw "Retained $scenario TCP=$($sessions.Count) screens=$($state.CharacterScreenSessions.Count) world=$inWorld master=$inMaster"
        }
    }
    # The SQL row still exists, but the recipient has left World and Master.
    Send-Command ($peerSequence + 3) '/SqlHero0 offline now' $peerSession ($observer.GetStream())
    Wait-Reply ($observer.GetStream()) "spk 1 $peerId 5 SqlPeer offline now" -Exact
    Wait-Reply ($observer.GetStream()) $offlineInfo -Exact
    $noticeEnd = 'info after whispers'
    $state.Broadcast($noticeEnd)
    Wait-Reply ($witness.GetStream()) $noticeEnd -RejectWhispers -Exact
    Wait-Reply ($observer.GetStream()) $noticeEnd -Exact
    if ($seller.Character.ExchangeInfo) { throw 'Exchange survived buyer disconnect' }
    Send-Command 8 "req_exc 3 $heroId" $seller $sellerWire
    $buyerWire = $observer.GetStream()
    $operation = Open-Offer $peerSession $buyerWire 9 ($peerSequence + 4)
    if ($operation -eq $abandoned) { throw 'Exchange operation was reused' }
    Send-Command ($peerSequence + 6) "req_exc 3 $witnessId" $peerSession $buyerWire
    if ($seller.Character.ExchangeInfo -or $peerSession.Character.ExchangeInfo -or
        $seller.Character.Gold -ne 130 -or $peerSession.Character.Gold -ne 70 -or
        $seller.Character.Inventory.CountItem($goods.VNum) -ne 0 -or
        $peerSession.Character.Inventory.CountItem($goods.VNum) -ne 1) { throw 'Exchange commit failed' }
    Wait-Reply $sellerWire 'exc_close 1' -Exact
    Wait-Reply $buyerWire 'exc_close 1' -Exact
    Send-Command ($peerSequence + 7) "req_exc 3 $witnessId" $peerSession $buyerWire
    function Assert-TradeSave {
        $audit = [NosGm.DAL.EF.NosGmContext]::new()
        try {
            $db = $audit.Database.Connection
            $db.Open()
            $query = $db.CreateCommand()
            $query.CommandText = 'SELECT OperationId, FirstCharacterId, SecondCharacterId,
                FirstGoldBefore, FirstGoldAfter, SecondGoldBefore, SecondGoldAfter FROM dbo.TradeOperation'
            $reader = $query.ExecuteReader()
            if (!$reader.Read() -or $reader.GetGuid(0) -ne $operation -or
                $reader.GetInt64(1) -ne $peerId -or $reader.GetInt64(2) -ne $witnessId -or
                $reader.GetInt64(3) -ne 100 -or $reader.GetInt64(4) -ne 70 -or
                $reader.GetInt64(5) -ne 100 -or $reader.GetInt64(6) -ne 130 -or $reader.Read()) { throw 'Expected one committed exchange' }
            $reader.Close()
        } finally { $audit.Dispose() }
        $units = @(foreach ($ownerId in $witnessId,$peerId,$heroId) {
            $itemDao.LoadByCharacterId($ownerId) | Where-Object { $_.ItemVNum -eq $goods.VNum }
        })
        if ($units.Count -ne 1 -or $units[0].Id -ne $unit.Id -or $units[0].CharacterId -ne $peerId -or
            $units[0].Amount -ne 1 -or $dao.LoadBySlot($third.AccountId,0).Gold -ne 130 -or
            $dao.LoadBySlot($peer.AccountId,0).Gold -ne 70) { throw 'Exchange SQL conservation failed' }
    }
    Assert-TradeSave
    $peerGold = 70
    # The trade is complete. Both sockets are still live on the same map.
    $petX = $pet.PositionX
    $petY = $pet.PositionY
    $destination = if ($petX -eq 13 -and $petY -eq 9) { 11 } else { 13 }
    $order = "ptctl 1 $petId $destination 9"
    Send-Command ($peerSequence + 8) $order $peerSession $buyerWire
    Send-Command 12 "ptctl 1 $petId 7 9" $seller $sellerWire
    if ($pet.PositionX -ne $petX -or $pet.PositionY -ne $petY) { throw 'Foreign or blocked pet move accepted' }
    Send-Command 13 $order $seller $sellerWire
    if ($pet.PositionX -ne $destination -or $pet.PositionY -ne 9 -or
        $pet.MapX -ne $destination -or $pet.MapY -ne 9) { throw 'Owner pet move failed' }
    $petMove = "mv 2 $petId $destination 9 10"
    Wait-Reply $sellerWire $petMove -Exact
    Wait-Reply $buyerWire $petMove -Exact
    $witness.Dispose()
    Wait-Reply $buyerWire "out 2 $petId" -Forbidden "out 1 $witnessId" -Exact
    Wait-Reply $buyerWire "out 1 $witnessId"
    $observer.Dispose()
    $timer.Restart()
    while (!$sessions.IsEmpty -or $null -ne $baseMap.GetSessionByCharacterId($witnessId) -or
        $null -ne $state.GetSessionByCharacterId($witnessId) -or $rpc.IsAccountSessionRegistered($third.AccountId,15) -or
        $null -ne $baseMap.GetSessionByCharacterId($peerId) -or
        $null -ne $state.GetSessionByCharacterId($peerId) -or $rpc.IsAccountSessionRegistered($peer.AccountId,13)) {
        if ($timer.Elapsed.TotalSeconds -gt 15) { throw 'Observer or witness teardown failed' }
        Start-Sleep -Milliseconds 100
    }
    foreach ($position in @(@($account.AccountId,9),@($peer.AccountId,10),@($third.AccountId,12))) {
        $savedPosition = $dao.LoadBySlot($position[0],0)
        if ($savedPosition.MapX -ne $position[1] -or $savedPosition.MapY -ne 9) {
            throw "Unexpected final SQL position for account $($position[0])"
        }
    }
    Assert-TradeSave
    $savedPets = @([NosGm.DAL.DAOFactory]::MateDAO.LoadByCharacterId($witnessId))
    if ($savedPets.Count -ne 1 -or $savedPets[0].MateId -ne $petRow.MateId -or
        !$savedPets[0].IsTeamMember -or $savedPets[0].Skin -ne 9 -or
        $savedPets[0].NpcMonsterVNum -ne 29016) { throw 'Pet identity changed after logout' }
    $savedWear = $itemDao.LoadByCharacterId($witnessId)
    foreach ($wearRow in $outfit.Values) {
        $matchesWear = @($savedWear | Where-Object { $_.ItemVNum -eq $wearRow.ItemVNum })
        if ($matchesWear.Count -ne 1 -or $matchesWear[0].Id -ne $wearRow.Id -or
            $matchesWear[0].Slot -ne $wearRow.Slot -or $matchesWear[0].Type -ne $wearRow.Type -or
            $matchesWear[0].Design -ne $wearRow.Design) { throw 'Worn identity or design changed after logout' }
    }
    Assert-Stock ($itemDao.LoadByCharacterId($hero.CharacterId)) $false
    if ($itemDao.LoadById($splitId) -or
        @($itemDao.LoadByCharacterId($peerId) | Where-Object { $_.ItemVNum -eq $stockItem.VNum }).Count) {
        throw 'Deleted fragment persisted or stock changed ownership'
    }
    Assert-SavedPickup
    Assert-ShopSave
    Assert-Pair ($itemDao.LoadByCharacterId($hero.CharacterId)) $bag $bagSlot
    Assert-Equipment ($itemDao.LoadByCharacterId($hero.CharacterId)) $bag $weaponSlot $weapon.VNum $weaponId
    if (@($itemDao.LoadByCharacterId($peerId) | Where-Object { $_.ItemVNum -in $ring.VNum,$alternate.VNum,$weapon.VNum }).Count) {
        throw 'Observer received a copy of equipment'
    }
    foreach ($characterId in $hero.CharacterId,$peerId) {
        if (@($itemDao.LoadByCharacterId($characterId) | Where-Object { $_.ItemVNum -eq $potion.VNum }).Count) {
            throw 'Consumed potion persisted after logout'
        }
        $expectedAmount = if ($characterId -eq $peerId) { $peerAmount } else { $heroAmount }
        $savedStacks = @([NosGm.DAL.DAOFactory]::ItemInstanceDAO.LoadByCharacterId($characterId) |
            Where-Object { $_.ItemVNum -eq $shared.VNum })
        if ($savedStacks.Count -ne [int]($expectedAmount -gt 0) -or
            ($expectedAmount -and $savedStacks[0].Amount -ne $expectedAmount)) { throw 'Party loot SQL mismatch' }
    }
    'WORLD_MASTER_ADMISSION_OK' 
} finally {
    if ($null -ne $witness) { $witness.Dispose() }
    if ($null -ne $observer) { $observer.Dispose() }
    if ($null -ne $socket) { $socket.Dispose() }
    if ($null -ne $manager) { $manager.StopServer() }
    if ($null -ne $whisperHandler) { $rpc.remove_MessageSentToCharacter($whisperHandler) }
    $server.Stop()
}
