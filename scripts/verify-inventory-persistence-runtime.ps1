param([string]$WorldDirectory = "bin/Release/World")
$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

# Fresh process, compiled production assemblies, synthetic objects only.
# No World startup, real accounts, database configuration or SQL connection.
$world = (Resolve-Path -LiteralPath $WorldDirectory).Path
foreach ($name in @("NosGm.Domain.dll", "NosGm.Data.dll", "NosGm.Core.dll", "NosGm.GameObject.dll",
                    "NosGm.DAL.EF.dll", "NosGm.Mapper.dll", "NosGm.DAL.DAO.dll", "NosGm.Extension.dll")) {
    $path = Join-Path $world $name
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing production assembly: $path" }
    [void][Reflection.Assembly]::LoadFrom($path)
}

Add-Type -TypeDefinition @'
using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
public static class NosGMInventoryConcurrencyProbe
{
    public static int Accepted(object inventory, MethodInfo add, object[] items, object type, short slot)
    {
        int accepted = 0;
        Parallel.For(0, items.Length, i =>
        {
            if (add.Invoke(inventory, new object[] { items[i], type, slot }) != null)
                Interlocked.Increment(ref accepted);
        });
        return accepted;
    }
}
'@

function Assert-Equal($expected, $actual, [string]$name) {
    if ($expected -ne $actual) { throw "$name failed: expected '$expected', got '$actual'" }
    Write-Host "[PASS] $name"
}
function New-Owner([long]$id) {
    $c = [NosGm.GameObject.Character]::new()
    $c.CharacterId = $id
    $c.Inventory = [NosGm.GameObject.Inventory]::new($c)
    $c.Gold = 1000
    $c.GoldBank = 2000
    return $c
}
function New-TestItem([long]$owner, [System.Int16]$slot, [System.Int16]$amount, [System.Int16]$vnum = 30000) {
    $dto = [NosGm.Data.ItemDTO]::new()
    $dto.VNum = $vnum
    $dto.Type = [NosGm.Domain.InventoryType]::Main
    $dto.ItemType = [NosGm.Domain.ItemType]::Main
    $dto.IsTradable = $true
    $template = [NosGm.GameObject.NoFunctionItem]::new($dto)
    $item = [NosGm.GameObject.ItemInstance]::new()
    $item.ItemVNum = $vnum
    $item.CharacterId = $owner
    $item.Slot = $slot
    $item.Type = [NosGm.Domain.InventoryType]::Main
    $item.Amount = $amount
    $field = $item.GetType().GetField("_item", [Reflection.BindingFlags]"Instance,NonPublic")
    if ($null -eq $field) { throw "Item template field not found" }
    $field.SetValue($item, $template)
    return $item
}
function Get-Plan($source, $target, $offer, $otherOffer, [bool]$expected) {
    $argsForPlan = [object[]]@($source, $target, $offer, $otherOffer, [long]2000000000, $null)
    $ok = [bool]$planner.Invoke($null, $argsForPlan)
    Assert-Equal $expected $ok "trade plan accepted=$expected"
    if ($ok) {
        if ($null -eq $argsForPlan[5]) { throw "Accepted trade has no plan" }
        return $argsForPlan[5]
    }
    Assert-Equal $true ($null -eq $argsForPlan[5]) "rejected trade has no plan"
}

