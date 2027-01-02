#if NET11_0_OR_GREATER
using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NosGm.Core;
using NosGm.DAL.DAO;
using NosGm.DAL.EF;
using NosGm.Data;
using NosGm.Data.Enums;
using NosGm.Domain;

internal static partial class TradeSqlIntegration
{
    // All fixture identifiers, credentials and effect values below are synthetic.
    // They are not gameplay definitions and are never loaded into a live database.
    private const string FixtureAccount = "TestKitFoundation5";
    private const string FixturePassword = "SyntheticFixture2026!";
    private const string FixtureAudit = "foundation5-credential-upgrade";
    private const short FixtureSkill = 30001;
    private const short FixtureCard = 30002;

    private static void RunFoundation5DaoScenarios()
    {
        var accounts = new AccountDAO(CreateContext);
        Check(accounts.ContainsAccounts(), "DAO sees original seed accounts");
        Check(accounts.LoadByName("missing-foundation5-account") == null, "missing account");
        string legacyHash = Convert.ToHexString(SHA512.HashData(Encoding.UTF8.GetBytes(FixturePassword)));
        var account = new AccountDTO { Name = FixtureAccount, Password = legacyHash, Language = "en" };
        Equal(SaveResult.Inserted, accounts.InsertOrUpdate(ref account), "account insert");
        Check(account.AccountId > 0, "account generated identity");
        Check(PasswordHashService.VerifyPassword(accounts.LoadByName(FixtureAccount).Password,
            FixturePassword, true, out bool upgrade) && upgrade, "legacy fixture hash accepted for upgrade");

        Check(PasswordHashService.TryHashPassword(FixturePassword, out var firstHash), "first synthetic hash");
        Check(PasswordHashService.TryHashPassword(FixturePassword, out var secondHash), "second synthetic hash");
        Check(firstHash != secondHash, "independent salts");
        Check(!accounts.TryUpgradePassword(account.AccountId, legacyHash.ToLowerInvariant(), firstHash),
            "ordinal hash comparison even with case-insensitive SQL collation");
        Check(!accounts.TryUpgradePassword(account.AccountId, null, firstHash), "null expected hash rejected");
        Check(!accounts.TryUpgradePassword(account.AccountId, legacyHash, new string('x', 256)),
            "oversized replacement rejected");

        var outcomes = Race<bool>(
            () => new AccountDAO(CreateContext).TryUpgradePassword(account.AccountId, legacyHash, firstHash),
            () => new AccountDAO(CreateContext).TryUpgradePassword(account.AccountId, legacyHash, secondHash));
        Equal(1, outcomes.Count(x => x), "exactly one concurrent password upgrade");
        var loaded = accounts.LoadById(account.AccountId);
        Check(loaded.Password == (outcomes[0] ? firstHash : secondHash), "winning hash is durable");
        Check(!accounts.TryUpgradePassword(account.AccountId, legacyHash, firstHash), "stale hash rejected");
        Check(!accounts.TryUpdateLanguage(account.AccountId, new string('x', 11)), "bad language rejected");
        Check(accounts.TryUpdateLanguage(account.AccountId, "es"), "language update");
        Check(accounts.TryUpdateLanguage(account.AccountId, "es"), "idempotent language update");
        Pass("Foundation 5 account lifecycle, ordinal credential CAS and concurrent hash upgrade");

        // Both account logging and GeneralLogDAO use the same injected SQL profile;
        // no legacy queue, credentials in logs, or deferred fire-and-forget writes.
        var logs = new GeneralLogDAO(CreateContext);
        var before = LogPipelineMonitor.Capture();
        accounts.WriteGeneralLog(account.AccountId, "127.0.0.1", null, GeneralLogType.Security, FixtureAudit)
            .GetAwaiter().GetResult();
        Check(logs.Enqueue(new GeneralLogDTO { AccountId = account.AccountId, IpAddress = "127.0.0.1",
            LogType = GeneralLogType.Security.ToString(), LogData = "foundation5-audit-direct" }),
            "durable modern enqueue");
        Check(logs.FlushPending(TimeSpan.FromSeconds(5)), "no deferred audit queue");
        Check(!logs.Enqueue(null), "null audit rejected");
        Equal(2, logs.LoadByAccount(account.AccountId).Count(), "both audit records committed");
        Check(logs.ExistsForAccount(account.AccountId, FixtureAudit, DateTime.Now.AddDays(-1), DateTime.Now.AddDays(1)),
            "security audit lookup");
        Equal(before.GeneralLogWritten + 2, LogPipelineMonitor.Capture().GeneralLogWritten, "audit monitor writes");
        Equal(before.GeneralLogWriteErrors, LogPipelineMonitor.Capture().GeneralLogWriteErrors, "no audit write errors");
        var penalties = new PenaltyLogDAO(CreateContext);
        var penalty = new PenaltyLogDTO { AccountId = account.AccountId, AdminName = "TestKit",
            DateStart = DateTime.Now.AddMinutes(-1), DateEnd = DateTime.Now.AddMinutes(30),
            Penalty = PenaltyType.Warning, Reason = "synthetic warning", IP = "127.0.0.1" };
        Equal(SaveResult.Inserted, penalties.InsertOrUpdate(ref penalty), "penalty insert");
        Equal(PenaltyType.Warning, penalties.LoadByAccount(account.AccountId).Single().Penalty, "penalty lookup");
        Pass("Foundation 5 durable security audit and penalty lookup");

        var chars = new CharacterDAO(CreateContext);
        var ch = chars.LoadById(ids[0]);
        Check(ch != null && ch.Name == Names[0], "character read");
        ch.Biography = "foundation5-character";
        ch.MapX = 12;
        ch.MapY = 13;
        ch.State = CharacterState.Active;
        Equal(SaveResult.Updated, chars.InsertOrUpdate(ch).GetAwaiter().GetResult(), "character async update");
        Equal(ch.CharacterId, chars.LoadBySlot(ch.AccountId, ch.Slot).CharacterId, "active account slot");
        Equal(ch.CharacterId, chars.LoadByName(Names[0]).CharacterId, "name lookup");

        var inventory = new ItemInstanceDAO(CreateContext);
        var traded = inventory.LoadBySlotAndType(ids[0], 2, InventoryType.Main);
        Check(traded != null && traded.Id == Id(8) && traded.EquipmentSerialId == Serial(8),
            "inventory DTO sees exact trade identity");
        Check(inventory.LoadByCharacterId(ids[0]).All(item => item.CharacterId == ids[0]),
            "character inventory ownership filter");
        var scratch = Row(30, 0, 5, 2);
        Check(inventory.InsertOrUpdate(scratch, ids[0]) != null, "synthetic inventory insert");
        scratch.Amount = 3;
        Check(inventory.InsertOrUpdate(scratch, ids[0]) != null, "synthetic inventory update");
        var saved = inventory.LoadById(scratch.Id);
        Check(saved != null && saved.Amount == 3 && saved.EquipmentSerialId == scratch.EquipmentSerialId,
            "roundtrip preserves item serial");
        Equal(DeleteResult.Deleted, inventory.Delete(scratch.Id), "scratch item removed");
        Check(inventory.LoadById(scratch.Id) == null, "removed item absent");
        Pass("Foundation 5 character and inventory DTO persistence without changing conserved trade state");

        using (var context = CreateContext())
        {
            context.Skill.Add(new Skill { SkillVNum = FixtureSkill, Name = "TestKit skill fixture" });
            context.Card.Add(new Card { CardId = FixtureCard, Name = "TestKit card fixture" });
            context.SaveChanges();
        }
        var skills = new CharacterSkillDAO(CreateContext);
        var skill = new CharacterSkillDTO { Id = Id(31), CharacterId = ids[0], SkillVNum = FixtureSkill };
        Check(skills.InsertOrUpdateAsync(skill).GetAwaiter().GetResult() != null, "skill insert");
        skill.IsTattoo = true;
        skill.TattooLevel = 3;
        Check(skills.InsertOrUpdate(skill) != null, "skill update");
        Equal(1, skills.LoadKeysByCharacterId(ids[0]).Count(), "one skill key after update");
        Check(!skills.LoadByCharacterId(ids[1]).Any(), "skills scoped to owner");

        var quicklist = new QuicklistEntryDAO(CreateContext);
        var entry = new QuicklistEntryDTO { Id = Id(32), CharacterId = ids[0], Slot = 1, Q1 = FixtureSkill };
        Check(quicklist.InsertOrUpdate(entry) != null, "quicklist insert");
        entry.Pos = 4;
        Check(quicklist.InsertOrUpdateAsync(entry).GetAwaiter().GetResult() != null, "quicklist update");
        Equal(1, quicklist.LoadKeysByCharacterId(ids[0]).Count(), "one quicklist row after update");
        Check(!quicklist.LoadByCharacterId(ids[1]).Any(), "quicklist owner filter");
        Pass("Foundation 5 skill and quicklist sync/async persistence");

        var bcards = new BCardDAO(CreateContext);
        var skillEffect = new BCardDTO { SkillVNum = FixtureSkill, Type = 118, SubType = 21,
            FirstData = 17, SecondData = -3, ThirdData = 8, IsLevelDivided = true, CastType = 2 };
        var cardEffect = new BCardDTO { CardId = FixtureCard, Type = 62, SubType = 11,
            FirstData = -7, SecondData = 6, ThirdData = 9, IsLevelScaled = true, CastType = 1 };
        Check(bcards.Insert(ref skillEffect) != null && skillEffect.BCardId > 0, "synthetic skill BCard insert");
        Check(bcards.Insert(ref cardEffect) != null && cardEffect.BCardId > 0, "synthetic card BCard insert");
        VerifyFoundation5DaoScenarios();
        Pass("Foundation 5 BCard signed data, subtype, source linkage and scaling flags");
    }

