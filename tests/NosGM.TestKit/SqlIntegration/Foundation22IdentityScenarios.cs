#if NET11_0_OR_GREATER
using System;
using System.Linq;
using NosGm.DAL;
using NosGm.DAL.EF;
using NosGm.Domain;

internal static partial class TradeSqlIntegration
{
    private const string EntryOwner = "TestKitEntry22Owner";
    private const string EntryOther = "TestKitEntry22Other";
    private const string EntryBanned = "TestKitEntry22Banned";
    private const string EntryUnconfirmed = "TestKitEntry22Unconfirmed";
    private const string EntryClosed = "TestKitEntry22Closed";

    private static void RunFoundation22IdentityScenarios()
    {
        using (var context = CreateSecondaryDefinitionContext())
        {
            var owner = new Account { Name = EntryOwner, Authority = AuthorityType.User, Language = "en" };
            var other = new Account { Name = EntryOther, Authority = AuthorityType.User, Language = "en" };
            var banned = new Account { Name = EntryBanned, Authority = AuthorityType.Banned, Language = "en" };
            var unconfirmed = new Account { Name = EntryUnconfirmed, Authority = AuthorityType.Unconfirmed, Language = "en" };
            var closed = new Account { Name = EntryClosed, Authority = AuthorityType.Closed, Language = "en" };
            context.Account.AddRange(new[] { owner, other, banned, unconfirmed, closed });

            Character MakeCharacter(Account account, string name, byte slot, CharacterState state) =>
                new Character { Account = account, Name = name, Slot = slot, State = (byte)state,
                    MapId = DefinitionKey, Level = 1, Hp = 100, Mp = 100 };
            context.Character.AddRange(new[]
            {
                MakeCharacter(owner, "Entry22OwnerActive", 0, CharacterState.Active),
                MakeCharacter(owner, "Entry22OwnerInactive", 1, CharacterState.Inactive),
                MakeCharacter(owner, "Entry22DuplicateA", 2, CharacterState.Active),
                MakeCharacter(owner, "Entry22DuplicateB", 2, CharacterState.Active),
                MakeCharacter(other, "Entry22OtherActive", 1, CharacterState.Active)
            });
            context.SaveChanges();
            context.PenaltyLog.Add(new PenaltyLog { AccountId = owner.AccountId, AdminName = "TestKit",
                DateStart = DateTime.Now.AddDays(-2), DateEnd = DateTime.Now.AddDays(-1),
                Penalty = PenaltyType.Banned, IP = "127.0.0.1", Reason = "synthetic expired fixture" });
            context.PenaltyLog.Add(new PenaltyLog { AccountId = owner.AccountId, AdminName = "TestKit",
                DateStart = DateTime.Now.AddDays(-1), DateEnd = DateTime.Now.AddDays(1),
                Penalty = PenaltyType.Warning, IP = "127.0.0.1", Reason = "synthetic warning fixture" });
            context.SaveChanges();
        }

        VerifyFoundation22IdentityScenarios();
        using var runtime = new RuntimePersistenceScope(CreateSecondaryDefinitionContext);
        var reader = runtime.WorldEntryIdentity;
        Equal(typeof(RuntimePersistenceScope).Assembly, reader.GetType().Assembly, "production identity reader");

        LoginIdentityResult Login(string name, bool maintenance = false) =>
            reader.ResolveLoginAsync(name, maintenance, default).AsTask().GetAwaiter().GetResult();
        var loginOther = reader.ResolveAccountByName(EntryOther);
        Equal(new LoginIdentityResult(WorldEntryIdentityStatus.Success, loginOther.AccountId, EntryOther, 1),
            Login(EntryOther), "Login counts only owned active slots");
        Equal(new LoginIdentityResult(WorldEntryIdentityStatus.Ambiguous), Login(EntryOwner),
            "duplicate active slots deny Login");
        Equal(new LoginIdentityResult(WorldEntryIdentityStatus.Ineligible), Login(EntryOther, true),
            "maintenance denies normal users");
        foreach (var denied in new[] { EntryUnconfirmed, EntryBanned, EntryClosed })
            Equal(new LoginIdentityResult(WorldEntryIdentityStatus.Ineligible), Login(denied),
                "denied authority returns no Login identity");
        Equal(false, Login(EntryOther.ToUpperInvariant()).Status == WorldEntryIdentityStatus.Success,
            "Login requires exact ticket name");
        var resolved = reader.ResolveAccountByName(EntryOwner);
        Equal(WorldEntryIdentityStatus.Success, resolved.Status, "eligible account before ban");
        using (var context = CreateSecondaryDefinitionContext())
        {
            var penalty = context.PenaltyLog.Single(p => p.AccountId == resolved.AccountId && p.Penalty == PenaltyType.Banned);
            penalty.DateEnd = DateTime.Now.AddDays(1);
            context.SaveChanges();
        }
        Equal(new LoginIdentityResult(WorldEntryIdentityStatus.Ineligible), Login(EntryOwner),
            "active ban denies Login before slot lookup");
        Equal(new WorldEntryIdentityResult(WorldEntryIdentityStatus.Ineligible),
            reader.ResolveAccountByName(EntryOwner), "active ban denies account lookup without returning identity");
        Equal(new WorldEntryIdentityResult(WorldEntryIdentityStatus.Ineligible),
            reader.RecheckAccount(resolved.AccountId), "active ban invalidates previously read identity");
        Equal(new WorldEntryIdentityResult(WorldEntryIdentityStatus.Ineligible),
            reader.ResolveCharacterBySlot(resolved.AccountId, 0), "active ban blocks character selection too");
        using (var context = CreateSecondaryDefinitionContext())
        {
            var penalty = context.PenaltyLog.Single(p => p.AccountId == resolved.AccountId && p.Penalty == PenaltyType.Banned);
            penalty.DateEnd = DateTime.Now.AddDays(-1);
            context.SaveChanges();
        }
        Equal(WorldEntryIdentityStatus.Success, reader.RecheckAccount(resolved.AccountId).Status,
            "expired ban observed in fresh query; no cached allow or deny");
        using (var context = CreateSecondaryDefinitionContext())
        {
            var account = context.Account.Single(a => a.AccountId == resolved.AccountId);
            account.Authority = AuthorityType.Closed;
            context.SaveChanges();
        }
        Equal(WorldEntryIdentityStatus.Ineligible, reader.RecheckAccount(resolved.AccountId).Status,
            "authority change observed before admission");
        Equal(WorldEntryIdentityStatus.Ineligible, reader.ResolveCharacterBySlot(resolved.AccountId, 0).Status,
            "authority change observed before character binding");
        using (var context = CreateSecondaryDefinitionContext())
        {
            var account = context.Account.Single(a => a.AccountId == resolved.AccountId);
            account.Authority = AuthorityType.User;
            var character = context.Character.Single(c => c.AccountId == resolved.AccountId && c.Slot == 0);
            character.State = (byte)CharacterState.Inactive;
            context.SaveChanges();
        }
        Equal(WorldEntryIdentityStatus.NotFound, reader.ResolveCharacterBySlot(resolved.AccountId, 0).Status,
            "deactivated character immediately ineligible");
        using (var context = CreateSecondaryDefinitionContext())
        {
            var character = context.Character.Single(c => c.AccountId == resolved.AccountId && c.Slot == 0);
            character.State = (byte)CharacterState.Active;
            context.SaveChanges();
        }

        int calls = 0;
        using var unavailable = new RuntimePersistenceScope(() =>
        {
            calls++;
            throw new InvalidOperationException("Synthetic unavailable fixed database");
        });
        Equal(WorldEntryIdentityStatus.InvalidRequest, unavailable.WorldEntryIdentity.ResolveAccountByName(null).Status,
            "empty name rejected without database");
        Equal(WorldEntryIdentityStatus.InvalidRequest, unavailable.WorldEntryIdentity.ResolveAccountByName(new string('x', 256)).Status,
            "oversized name rejected without database");
        Equal(WorldEntryIdentityStatus.InvalidRequest, unavailable.WorldEntryIdentity.RecheckAccount(0).Status,
            "invalid account rejected without database");
        Equal(WorldEntryIdentityStatus.InvalidRequest, unavailable.WorldEntryIdentity.ResolveCharacterBySlot(0, 0).Status,
            "invalid owner rejected without database");
        Equal(0, calls, "invalid inputs did not reach database");
        Equal(new WorldEntryIdentityResult(WorldEntryIdentityStatus.Unavailable),
            unavailable.WorldEntryIdentity.ResolveAccountByName(EntryOwner), "database failure returns fixed denied category");
        Equal(1, calls, "one database attempt and no fallback");
        var retained = unavailable.WorldEntryIdentity;
        unavailable.Dispose();
        Equal(WorldEntryIdentityStatus.Unavailable, retained.RecheckAccount(1).Status, "disposed scope fails closed");
        Equal(1, calls, "disposed reader never invokes context factory");

        VerifyFoundation22IdentityScenarios();
        Pass("Foundation 22 actual SQL identity, authority/ban recheck, slot ownership, inactive and duplicate denial");
    }

