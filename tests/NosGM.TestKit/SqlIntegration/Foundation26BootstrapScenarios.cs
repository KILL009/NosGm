#if NET11_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NosGm.DAL;
using NosGm.DAL.EF;
using NosGm.Domain;
using NosGm.World.Runtime;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;

internal static partial class TradeSqlIntegration
{
    // All IDs, amounts, slots and quicklist values are synthetic isolated fixtures.
    private static void RunFoundation26BootstrapScenarios() =>
        RunFoundation26BootstrapScenariosAsync().GetAwaiter().GetResult();

    private static async Task RunFoundation26BootstrapScenariosAsync()
    {
        using var scope = new RuntimePersistenceScope(CreateSecondaryDefinitionContext);
        var owner = scope.WorldEntryIdentity.ResolveAccountByName(EntryOwner);
        var other = scope.WorldEntryIdentity.ResolveAccountByName(EntryOther);
        var character = scope.WorldEntryIdentity.ResolveCharacterBySlot(owner.AccountId, 0);
        var otherCharacter = scope.WorldEntryIdentity.ResolveCharacterBySlot(other.AccountId, 1);
        Check(character.Status == WorldEntryIdentityStatus.Success &&
            otherCharacter.Status == WorldEntryIdentityStatus.Success, "bootstrap fixture identities");
        // Compute fixture keys in managed code before EF6 builds a SQL expression.
        Guid inventoryItemId = Id(26001);
        using (var db = CreateSecondaryDefinitionContext())
        {
            db.ItemInstance.AddRange(new[]
            {
                new ItemInstance { Id = inventoryItemId, CharacterId = character.CharacterId, ItemVNum = DefinitionKey,
                    Slot = 3, Amount = 7, Type = InventoryType.Main },
                new ItemInstance { Id = Id(26002), CharacterId = character.CharacterId, ItemVNum = DefinitionKey,
                    Slot = 2, Amount = 1, Type = InventoryType.Wear, EquipmentSerialId = Id(26004), Upgrade = 3 },
                new ItemInstance { Id = Id(26003), CharacterId = otherCharacter.CharacterId, ItemVNum = DefinitionKey,
                    Slot = 3, Amount = 11, Type = InventoryType.Main }
            });
            db.CharacterSkill.AddRange(new[]
            {
                new CharacterSkill { Id = Id(26005), CharacterId = character.CharacterId, SkillVNum = DefinitionKey },
                new CharacterSkill { Id = Id(26006), CharacterId = otherCharacter.CharacterId, SkillVNum = DefinitionKey }
            });
            db.QuicklistEntry.AddRange(new[]
            {
                new QuicklistEntry { Id = Id(26007), CharacterId = character.CharacterId, Slot = 1, Q1 = DefinitionKey },
                new QuicklistEntry { Id = Id(26008), CharacterId = otherCharacter.CharacterId, Slot = 1, Q1 = DefinitionKey }
            });
            db.SaveChanges();
        }

        var reader = scope.WorldCharacterBootstrap;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var token = timeout.Token;
        var loaded = await reader.ReadAsync(owner.AccountId, 0, character.CharacterId, token);
        Equal(WorldEntryIdentityStatus.Success, loaded.Status, "actual SQL bootstrap succeeds");
        AssertFoundation26Bootstrap(loaded.Snapshot, owner.AccountId, character.CharacterId);
        Check(loaded.Snapshot.Inventory is IList<WorldBootstrapItem> inventory && inventory.IsReadOnly,
            "detached read-only inventory");
        Check(loaded.Snapshot.Skills is IList<WorldBootstrapSkill> skills && skills.IsReadOnly &&
            loaded.Snapshot.Quicklist is IList<WorldBootstrapQuicklist> quicklist && quicklist.IsReadOnly,
            "detached read-only skill and quicklist rows");

        var wrong = await reader.ReadAsync(owner.AccountId, 0, otherCharacter.CharacterId, token);
        Equal(new WorldCharacterBootstrapResult(WorldEntryIdentityStatus.Ineligible), wrong,
            "different reserved character cannot hydrate");
        Equal(new WorldCharacterBootstrapResult(WorldEntryIdentityStatus.NotFound),
            await reader.ReadAsync(owner.AccountId, 1, character.CharacterId, token), "inactive slot cannot hydrate");
        Equal(new WorldCharacterBootstrapResult(WorldEntryIdentityStatus.Ambiguous),
            await reader.ReadAsync(owner.AccountId, 2, character.CharacterId, token), "ambiguous slot cannot hydrate");
        var otherLoaded = await reader.ReadAsync(other.AccountId, 1, otherCharacter.CharacterId, token);
        Equal(WorldEntryIdentityStatus.Success, otherLoaded.Status, "other account receives only its own data");
        Equal(Id(26003), otherLoaded.Snapshot.Inventory.Single().Id, "other account exact item");
        Equal(Id(26006), otherLoaded.Snapshot.Skills.Single().Id, "other account exact skill");
        Equal(Id(26008), otherLoaded.Snapshot.Quicklist.Single().Id, "other account exact quicklist");

        try
        {
            using (var db = CreateSecondaryDefinitionContext())
            {
                db.ItemInstance.Single(i => i.Id == inventoryItemId).Amount = 8;
                db.Skill.Single(s => s.SkillVNum == DefinitionKey).Cooldown = 11;
                db.Map.Single(m => m.MapId == DefinitionKey).Name = "changed-map";
                db.Item.Single(i => i.VNum == DefinitionKey).Name = "changed-item";
                db.SaveChanges();
            }
            var fresh = await reader.ReadAsync(owner.AccountId, 0, character.CharacterId, token);
            Equal(WorldEntryIdentityStatus.Success, fresh.Status, "fresh manifest after isolated SQL mutation");
            Check(fresh.Snapshot.Map.Name == "changed-map" &&
                fresh.Snapshot.Inventory.All(i => i.Definition.Name == "changed-item") &&
                fresh.Snapshot.Skills.Single().Definition.Cooldown == 11,
                "new read observes current map, item and skill definitions");
            AssertFoundation26Bootstrap(loaded.Snapshot, owner.AccountId, character.CharacterId);
            Equal(8, fresh.Snapshot.Inventory.Single(i => i.Id == inventoryItemId).Amount, "new read observes committed value");
            Equal(7, loaded.Snapshot.Inventory.Single(i => i.Id == inventoryItemId).Amount, "old detached result is unchanged");
            using (var db = CreateSecondaryDefinitionContext())
            {
                db.Account.Single(a => a.AccountId == owner.AccountId).Authority = AuthorityType.Closed;
                db.SaveChanges();
            }
            Equal(new WorldCharacterBootstrapResult(WorldEntryIdentityStatus.Ineligible),
                await reader.ReadAsync(owner.AccountId, 0, character.CharacterId, token),
                "fresh account eligibility gate before taking snapshot");
        }
        finally
        {
            using var db = CreateSecondaryDefinitionContext();
            db.ItemInstance.Single(i => i.Id == inventoryItemId).Amount = 7;
            db.Skill.Single(s => s.SkillVNum == DefinitionKey).Cooldown = loaded.Snapshot.Skills.Single().Definition.Cooldown;
            db.Map.Single(m => m.MapId == DefinitionKey).Name = loaded.Snapshot.Map.Name;
            db.Item.Single(i => i.VNum == DefinitionKey).Name = loaded.Snapshot.Inventory.First().Definition.Name;
            db.Account.Single(a => a.AccountId == owner.AccountId).Authority = AuthorityType.User;
            db.SaveChanges();
        }

        int calls = 0;
        using var unavailable = new RuntimePersistenceScope(() =>
        {
            calls++;
            throw new InvalidOperationException("synthetic bootstrap context unavailable");
        });
        var retained = unavailable.WorldCharacterBootstrap;
        Equal(new WorldCharacterBootstrapResult(WorldEntryIdentityStatus.InvalidRequest),
            await retained.ReadAsync(0, 0, character.CharacterId, token), "invalid identity no data lookup");
        using (var canceled = new CancellationTokenSource())
        {
            canceled.Cancel();
            Equal(new WorldCharacterBootstrapResult(WorldEntryIdentityStatus.Unavailable),
                await retained.ReadAsync(owner.AccountId, 0, character.CharacterId, canceled.Token),
                "canceled bootstrap returns no data");
        }
        Equal(0, calls, "invalid and pre-canceled request never opens context");
        Equal(new WorldCharacterBootstrapResult(WorldEntryIdentityStatus.Unavailable),
            await retained.ReadAsync(owner.AccountId, 0, character.CharacterId, token), "database failure returns no partial payload");
        Equal(1, calls, "one fixed-catalog attempt, no fallback");
        unavailable.Dispose();
        Equal(new WorldCharacterBootstrapResult(WorldEntryIdentityStatus.Unavailable),
            await retained.ReadAsync(owner.AccountId, 0, character.CharacterId, token), "disposed scope denies load");
        Equal(1, calls, "disposed scope never opens context");

        // Reserve successfully through deterministic port, then make the actual SQL
        // context fail. The exact lease must close with no prepared character.
        bool failAfterBind = false;
        using var failingScope = new RuntimePersistenceScope(() =>
        {
            if (failAfterBind) throw new InvalidOperationException("synthetic post-reservation database failure");
            return CreateSecondaryDefinitionContext();
        });
        var port = new SessionTestPort { BindCompleted = () => failAfterBind = true };
        var coordinator = new ModernWorldSessionAdmission(failingScope, port);
        Equal(Result.Success, (await coordinator.AdmitAsync(EntryOwner, token)).Status, "account admitted before load failure");
        var failed = await coordinator.SelectCharacterAsync(0, token);
        Equal(new WorldSessionAdmissionResult(Result.Unavailable), failed,
            "bootstrap failure after reservation cannot publish identity or data");
        Equal(1, port.Binds, "one reservation before load failure");
        Equal(Result.Success, await coordinator.CloseAsync(), "load failure releases original lease");
        Equal(1, port.Releases, "exactly one cleanup on failure");

        await CheckWorldSpawnAsync(scope, character.CharacterId, token);
        VerifyFoundation26BootstrapScenarios();
        Pass("Foundation 28 scoped map, item and skill metadata with detached refresh");
        Pass("Foundation 26 ownership-scoped read-only character bootstrap, durable item/skill/quicklist, denied and failed load");
    }