$main = [NosGm.Domain.InventoryType]::Main
$etc = [NosGm.Domain.InventoryType]::Etc
$planner = [NosGm.Extension.Extension.Packet.InvExt].GetMethod("TryBuildPlan", [Reflection.BindingFlags]"Static,NonPublic")
if ($null -eq $planner) { throw "Production trade planner not found" }
$a = New-Owner 90001
$b = New-Owner 90002
$c = New-Owner 90003
try {
    $item = New-TestItem $a.CharacterId 0 100
    $id = $item.Id
    Assert-Equal $true ($null -ne $a.Inventory.AddToInventoryWithSlotAndType($item, $main, 0)) "first insert"
    Assert-Equal $true ($null -eq $a.Inventory.AddToInventoryWithSlotAndType($item, $etc, 7)) "same live object rejected"
    Assert-Equal 0 $item.Slot "rejected alias leaves slot unchanged"
    Assert-Equal $main $item.Type "rejected alias leaves type unchanged"
    $duplicate = $item.DeepCopy()
    Assert-Equal $true ($null -eq $a.Inventory.AddToInventoryWithSlotAndType($duplicate, $main, 1)) "duplicate UUID rejected"
    $occupied = New-TestItem $a.CharacterId 0 20
    Assert-Equal $true ($null -eq $a.Inventory.AddToInventoryWithSlotAndType($occupied, $main, 0)) "occupied slot rejected"
    Assert-Equal 1 $a.Inventory.Count "one identity after duplicate attempts"
    $src = $null; $dst = $null
    $a.Inventory.MoveItem($main, $main, 0, 40, 1, [ref]$src, [ref]$dst)
    Assert-Equal 60 $src.Amount "split source"
    Assert-Equal 40 $dst.Amount "split destination"
    Assert-Equal $true ($src.Id -ne $dst.Id) "split uses new UUID"
    Assert-Equal 100 ($a.Inventory.CountItem(30000)) "split conserves quantity"
    $a.Inventory.MoveItem($main, $main, 1, 10, 0, [ref]$src, [ref]$dst)
    Assert-Equal 30 $src.Amount "partial stack source"
    Assert-Equal 70 $dst.Amount "partial stack destination"
    Assert-Equal 100 ($a.Inventory.CountItem(30000)) "merge conserves quantity"
    $a.Inventory.MoveItem($main, $main, 1, 30, 2, [ref]$src, [ref]$dst)
    Assert-Equal $true ($null -eq $src) "full move clears source slot"
    Assert-Equal 30 $dst.Amount "full move preserves quantity"
    Assert-Equal 100 ($a.Inventory.CountItem(30000)) "full move conserves quantity"
    Assert-Equal $id ($a.Inventory.LoadBySlotAndType(0, $main).Id) "original UUID stable"
    $candidates = @()
    for ($i=0; $i -lt 64; $i++) { $candidates += (New-TestItem $c.CharacterId 0 1) }
    $add = $c.Inventory.GetType().GetMethod("AddToInventoryWithSlotAndType")
    Assert-Equal 1 ([NosGMInventoryConcurrencyProbe]::Accepted($c.Inventory, $add, [object[]]$candidates, $main, [System.Int16]0)) "64 concurrent inserts into same slot"
    Assert-Equal 1 $c.Inventory.Count "one concurrent winner"
    Assert-Equal 1 ($c.Inventory.CountItem(30000)) "no concurrent duplication"

    $stack = New-TestItem $b.CharacterId 0 9990
    [void]$b.Inventory.AddToInventoryWithSlotAndType($stack, $main, 0)
    $offer = [NosGm.GameObject.ExchangeInfo]::new()
    $other = [NosGm.GameObject.ExchangeInfo]::new()
    $offer.OperationId = [guid]"00000000-0000-0000-0000-000000000011"
    $other.OperationId = $offer.OperationId
    $offer.Gold = 200; $other.Gold = 50
    $offer.GoldBank = 100; $other.GoldBank = 20
    $chunk = $item.DeepCopy()
    $chunk.Amount = 20
    $offer.ExchangeList.Add($chunk)
    $plan = Get-Plan $a $b $offer $other $true
    Assert-Equal 850 $plan.Commit.FirstGoldAfter "first wallet"
    Assert-Equal 1150 $plan.Commit.SecondGoldAfter "second wallet"
    Assert-Equal 1920 $plan.Commit.FirstGoldBankAfter "first bank"
    Assert-Equal 2080 $plan.Commit.SecondGoldBankAfter "second bank"
    Assert-Equal 2000 ($plan.Commit.FirstGoldAfter + $plan.Commit.SecondGoldAfter) "gold conservation"
    Assert-Equal 4000 ($plan.Commit.FirstGoldBankAfter + $plan.Commit.SecondGoldBankAfter) "bank conservation"
    Assert-Equal 9999 (($plan.TargetAfter | Where-Object { $_.Id -eq $stack.Id }).Amount) "trade stack cap"
    $newStack = @($plan.TargetAfter | Where-Object { $_.Id -ne $stack.Id })
    Assert-Equal 1 $newStack.Count "one overflow stack"
    Assert-Equal 11 $newStack[0].Amount "overflow quantity"
    Assert-Equal $b.CharacterId $newStack[0].CharacterId "new stack owner"
    Assert-Equal $true ($newStack[0].Id -ne $item.Id) "new stack has distinct UUID"
    Assert-Equal 100 ($a.Inventory.CountItem(30000)) "plan does not mutate source"
    Assert-Equal 9990 ($b.Inventory.CountItem(30000)) "plan does not mutate target"
    Assert-Equal 1000 $a.Gold "plan leaves live wallet unchanged"
    $offer.ExchangeList.Add($chunk.DeepCopy())
    [void](Get-Plan $a $b $offer $other $false)
    $offer.ExchangeList.RemoveAt(1)
    $chunk.Amount = 71
    [void](Get-Plan $a $b $offer $other $false)
    $chunk.Amount = 20
    $chunk.Slot = 9
    [void](Get-Plan $a $b $offer $other $false)
    $chunk.Slot = 0
    $item.BoundCharacterId = $a.CharacterId
    [void](Get-Plan $a $b $offer $other $false)
    $item.BoundCharacterId = $null
    $offer.Gold = -1
    [void](Get-Plan $a $b $offer $other $false)
    $offer.Gold = 1001
    [void](Get-Plan $a $b $offer $other $false)
    $offer.Gold = 200
    $b.Gold = 2000000000
    [void](Get-Plan $a $b $offer $other $false)
    $b.Gold = 1000
    $offer.GoldBank = 2001
    [void](Get-Plan $a $b $offer $other $false)
    $offer.GoldBank = 100
    $b.GoldBank = 2000000000
    [void](Get-Plan $a $b $offer $other $false)
    $b.GoldBank = 2000
    # Fill every remaining Main slot with unrelated items. The planner will
    # merge nine into the cloned stack, then fail for lack of an overflow slot.
    for ($i=1; $i -lt $b.Inventory.BackpackSize(); $i++) {
        [void]$b.Inventory.AddToInventoryWithSlotAndType((New-TestItem $b.CharacterId $i 1 30001), $main, $i)
    }
    [void](Get-Plan $a $b $offer $other $false)
    Assert-Equal 100 ($a.Inventory.CountItem(30000)) "failed plan preserves source quantity"
    Assert-Equal 9990 ($b.Inventory.CountItem(30000)) "failed plan discards partial merge"
    Assert-Equal 1000 $a.Gold "failed plan preserves source gold"
    Assert-Equal 2000 $b.GoldBank "failed plan preserves target bank"

    # Persistence mapping: actual DTO -> EF entity -> DTO, no database I/O.
    $item.EquipmentSerialId = [guid]"00000000-0000-0000-0000-000000000012"
    $item.BoundCharacterId = $a.CharacterId
    $item.Upgrade = 7
    $item.Rare = 5
    $item.ItemDeleteTime = [datetime]"2035-01-02T03:04:05"
    $entity = [NosGm.DAL.EF.ItemInstance]::new()
    $restored = [NosGm.Data.ItemInstanceDTO]::new()
    Assert-Equal $true ([NosGm.Mapper.Mappers.ItemInstanceMapper]::ToItemInstance($item, $entity)) "item mapper write"
    Assert-Equal $true ([NosGm.Mapper.Mappers.ItemInstanceMapper]::ToItemInstanceDTO($entity, $restored)) "item mapper read"
    foreach ($field in @("Id","CharacterId","ItemVNum","Amount","Slot","Type","EquipmentSerialId","BoundCharacterId","Upgrade","Rare","ItemDeleteTime")) {
        Assert-Equal $item.$field $restored.$field "item round-trip $field"
    }
    $efCharacter = [NosGm.DAL.EF.Character]::new()
    $charDto = [NosGm.Data.CharacterDTO]::new()
    Assert-Equal $true ([NosGm.Mapper.Mappers.CharacterMapper]::ToCharacter($a, $efCharacter)) "character mapper write"
    Assert-Equal $true ([NosGm.Mapper.Mappers.CharacterMapper]::ToCharacterDTO($efCharacter, $charDto)) "character mapper read"
    foreach ($field in @("CharacterId","Gold","GoldBank")) {
        Assert-Equal $a.$field $charDto.$field "character round-trip $field"
    }
    $dao = [NosGm.DAL.DAO.TradeCommitDAO]::new()
    $invalid = [NosGm.Data.TradeCommitDTO]::new()
    Assert-Equal ([NosGm.Data.TradeCommitResult]::Error) ($dao.Commit($invalid)) "invalid operation rejected before SQL"
    $invalid.OperationId = $offer.OperationId
    $invalid.FirstCharacterId = $a.CharacterId
    $invalid.SecondCharacterId = $a.CharacterId
    Assert-Equal ([NosGm.Data.TradeCommitResult]::Error) ($dao.Commit($invalid)) "self trade rejected before SQL"
}
finally {
    foreach ($owner in @($a,$b,$c)) { $owner.Inventory.Dispose() }
}
Write-Host "[PASS] Compiled inventory/persistence: identity, split/merge/move, same-slot race, exchange planning, rollback of rejected plans, item/character mapper round trips and DAO input guards."