    private static void VerifyFoundation5DaoScenarios()
    {
        var account = new AccountDAO(CreateContext).LoadByName(FixtureAccount);
        Check(account != null && account.Language == "es", "persisted account language");
        Check(PasswordHashService.IsVersionedHash(account.Password) &&
            PasswordHashService.VerifyPassword(account.Password, FixturePassword, true, out bool upgrade) && !upgrade,
            "persisted upgraded credential");
        Equal(2, new GeneralLogDAO(CreateContext).LoadByAccount(account.AccountId).Count(), "persisted audit records");
        Equal(PenaltyType.Warning, new PenaltyLogDAO(CreateContext).LoadByAccount(account.AccountId).Single().Penalty,
            "persisted penalty");
        var ch = new CharacterDAO(CreateContext).LoadById(ids[0]);
        Check(ch != null && ch.Biography == "foundation5-character" && ch.MapX == 12 && ch.MapY == 13,
            "persisted character fields");
        var item = new ItemInstanceDAO(CreateContext).LoadById(Id(8));
        Check(item != null && item.EquipmentSerialId == Serial(8) && item.Amount == 10, "persisted inventory serial");
        var skill = new CharacterSkillDAO(CreateContext).LoadByCharacterId(ids[0]).Single();
        Check(skill.SkillVNum == FixtureSkill && skill.IsTattoo && skill.TattooLevel == 3, "persisted skill fields");
        var entry = new QuicklistEntryDAO(CreateContext).LoadByCharacterId(ids[0]).Single();
        Check(entry.Q1 == FixtureSkill && entry.Pos == 4 && entry.Slot == 1, "persisted quicklist fields");
        var bcards = new BCardDAO(CreateContext);
        var skillEffect = bcards.LoadBySkillVNum(FixtureSkill).Single();
        Check(skillEffect.CardId == null && skillEffect.Type == 118 && skillEffect.SubType == 21 &&
            skillEffect.FirstData == 17 && skillEffect.SecondData == -3 && skillEffect.ThirdData == 8 &&
            skillEffect.IsLevelDivided && !skillEffect.IsLevelScaled && skillEffect.CastType == 2,
            "skill effect roundtrip without interpreting values");
        var cardEffect = bcards.LoadByCardId(FixtureCard).Single();
        Check(cardEffect.SkillVNum == null && cardEffect.Type == 62 && cardEffect.SubType == 11 &&
            cardEffect.FirstData == -7 && cardEffect.SecondData == 6 && cardEffect.ThirdData == 9 &&
            !cardEffect.IsLevelDivided && cardEffect.IsLevelScaled && cardEffect.CastType == 1,
            "card effect roundtrip without interpreting values");
        Pass("Foundation 5 all eight DAO profiles read the persisted fixture through fresh contexts");
    }
}
#endif