    private static void VerifyFoundation22IdentityScenarios()
    {
        using var primary = new RuntimePersistenceScope(CreateContext);
        using var runtime = new RuntimePersistenceScope(CreateSecondaryDefinitionContext);
        var reader = runtime.WorldEntryIdentity;
        var account = reader.ResolveAccountByName(EntryOwner);
        var other = reader.ResolveAccountByName(EntryOther);
        Equal(WorldEntryIdentityStatus.Success, account.Status, "eligible identity survives recovery");
        Equal(WorldEntryIdentityStatus.Success, other.Status, "second resolved account");
        Check(account.AccountId > 0 && account.AccountId != other.AccountId && account.CharacterId == 0,
            "identity projection returns only resolved account for name lookup");
        Equal(account, reader.RecheckAccount(account.AccountId), "fresh exact account recheck");
        Equal(WorldEntryIdentityStatus.NotFound, primary.WorldEntryIdentity.ResolveAccountByName(EntryOwner).Status,
            "no cross-catalog fallback for canonical name");
        foreach (var denied in new[] { EntryBanned, EntryUnconfirmed, EntryClosed })
            Equal(new WorldEntryIdentityResult(WorldEntryIdentityStatus.Ineligible),
                reader.ResolveAccountByName(denied), "ineligible authority returns no identity");

        var selected = reader.ResolveCharacterBySlot(account.AccountId, 0);
        Equal(WorldEntryIdentityStatus.Success, selected.Status, "active owned character in slot");
        Equal(account.AccountId, selected.AccountId, "character projection exact admitted owner");
        Check(selected.CharacterId > 0, "positive persisted character id");
        var otherCharacter = reader.ResolveCharacterBySlot(other.AccountId, 1);
        Equal(WorldEntryIdentityStatus.Success, otherCharacter.Status, "other account's active slot");
        Check(otherCharacter.CharacterId != selected.CharacterId && otherCharacter.AccountId == other.AccountId,
            "different account has distinct selection");
        Equal(new WorldEntryIdentityResult(WorldEntryIdentityStatus.NotFound),
            reader.ResolveCharacterBySlot(account.AccountId, 1), "inactive own slot cannot select another account's character");
        Equal(new WorldEntryIdentityResult(WorldEntryIdentityStatus.Ambiguous),
            reader.ResolveCharacterBySlot(account.AccountId, 2), "multiple active characters in one slot denied");
        Equal(WorldEntryIdentityStatus.NotFound, reader.ResolveCharacterBySlot(other.AccountId, 0).Status,
            "account cannot select another owner's active slot");
        Equal(WorldEntryIdentityStatus.NotFound, reader.ResolveAccountByName("TestKitEntry22Missing").Status,
            "unknown account denied");
    }
}
#endif