    private static async Task CheckWorldSpawnAsync(RuntimePersistenceScope scope, long id, CancellationToken token)
    {
        using var db = CreateSecondaryDefinitionContext();
        var player = db.Character.Single(c => c.CharacterId == id);
        var map = db.Map.Single(m => m.MapId == DefinitionKey);
        var original = map.Data;
        var originalX = player.MapX;
        var originalY = player.MapY;
        async Task Reject(short x, short y, byte[] grid)
        {
            player.MapX = x;
            player.MapY = y;
            map.Data = grid;
            db.SaveChanges();
            var port = new SessionTestPort();
            var session = new ModernWorldSessionAdmission(scope, port);
            Equal(Result.Success, (await session.AdmitAsync(EntryOwner, token)).Status, "admit before spawn check");
            Equal(new WorldSessionAdmissionResult(Result.Unavailable),
                await session.SelectCharacterAsync(0, token), "invalid spawn publishes nothing");
            Check(port.Binds == 1 && port.Character == id && port.Disconnects == 1 && port.Releases == 1,
                "invalid position immediately releases exact reservation");
            Equal(Result.Success, await session.CloseAsync(), "subsequent close succeeds");
            Equal(1, port.Releases, "no second release");
        }
        try
        {
            await Reject(-1, 0, original);
            await Reject(0, -1, original);
            await Reject(22, 0, original);
            await Reject(0, 2, original);
            await Reject(2, 0, original);
            await Reject(0, 0, new byte[] { 1, 0, 1 });
            await Reject(0, 0, new byte[] { 2, 0, 2, 0, 0 });
            await Reject(0, 0, new byte[] { 0, 0, 1, 0, 0 });
            player.MapX = 21;
            player.MapY = 1;
            map.Data = original;
            db.SaveChanges();
            var recovered = new ModernWorldSessionAdmission(scope, new SessionTestPort());
            Equal(Result.Success, (await recovered.AdmitAsync(EntryOwner, token)).Status, "fresh admission");
            var result = await recovered.SelectCharacterAsync(0, token);
            Check(result.Status == Result.Success && result.Bootstrap is { MapX: 21, MapY: 1 },
                "last valid cell accepted after repair");
            Equal(Result.Success, await recovered.CloseAsync(), "release recovered session");
        }
        finally
        {
            map.Data = original;
            player.MapX = originalX;
            player.MapY = originalY;
            db.SaveChanges();
        }
        Pass("Foundation 29 World spawn validation, exact cleanup and re-entry");
    }

