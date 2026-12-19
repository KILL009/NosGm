param([string]$WorldDirectory = "bin/Release/World")

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

# Run only in a fresh Windows PowerShell process after the real solution build.
# Load the compiled game objects; never initialize World, ServerManager,
# database connections, plugin discovery, or map life.
$world = (Resolve-Path -LiteralPath $WorldDirectory).Path
foreach ($name in @("NosGm.Domain.dll", "NosGm.Data.dll", "NosGm.Core.dll", "NosGm.GameObject.dll")) {
    $path = Join-Path $world $name
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing production assembly: $path" }
    [void][Reflection.Assembly]::LoadFrom($path)
}
$assembly = [NosGm.GameObject.Battle.BattleEntity].Assembly

Add-Type -TypeDefinition @'
using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
public sealed class NosGMCombatDisposableProbe : IDisposable
{
    private int count;
    public int Count { get { return count; } }
    public void Dispose() { Interlocked.Increment(ref count); }
    public static int CountAccepted(object rule, MethodInfo mark, Guid id)
    {
        int accepted = 0;
        Parallel.For(0, 64, i =>
        {
            if ((bool)mark.Invoke(rule, new object[] { id }))
                Interlocked.Increment(ref accepted);
        });
        return accepted;
    }
}
'@

function Assert-Equal($expected, $actual, [string]$name) {
    if ($expected -ne $actual) {
        throw "$name failed: expected '$expected', got '$actual'"
    }
    Write-Host "[PASS] $name"
}

function New-CombatMonster([int]$id) {
    $template = [NosGm.GameObject.NpcMonster]::new()
    $template.Level = 50
    $template.BCards = [System.Collections.Generic.List[NosGm.GameObject.BCard]]::new()
    $monster = [NosGm.GameObject.MapMonster]::new()
    $monster.MapMonsterId = $id
    $monster.MonsterVNum = 32000
    $monster.CurrentHp = 100
    $monster.MaxHp = 100
    $monster.CurrentMp = 80
    $monster.MaxMp = 100
    # Boss flag short-circuits the global boss-catalog lookup in AddBuff.
    # No bad buffs are applied to this fixture.
    $monster.IsBoss = $true
    # Populate only the template that Initialize would obtain from the catalog.
    $property = $monster.GetType().GetProperty("Monster")
    if ($null -eq $property) { throw "MapMonster.Monster property not found" }
    $setter = $property.GetSetMethod($true)
    if ($null -eq $setter) { throw "MapMonster.Monster setter not found" }
    [void]$setter.Invoke($monster, [object[]]@($template))
    $entity = [NosGm.GameObject.Battle.BattleEntity]::new($monster)
    $monster.BattleEntity = $entity
    return $entity
}

$buffCtor = [NosGm.GameObject.Buff].GetConstructor(
    [Reflection.BindingFlags]"Instance,NonPublic", $null,
    [type[]]@([NosGm.GameObject.Card], [int]), $null)
if ($null -eq $buffCtor) { throw "Resolved-card constructor not found" }

function New-TestBuff([System.Int16]$id) {
    $card = [NosGm.GameObject.Card]::new()
    $card.CardId = $id
    $card.BuffType = [NosGm.Domain.BuffType]::Good
    $card.Duration = 36000
    $card.BCards = [System.Collections.Generic.List[NosGm.GameObject.BCard]]::new()
    return $buffCtor.Invoke([object[]]@($card, [int]50))
}

function New-PassiveCard([int]$id, [int]$value) {
    $card = [NosGm.GameObject.BCard]::new()
    $card.BCardId = $id
    $card.Type = [byte]([NosGm.Domain.BCardType+CardType]::ElementResistance)
    $card.SubType = 11
    $card.FirstData = $value
    return $card
}

