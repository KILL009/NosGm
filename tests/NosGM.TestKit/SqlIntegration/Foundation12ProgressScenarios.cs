#if NET11_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NosGm.DAL.DAO;
using NosGm.DAL.EF;
using NosGm.Data;
using NosGm.Data.Enums;
using NosGm.Domain;

internal static partial class TradeSqlIntegration
{
    // Synthetic storage fixtures; not actual gameplay rewards or balance values.
    private static readonly DateTime ProgressFixtureDate = new DateTime(2092, 1, 2);
    private const string ProgressActionKey = "testkit-foundation12";

    private static long ProgressAccount()
    {
        using var context = CreateContext();
        return context.Character.Find(ids[0]).AccountId;
    }

    private static long ProgressOtherAccount()
    {
        using var context = CreateContext();
        return context.Character.Find(ids[1]).AccountId;
    }

    private static BattlePassQuestDTO ProgressQuest(int points) => new BattlePassQuestDTO
    {
        BpQuestType = (BpQuestType)0, BpTimeType = (BpTimeType)0, Amount = 7, Points = points
    };

    private static FishingPositionDto ProgressPosition(short x) => new FishingPositionDto
    {
        MapId = DefinitionKey, MapX = x, MapY = 3, Direction = 2, MinLevel = 4
    };