    private static void VerifyFoundation26BootstrapScenarios()
    {
        using var scope = new RuntimePersistenceScope(CreateSecondaryDefinitionContext);
        var owner = scope.WorldEntryIdentity.ResolveAccountByName(EntryOwner);
        var character = scope.WorldEntryIdentity.ResolveCharacterBySlot(owner.AccountId, 0);
        var result = scope.WorldCharacterBootstrap.ReadAsync(owner.AccountId, 0, character.CharacterId,
            CancellationToken.None).GetAwaiter().GetResult();
        Equal(WorldEntryIdentityStatus.Success, result.Status, "bootstrap read after recovery");
        AssertFoundation26Bootstrap(result.Snapshot, owner.AccountId, character.CharacterId);
    }

    private static void AssertFoundation26Bootstrap(WorldCharacterBootstrap snapshot, long accountId, long characterId)
    {
        Check(snapshot != null && snapshot.AccountId == accountId && snapshot.CharacterId == characterId &&
            snapshot.Slot == 0 && snapshot.Level == 1 && snapshot.Hp == 100 && snapshot.Mp == 100 &&
            snapshot.MapId == DefinitionKey, "prepared manifest has stored owned character fields");
        Equal(2, snapshot.Inventory.Count, "only owner inventory/equipment rows");
        var item = snapshot.Inventory.Single(i => i.Id == Id(26001));
        Check(item.Type == InventoryType.Main && item.Amount == 7 && item.Slot == 3 &&
            item.ItemVNum == DefinitionKey, "exact inventory location and amount");
        var equipped = snapshot.Inventory.Single(i => i.Id == Id(26002));
        Check(equipped.Type == InventoryType.Wear && equipped.Amount == 1 && equipped.Slot == 2 &&
            equipped.EquipmentSerialId == Id(26004) && equipped.Upgrade == 3, "stored equipment location and serial");
        var skill = snapshot.Skills.Single();
        Check(skill.Id == Id(26005) && skill.SkillVNum == DefinitionKey, "exact owned skill row");
        Check(snapshot.Map.MapId == snapshot.MapId && snapshot.Map.GridMapId == DefinitionKey &&
            snapshot.Map.Name == "secondary-map", "reserved map metadata from the private secondary catalog");
        Check(item.Definition.VNum == item.ItemVNum && item.Definition.Name == "secondary-item" &&
            ReferenceEquals(item.Definition, equipped.Definition), "shared definition without merging item instances");
        Check(skill.Definition.SkillVNum == skill.SkillVNum && skill.Definition.Name == "secondary-skill" &&
            skill.Definition.Cooldown == 7, "owned skill metadata from the same catalog");
        var quicklist = snapshot.Quicklist.Single();
        Check(quicklist.Id == Id(26007) && quicklist.Q1 == DefinitionKey && quicklist.Slot == 1,
            "exact owned quicklist row");
    }
}
#endif