function Invoke-HPMP($caster, $target, [byte]$subtype, [int]$value) {
    $bcardEvent = [Game.Configuration.BCards.BCardEvent]::new()
    $bcardEvent.Caster = $caster
    $bcardEvent.Target = $target
    $bcardEvent.BCard = [NosGm.GameObject.BCard]::new()
    $bcardEvent.BCard.Type = [byte]([NosGm.Domain.BCardType+CardType]::HPMP)
    $bcardEvent.BCard.SubType = $subtype
    $bcardEvent.BCard.FirstData = $value
    $bcardEvent.FirstData = $value
    $bcardEvent.CasterLevel = 50
    $bcardEvent.ExecutionPhase = [Game.Configuration.BCards.BCardExecutionPhase]::Hit
    $bcardEvent.BCard.ThirdData = 0
    $handler.Execute($bcardEvent)
}

$attacker = $null
$target = $null
$id1 = [System.Int16]31000
$id2 = [System.Int16]31001
try {
    Write-Host "Creating isolated compiled combat fixtures"
    $attacker = New-CombatMonster 90001
    $target = New-CombatMonster 90002
    $handler = [NosGm.GameObject._plugins.BCards.Handler.HPMPHandler]::new()
    # Actual BattleEntity mutation, not a test-only HP/MP implementation.
    Assert-Equal 30 ($target.GetDamage(30, $attacker, $false, $false)) "compiled nonlethal damage"
    Assert-Equal 70 $target.Hp "damage updates monster HP"
    Assert-Equal 69 ($target.GetDamage(100, $attacker, $true, $false)) "dontKill limit"
    Assert-Equal 1 $target.Hp "dontKill leaves one HP"
    Assert-Equal 1 ($target.GetDamage(20, $attacker, $false, $false)) "lethal damage is capped"
    Assert-Equal 0 $target.Hp "lethal HP"
    Assert-Equal $false ($attacker.CanAttackEntity($target, $false, $null)) "dead-target rejection"
    Assert-Equal $false ($attacker.CanAttackEntity($attacker, $false, $null)) "self-target rejection"

    # The complete damage method must fail closed before touching a map.
    $mode = [int]0
    $onyx = $false
    $zephyr = $false
    $dragon = $false
    $damage = [NosGm.GameObject.Helpers.DamageHelper]::Instance.CalculateDamage(
        $attacker, $target, $null, [ref]$mode, [ref]$onyx, [ref]$zephyr, [ref]$dragon, $false)
    Assert-Equal 0 $damage "damage calculator rejects dead target"
    Assert-Equal 2 $mode "rejected hit mode"

    $target.Hp = 60
    $target.Mp = 80
    $target.DecreaseMp(25)
    Assert-Equal 55 $target.Mp "compiled MP debit"
    $target.DecreaseMp(100)
    Assert-Equal 0 $target.Mp "compiled MP floor"
    $target.Mp = 80

    Invoke-HPMP $attacker $target ([byte]([NosGm.Domain.AdditionalTypes+HPMP]::HPRestored)) 20
    Assert-Equal 80 $target.Hp "real HP restoration handler"
    Invoke-HPMP $attacker $target ([byte]([NosGm.Domain.AdditionalTypes+HPMP]::HPRestored)) 80
    Assert-Equal 100 $target.Hp "HP restoration cap"
    Invoke-HPMP $attacker $target ([byte]([NosGm.Domain.AdditionalTypes+HPMP]::HPReduced)) 200
    Assert-Equal 1 $target.Hp "real HP reduction handler floor"
    Invoke-HPMP $attacker $target ([byte]([NosGm.Domain.AdditionalTypes+HPMP]::MPReduced)) 200
    Assert-Equal 1 $target.Mp "real MP reduction handler floor"
    Invoke-HPMP $attacker $target ([byte]([NosGm.Domain.AdditionalTypes+HPMP]::MPRestored)) 200
    Assert-Equal 100 $target.Mp "real MP restoration cap"
    $target.Hp = 0
    Invoke-HPMP $attacker $target ([byte]([NosGm.Domain.AdditionalTypes+HPMP]::HPRestored)) 20
    Assert-Equal 0 $target.Hp "HPMP handler ignores dead target"
    $target.Hp = 100

    $skill = [NosGm.GameObject.Skill]::new()
    $skill.Cooldown = 10
    $skill.LastSkillUse = [datetime]::MinValue
    Assert-Equal $true ($skill.CanBeUsed()) "compiled skill ready"
    $skill.LastSkillUse = ([datetime]::MaxValue).AddDays(-1)
    Assert-Equal $false ($skill.CanBeUsed()) "compiled skill on cooldown"
    $cast = [Game.Configuration.BCards.SkillCastContext]::new()
    $cast.CastId = [guid]"00000000-0000-0000-0000-000000000001"
    $cast.Caster = $attacker
    $cast.Skill = $skill
    $hitA = [Game.Configuration.BCards.HitContext]::new()
    $hitB = [Game.Configuration.BCards.HitContext]::new()
    $hitA.CastContext = $cast
    $hitB.CastContext = $cast
    $hitA.Target = $target
    $hitB.Target = $attacker
    $hitA.FinalDamage = 25
    Assert-Equal 0 $hitB.FinalDamage "per-target hit state isolation"
    Assert-Equal $true ([object]::ReferenceEquals($hitA.CastContext, $hitB.CastContext)) "shared cast context"

    # Real AddBuff/RemoveBuff paths with long-lived empty cards. Attach
    # passive entries afterwards to exercise aggregation without launching
    # background BCard dispatch or global card-catalog lookups.
    $first = New-TestBuff $id1
    $target.AddBuff($first, $attacker, $true, 0, 0, $false)
    $first.Card.BCards.Add((New-PassiveCard 901 12))
    $second = New-TestBuff $id2
    $target.AddBuff($second, $attacker, $true, 0, 0, $false)
    $second.Card.BCards.Add((New-PassiveCard 902 8))
    Assert-Equal 2 $target.Buffs.Count "distinct buff identities coexist"
    Assert-Equal 20 (($target.GetBuff([NosGm.Domain.BCardType+CardType]::ElementResistance, [byte]11, -1, 0))[0]) "compiled buff accumulation"

    # Replace the live long-lived timer with an observable disposal probe
    # after explicitly cancelling it; AddBuff must dispose the prior entry.
    $target.BuffObservables[$id1].Dispose()
    $oldTimer = [NosGMCombatDisposableProbe]::new()
    $target.BuffObservables[$id1] = $oldTimer
    $replacement = New-TestBuff $id1
    $target.AddBuff($replacement, $attacker, $true, 0, 0, $false)
    $replacement.Card.BCards.Add((New-PassiveCard 903 5))
    Assert-Equal 1 $oldTimer.Count "replacement cancels prior timer"
    Assert-Equal 2 $target.Buffs.Count "same card ID does not duplicate buff"
    Assert-Equal 13 (($target.GetBuff([NosGm.Domain.BCardType+CardType]::ElementResistance, [byte]11, -1, 0))[0]) "replacement does not accumulate old value"
    $effect = [NosGMCombatDisposableProbe]::new()
    $target.BCardDisposables[903] = $effect
    $target.RemoveBuff($id1, $false)
    Assert-Equal 1 $effect.Count "buff removal disposes its BCard effect"
    Assert-Equal 1 $target.Buffs.Count "remove only selected buff"
    Assert-Equal 8 (($target.GetBuff([NosGm.Domain.BCardType+CardType]::ElementResistance, [byte]11, -1, 0))[0]) "remaining buff value"
    $target.RemoveBuff($id1, $false)
    Assert-Equal 1 $effect.Count "duplicate removal is inert"

    # Compiled monster admission/retention and damage condition using synthetic
    # resolved card metadata; no production catalog or live map/packet receiver.
    foreach ($cardId in @(1470,1471)) {
        $armour = New-TestBuff ([int16]$cardId)
        $armour.Card.BuffType = [NosGm.Domain.BuffType]::Bad
        $armour.Card.Duration = 100
        $target.AddBuff($armour, $attacker, $true, 0, 0, $false)
        Assert-Equal $true ($target.HasBuff([int16]$cardId)) "compiled monster armour admission $cardId"
        Assert-Equal 125 ([NosGm.GameObject.Helpers.DragonKnightRules]::ApplyPinpoint(100,25,$target.HasBuff([int16]$cardId))) "compiled conditional damage $cardId"
        $target.RemoveBuff([int16]$cardId, $false)
        Assert-Equal $false ($target.HasBuff([int16]$cardId)) "compiled armour removal $cardId"
    }
    # Characterize the existing 62/11 HP application guard. This does not
    # establish the retail scope of Draconium Shield or implement a new shield.
    $shield = New-TestBuff ([int16]1473)
    $target.AddBuff($shield, $attacker, $true, 0, 0, $false)
    $shieldRow = [NosGm.GameObject.BCard]::new()
    $shieldRow.Type = [byte]62
    $shieldRow.SubType = [byte]11
    $shield.Card.BCards.Add($shieldRow)
    $target.Hp = 100
    Assert-Equal 0 ($target.GetDamage(25, $attacker, $false, $false)) "compiled legacy 62/11 blocks HP application"
    Assert-Equal 100 $target.Hp "62/11 preserves HP"
    $target.RemoveBuff([int16]1473, $false)
    Assert-Equal 25 ($target.GetDamage(25, $attacker, $false, $false)) "normal damage after 62/11 removal"
    Assert-Equal 75 $target.Hp "normal HP mutation restored"

    $gate = $hitA.GetType().GetMethod("TryMarkDragonKnightArmour", [Reflection.BindingFlags]"Instance,NonPublic")
    Assert-Equal $true ($gate.Invoke($hitA,@())) "armour first impact"
    Assert-Equal $false ($gate.Invoke($hitA,@())) "armour duplicate impact"
    Assert-Equal $true ($gate.Invoke($hitB,@())) "armour independent target"

    # Invoke the actual private persistent-rule gate, not a cloned lock.
    # Its contract is deduplication of the most recent trigger only.
    $outer = $assembly.GetType("NosGm.GameObject.SpecialDamageAndExplosionsRuntime", $true)
    $ruleType = $outer.GetNestedType("OffensiveRule", [Reflection.BindingFlags]::NonPublic)
    if ($null -eq $ruleType) { throw "OffensiveRule nested type not found" }
    $ruleCtor = $ruleType.GetConstructor(
        [Reflection.BindingFlags]"Instance,Public,NonPublic", $null,
        [type[]]@([string], [NosGm.GameObject.Battle.BattleEntity], [int], [byte], [int], [int]), $null)
    if ($null -eq $ruleCtor) { throw "OffensiveRule constructor not found" }
    $rule = $ruleCtor.Invoke([object[]]@("test-rule", $target, [int]901, [byte]21, [int]2, [int]10))
    $mark = $ruleType.GetMethod("TryMarkTrigger",
        [Reflection.BindingFlags]"Instance,Public,NonPublic", $null, [type[]]@([guid]), $null)
    if ($null -eq $mark) { throw "TryMarkTrigger(Guid) not found" }
    $trigger = [guid]"00000000-0000-0000-0000-000000000002"
    Assert-Equal 1 ([NosGMCombatDisposableProbe]::CountAccepted($rule, $mark, $trigger)) "64 concurrent attempts for one trigger"
    Assert-Equal $false ($mark.Invoke($rule, [object[]]@($trigger))) "repeated trigger rejected"
    $next = [guid]"00000000-0000-0000-0000-000000000003"
    Assert-Equal $true ($mark.Invoke($rule, [object[]]@($next))) "new trigger accepted"
}
finally {
    foreach ($entity in @($attacker, $target)) {
        if ($null -eq $entity) { continue }
        foreach ($id in @($id1, $id2, [int16]1470, [int16]1471, [int16]1473)) { $entity.RemoveBuff($id, $true) }
        foreach ($timer in $entity.BuffObservables.GetAllItems()) { if ($null -ne $timer) { $timer.Dispose() } }
        foreach ($effect in $entity.BCardDisposables.GetAllItems()) { if ($null -ne $effect) { $effect.Dispose() } }
        $entity.BuffObservables.Dispose()
        $entity.BCardDisposables.Dispose()
        $entity.Buffs.Dispose()
    }
}
Write-Host "[PASS] Compiled combat integration: damage guards, actual HP/MP mutation, skill cooldown, hit contexts, HPMP handler, buff replacement/removal and concurrent last-trigger gate."