    private static void RunFoundation12ProgressScenarios()
    {
        using var primary = new PlayerDaoScope(CreateContext);
        using var secondary = new PlayerDaoScope(CreateSecondaryDefinitionContext);
        long account = ProgressAccount();

        Check(!primary.DailyActions.IsAvailable(), "daily actions initially missing");
        Equal(DailyActionClaimResult.StorageUnavailable,
            primary.DailyActions.TryClaim(account, ids[0], ProgressActionKey, ProgressFixtureDate),
            "daily action fails closed without migration");
        var migration = File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AccountDailyAction.sql"));
        Execute(migration);
        Execute(migration);
        using (var context = CreateSecondaryDefinitionContext())
            context.Database.ExecuteSqlCommand(migration);
        Check(primary.DailyActions.IsAvailable() && secondary.DailyActions.IsAvailable(), "daily actions ready");
        Equal(DailyActionClaimResult.Error,
            primary.DailyActions.TryClaim(account, ids[0], new string('x', 65), ProgressFixtureDate),
            "invalid daily key");
        Equal(DailyActionClaimResult.Claimed,
            primary.DailyActions.TryClaim(account, ids[0], "scratch", ProgressFixtureDate),
            "daily claim");
        Check(primary.DailyActions.ReleaseClaim(account, "scratch", ProgressFixtureDate), "daily release");
        Check(!primary.DailyActions.ReleaseClaim(account, "scratch", ProgressFixtureDate), "absent daily release");
        var claims = Race(Enumerable.Range(0, 8).Select(_ => new Func<DailyActionClaimResult>(() =>
            primary.DailyActions.TryClaim(account, ids[0], ProgressActionKey, ProgressFixtureDate))).ToArray());
        Equal(1, claims.Count(x => x == DailyActionClaimResult.Claimed), "one durable daily claim");
        Equal(7, claims.Count(x => x == DailyActionClaimResult.AlreadyClaimed), "duplicate daily claims rejected");
        Equal(DailyActionClaimResult.Claimed,
            secondary.DailyActions.TryClaim(account, null, ProgressActionKey, ProgressFixtureDate),
            "daily claim independent catalog");
        Pass("Foundation 12 real account daily migration, concurrent replay and isolated catalogs");

        var quest = ProgressQuest(11);
        Equal(SaveResult.Inserted, primary.BattlePassQuests.InsertOrUpdate(ref quest), "battle pass quest insert");
        Check(quest.BpQuestId > 0, "battle pass quest identity");
        quest.Points = 12;
        Equal(SaveResult.Updated, primary.BattlePassQuests.InsertOrUpdate(ref quest), "battle pass quest update");
        var otherQuest = ProgressQuest(21);
        primary.BattlePassQuests.Insert(new List<BattlePassQuestDTO> { otherQuest });
        Check(otherQuest.BpQuestId > 0 && otherQuest.BpQuestId != quest.BpQuestId, "quest batch identity");
        var isolatedQuest = ProgressQuest(99);
        Equal(SaveResult.Inserted, secondary.BattlePassQuests.InsertOrUpdate(ref isolatedQuest), "isolated quest");
        var log = new BattlePassAccountLogDTO { AccountId = account, Level = 2, IsPremium = true };
        Equal(SaveResult.Updated, primary.BattlePassLogs.InsertOrUpdateFromList(new[] { log }), "battle pass log insert");
        Check(primary.BattlePassLogs.IdAlreadySet(log.BpAccountLogId), "battle pass log identity");
        log.Level = 3;
        Equal(SaveResult.Updated, primary.BattlePassLogs.InsertOrUpdateFromList(new[] { log }), "battle pass log update");
        var stolenLog = new BattlePassAccountLogDTO { BpAccountLogId = log.BpAccountLogId, AccountId = ProgressOtherAccount() };
        Check(stolenLog.AccountId != account, "distinct account fixture");
        Equal(SaveResult.Error, primary.BattlePassLogs.InsertOrUpdateFromList(new[] { stolenLog }), "log owner mismatch");

        var progress = new BattlePassQuestProgressDTO { AccountId = account, BpQuestId = quest.BpQuestId, Amount = 2 };
        Equal(SaveResult.Updated, primary.BattlePassProgress.InsertOrUpdateFromList(new[] { progress }), "progress insert");
        Check(progress.BpQuestProgressId > 0, "progress identity");
        progress.Amount = 3;
        Equal(SaveResult.Updated, primary.BattlePassProgress.InsertOrUpdateFromList(new[] { progress }), "progress update");
        var reassigned = new BattlePassQuestProgressDTO { BpQuestProgressId = progress.BpQuestProgressId,
            AccountId = account, BpQuestId = otherQuest.BpQuestId };
        Equal(SaveResult.Error, primary.BattlePassProgress.InsertOrUpdateFromList(new[] { reassigned }), "progress quest reassignment");
        var validProgress = new BattlePassQuestProgressDTO { AccountId = account, BpQuestId = otherQuest.BpQuestId, Amount = 4 };
        var badProgress = new BattlePassQuestProgressDTO { AccountId = account, BpQuestId = long.MaxValue, Amount = 5 };
        Equal(SaveResult.Error, primary.BattlePassProgress.InsertOrUpdateFromList(new[] { validProgress, badProgress }),
            "progress FK batch failure");
        Equal(0L, validProgress.BpQuestProgressId, "progress rollback identity");
        Equal(1, primary.BattlePassProgress.LoadByAccountId(account).Count(), "progress FK batch rollback");
        Equal(1, primary.BattlePassProgress.LoadByType((BpTimeType)0).Count(), "progress query by type");
        Equal(DeleteResult.NotFound, primary.BattlePassProgress.Delete(long.MaxValue), "missing progress delete");
        using (var context = CreateContext())
        {
            context.BattlePassPrize.Add(new BattlePassPrize { Level = 2, ItemVNum = DefinitionKey,
                Amount = 1, ItemVNumPremium = DefinitionKey, AmountPremium = 2, IsSpecial = true });
            context.SaveChanges();
        }
        Equal((short)2, primary.BattlePassPrizes.LoadAll().Single().AmountPremium, "prize projection");
        Pass("Foundation 12 battle pass definitions, log ownership, progress FK rollback and prize projection");

        var fish = new CharacterFishDto { CharacterId = ids[0], FishId = DefinitionKey, FishCount = 3, MaxLength = 4 };
        Equal(SaveResult.Inserted, primary.CharacterFish.InsertOrUpdateFromList(new[] { fish }), "fish batch insert");
        Check(fish.Id > 0, "fish identity");
        fish.FishCount = 5;
        Equal(SaveResult.Updated, primary.CharacterFish.InsertOrUpdatesAsync(fish).GetAwaiter().GetResult(), "fish async update");
        var wrongFish = new CharacterFishDto { Id = fish.Id, CharacterId = ids[1], FishId = fish.FishId };
        Equal(SaveResult.Error, primary.CharacterFish.InsertOrUpdates(wrongFish), "fish identity owner");
        var scratchFish = new CharacterFishDto { CharacterId = ids[0], FishId = DefinitionKey, FishCount = 7 };
        var rejectedFish = new CharacterFishDto { CharacterId = ids[0], FishId = DefinitionKey, FishCount = 99 };
        Execute("CREATE TRIGGER dbo.TestKitFoundation12RejectFish ON dbo.CharacterFish AFTER INSERT AS " +
                "BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM inserted WHERE FishCount=99) " +
                "THROW 51012, 'TestKit forced fish write failure', 1; END");
        try
        {
            Equal(SaveResult.Error, primary.CharacterFish.InsertOrUpdateAsync(new[] { scratchFish, rejectedFish })
                .GetAwaiter().GetResult(), "fish async SQL batch failure");
        }
        finally { Execute("DROP TRIGGER dbo.TestKitFoundation12RejectFish"); }
        Equal(0L, scratchFish.Id, "fish batch rollback identity");
        Equal(1, primary.CharacterFish.LoadByCharacterId(ids[0]).Count(), "fish batch SQL rollback");
        var info = new FishingInformationsDto { FishVNum = DefinitionKey, MapId1 = DefinitionKey,
            Probability = 3, MinFishLength = 1.25, MaxFishLength = 2.5, IsFish = true };
        Equal(SaveResult.Inserted, primary.FishingInformations.InsertorUpdate(new List<FishingInformationsDto> { info }),
            "fishing info batch");
        Check(info.Id > 0, "fishing information identity");
        info.Probability = 4;
        Equal(SaveResult.Updated, primary.FishingInformations.InsertOrUpdate(info), "fishing info update");
        var position = ProgressPosition(5);
        Equal(SaveResult.Inserted, primary.FishingPositions.InsertOrUpdate(new List<FishingPositionDto> { position }),
            "fishing position batch");
        position.MapX = 6;
        Equal(SaveResult.Updated, primary.FishingPositions.InsertOrUpdates(position), "fishing position update");
        var invalidPosition = ProgressPosition(7);
        invalidPosition.Id = long.MaxValue;
        var goodPosition = ProgressPosition(8);
        Equal(SaveResult.Error, primary.FishingPositions.InsertOrUpdate(new List<FishingPositionDto> { goodPosition, invalidPosition }),
            "position stale identity rollback");
        Equal(0L, goodPosition.Id, "failed position batch publishes no ID");
        Equal(SaveResult.Inserted, secondary.FishingPositions.InsertOrUpdates(ProgressPosition(9)), "isolated position");
        Pass("Foundation 12 fishing async persistence, actual SQL rollback and scoped definitions");

        var family = primary.Families.LoadAll().Single(x => x.Name == "primary-family");
        var mission = new FamilySkillMissionDTO { FamilyId = family.FamilyId, ItemVNum = DefinitionKey,
            Date = ProgressFixtureDate, CurrentValue = 5, TotalValue = 9 };
        Equal(SaveResult.Inserted, primary.FamilyMissions.InsertOrUpdate(ref mission), "family mission insert");
        Check(mission.FamilySkillMissionId > 0, "family mission identity");
        var retry = new FamilySkillMissionDTO { FamilyId = family.FamilyId, ItemVNum = DefinitionKey,
            Date = ProgressFixtureDate, CurrentValue = 6, TotalValue = 9 };
        Equal(SaveResult.Updated, primary.FamilyMissions.InsertOrUpdate(ref retry), "family mission natural key update");
        Equal(mission.FamilySkillMissionId, retry.FamilySkillMissionId, "family mission preserved key");
        primary.FamilyMissions.DailyReset(retry);
        Equal((short)0, retry.CurrentValue, "existing mission reset rule");
        Equal(DeleteResult.NotFound, primary.FamilyMissions.Delete(short.MaxValue, family.FamilyId), "missing mission delete");
        Pass("Foundation 12 family mission key, reset and identity");
        VerifyFoundation12ProgressScenarios();
        var disposed = new PlayerDaoScope(CreateContext);
        disposed.Dispose();
        try { disposed.FishingPositions.LoadAll().ToList(); throw new InvalidOperationException("disposed scope read"); }
        catch (ObjectDisposedException) { }
    }

    private static void VerifyFoundation12ProgressScenarios()
    {
        using var primary = new PlayerDaoScope(CreateContext);
        using var secondary = new PlayerDaoScope(CreateSecondaryDefinitionContext);
        long account = ProgressAccount();
        Equal(DailyActionClaimResult.AlreadyClaimed,
            primary.DailyActions.TryClaim(account, ids[0], ProgressActionKey, ProgressFixtureDate), "daily claim retained");
        Equal(DailyActionClaimResult.AlreadyClaimed,
            secondary.DailyActions.TryClaim(account, null, ProgressActionKey, ProgressFixtureDate), "secondary daily retained");
        Equal(2, primary.BattlePassQuests.LoadAll().Count(), "quest definitions retained");
        Check(primary.BattlePassQuests.LoadAll().Any(x => x.Points == 12), "updated quest retained");
        Equal(99, secondary.BattlePassQuests.LoadAll().Single().Points, "isolated quest retained");
        Equal((byte)3, primary.BattlePassLogs.LoadAllById(account).Single().Level, "account level retained");
        Equal(3, primary.BattlePassProgress.LoadByAccountId(account).Single().Amount, "progress retained");
        Equal((short)2, primary.BattlePassPrizes.LoadAll().Single().AmountPremium, "prize retained");
        Equal(5, primary.CharacterFish.LoadByCharacterId(ids[0]).Single().FishCount, "fish retained");
        Equal((short)4, primary.FishingInformations.LoadAll().Single().Probability, "fish information retained");
        Equal((short)6, primary.FishingPositions.LoadAll().Single().MapX, "primary position retained");
        Equal((short)9, secondary.FishingPositions.LoadAll().Single().MapX, "secondary position retained");
        var family = primary.Families.LoadAll().Single(x => x.Name == "primary-family");
        var mission = primary.FamilyMissions.LoadByFamilyId(family.FamilyId).Single();
        Equal((short)0, mission.CurrentValue, "mission reset retained");
        Equal(9, mission.TotalValue, "mission total retained");
    }
}
#endif
