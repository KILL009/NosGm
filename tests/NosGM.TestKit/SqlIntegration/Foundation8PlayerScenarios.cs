#if NET11_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.Linq;
using NosGm.DAL.DAO;
using NosGm.Data;
using NosGm.Data.Enums;
using NosGm.Domain;

internal static partial class TradeSqlIntegration
{
    // Synthetic fixtures only. No canonical quest, reward, buff, or pet balance data.
    private const int PlayerQuestKey = 22001;
    private const int RemovedQuestKey = 22002;
    private static readonly DateTime PlayerFixtureDate = new DateTime(2090, 1, 1, 12, 0, 0);

    private static void SeedPlayerQuest(PlayerDaoScope scope, int objective, int reward)
    {
        var quest = new QuestDTO { QuestId = PlayerQuestKey, InfoId = objective,
            LevelMin = 1, LevelMax = 99, IsDaily = true, CanBeDoneOnlyOnce = true, TargetMap = WorldMap };
        Check(scope.Quests.InsertOrUpdate(quest) != null, "quest definition insert");
        Check(scope.Quests.InsertOrUpdate(new QuestDTO { QuestId = RemovedQuestKey, InfoId = 1 }) != null,
            "scratch quest definition insert");
        scope.QuestObjectives.Insert(new List<QuestObjectiveDTO> {
            new QuestObjectiveDTO { QuestId = PlayerQuestKey, ObjectiveIndex = 1, Data = WorldMonster,
                Objective = objective, SpecialData = 2, DropRate = 17 } });
        var rewardDto = new QuestRewardDTO { QuestId = PlayerQuestKey, Amount = reward,
            Data = DefinitionKey, Design = 1, Rarity = 2, Upgrade = 3 };
        Check(scope.QuestRewards.Insert(rewardDto) != null && rewardDto.QuestRewardId > 0,
            "quest reward generated identity");
    }

    private static void AssertPlayerQuest(PlayerDaoScope scope, int objective, int reward, bool changed)
    {
        var quest = scope.Quests.LoadById(PlayerQuestKey);
        Check(quest != null && quest.InfoId == objective && quest.IsDaily && quest.CanBeDoneOnlyOnce &&
            quest.TargetMap == WorldMap && quest.LevelMax == (changed ? 98 : 99),
            "quest definition roundtrip including can-be-done-only-once");
        var obj = scope.QuestObjectives.LoadByQuestId(PlayerQuestKey).Single();
        Check(obj.ObjectiveIndex == 1 && obj.Data == WorldMonster && obj.Objective == objective &&
            obj.SpecialData == 2 && obj.DropRate == 17, "quest objective data");
        var prize = scope.QuestRewards.LoadByQuestId(PlayerQuestKey).Single();
        Check(prize.Amount == reward && prize.Data == DefinitionKey && prize.Design == 1 &&
            prize.Rarity == 2 && prize.Upgrade == 3, "reward definition only, no item grant");
    }

    private static void RunFoundation8PlayerScenarios()
    {
        using var primary = new PlayerDaoScope(CreateContext);
        using var secondary = new PlayerDaoScope(CreateSecondaryDefinitionContext);
        SeedPlayerQuest(primary, 4, 7);
        SeedPlayerQuest(secondary, 9, 11);
        AssertPlayerQuest(primary, 4, 7, false);
        AssertPlayerQuest(secondary, 9, 11, false);
        var quest = primary.Quests.LoadById(PlayerQuestKey);
        quest.LevelMax = 98;
        Check(primary.Quests.InsertOrUpdate(quest) != null, "quest update");
        Equal(DeleteResult.Deleted, primary.Quests.DeleteById(RemovedQuestKey), "delete scratch quest");
        Equal(DeleteResult.NotFound, primary.Quests.DeleteById(RemovedQuestKey), "missing quest");
        try
        {
            primary.Quests.Insert(new List<QuestDTO> {
                new QuestDTO { QuestId = 22003, InfoId = 2 }, null });
            throw new InvalidOperationException("invalid quest import reported success");
        }
        catch (ArgumentException) { }
        Check(primary.Quests.LoadById(22003) == null, "invalid import leaves no partial record");
        Pass("Foundation 8 quest definition, objective and reward scoped roundtrip and atomic import");

        var progress = new CharacterQuestDTO { Id = Id(81), CharacterId = ids[0],
            QuestId = PlayerQuestKey, FirstObjective = 1, SecondObjective = 2, ThirdObjective = 3,
            FourthObjective = 4, FifthObjective = 5, IsMainQuest = true };
        Check(primary.CharacterQuests.InsertOrUpdate(progress) != null, "character quest insert");
        progress.FirstObjective = 6;
        Check(primary.CharacterQuests.InsertOrUpdate(progress) != null, "character quest update");
        Check(primary.CharacterQuests.InsertOrUpdate(new CharacterQuestDTO { Id = progress.Id,
            CharacterId = ids[1], QuestId = PlayerQuestKey }) == null, "quest identity cannot be reassigned");
        var scratch = new CharacterQuestDTO { Id = Id(82), CharacterId = ids[1], QuestId = PlayerQuestKey };
        Check(primary.CharacterQuests.InsertOrUpdate(scratch) != null, "scratch character quest");
        Equal(DeleteResult.Deleted, primary.CharacterQuests.Delete(ids[1], PlayerQuestKey), "EF delete existing progress");
        Equal(DeleteResult.NotFound, primary.CharacterQuests.Delete(ids[1], PlayerQuestKey), "EF delete absent progress");

        var questLog = new QuestLogDTO { CharacterId = ids[0], QuestId = PlayerQuestKey,
            IpAddress = "127.0.0.1", LastDaily = PlayerFixtureDate };
        Equal(SaveResult.Inserted, primary.QuestLogs.InsertOrUpdate(ref questLog), "quest log insert");
        questLog.LastDaily = PlayerFixtureDate.AddDays(1);
        Equal(SaveResult.Updated, primary.QuestLogs.InsertOrUpdate(ref questLog), "quest log update");
        using (var context = CreateContext())
        {
            // EF6 translates captured scalars, not array indexing inside an expression tree.
            long characterId = ids[0];
            var log = context.QuestLog.Single(x => x.CharacterId == characterId && x.QuestId == PlayerQuestKey);
            Check(primary.QuestLogs.LoadById(log.Id).LastDaily == PlayerFixtureDate.AddDays(1),
                "quest log lookup by database identity");
        }
        Pass("Foundation 8 character quest progress, ownership, EF delete and quest log");

        var pet = new MateDTO { CharacterId = ids[0], NpcMonsterVNum = WorldMonster,
            Name = "foundation8-pet", MateType = MateType.Pet, Level = 5, Hp = 70, Mp = 20,
            Loyalty = 80, StarRating = 2, TrainerLevel = 3, Skill1 = 41, Skill2 = 42,
            CurrentEXP = 21, EXPNeeded = 40 };
        Equal(SaveResult.Inserted, primary.Mates.InsertOrUpdate(ref pet), "pet insert");
        Check(pet.MateId > 0, "pet generated identity");
        pet.CurrentEXP = 25;
        pet.IsTeamMember = true;
        Equal(SaveResult.Updated, primary.Mates.InsertOrUpdateAsync(pet).GetAwaiter().GetResult(), "pet async update");
        var partner = new MateDTO { CharacterId = ids[0], NpcMonsterVNum = WorldNpc,
            Name = "foundation8-partner", MateType = MateType.Partner, Level = 6, Hp = 60, Mp = 30 };
        Equal(SaveResult.Inserted, primary.Mates.InsertOrUpdateAsync(partner).GetAwaiter().GetResult(), "partner async insert");
        var stolen = new MateDTO { MateId = pet.MateId, CharacterId = ids[1],
            NpcMonsterVNum = WorldMonster, Name = "invalid owner" };
        Equal(SaveResult.Error, primary.Mates.InsertOrUpdate(ref stolen), "pet cannot change owner through update");

        Guid equipment = Serial(8); // Existing synthetic inventory item; no replacement or grant.
        var skill = primary.PartnerSkills.Insert(new PartnerSkillDTO {
            EquipmentSerialId = equipment, SkillVNum = FixtureSkill, Level = 4 });
        Check(skill != null && skill.PartnerSkillId > 0, "partner skill generated identity");
        var scratchSkill = primary.PartnerSkills.Insert(new PartnerSkillDTO {
            EquipmentSerialId = equipment, SkillVNum = DefinitionKey, Level = 2 });
        Check(scratchSkill != null, "scratch partner skill");
        Equal(DeleteResult.Deleted, primary.PartnerSkills.Remove(scratchSkill.PartnerSkillId), "partner skill delete");
        Equal(DeleteResult.NotFound, primary.PartnerSkills.Remove(scratchSkill.PartnerSkillId), "missing partner skill");
        Pass("Foundation 8 pet and partner sync/async persistence, ownership and equipment serial association");

        var relation = new CharacterRelationDTO { CharacterId = ids[0], RelatedCharacterId = ids[1],
            RelationType = CharacterRelationType.Friend };
        Equal(SaveResult.Inserted, primary.CharacterRelations.InsertOrUpdate(ref relation), "relation insert");
        var relationId = relation.CharacterRelationId;
        relation.RelationType = CharacterRelationType.Blocked;
        Equal(SaveResult.Updated, primary.CharacterRelations.InsertOrUpdate(ref relation), "relation update");
        Equal(relationId, relation.CharacterRelationId, "relation identity unchanged");

        var title = new CharacterTitleDTO { CharacterId = ids[0], TitleVnum = 22001, Stat = 1 };
        Equal(SaveResult.Inserted, primary.CharacterTitles.InsertOrUpdate(ref title), "title insert");
        title.Stat = 2;
        Check(primary.CharacterTitles.InsertOrUpdateAsync(title).GetAwaiter().GetResult()?.Stat == 2,
            "title async update");
        var invalidTitle = new CharacterTitleDTO { CharacterTitleId = title.CharacterTitleId,
            CharacterId = ids[1], TitleVnum = title.TitleVnum, Stat = 3 };
        Check(primary.CharacterTitles.InsertOrUpdateAsync(invalidTitle).GetAwaiter().GetResult() == null,
            "title cannot change owner through update");
        Pass("Foundation 8 relation natural-key update and title ownership");

        var buff = new StaticBuffDTO { CharacterId = ids[0], CardId = FixtureCard, RemainingTime = 100 };
        Equal(SaveResult.Inserted, primary.StaticBuffs.InsertOrUpdate(ref buff), "static buff insert");
        long buffId = buff.StaticBuffId;
        buff.RemainingTime = 77;
        Equal(SaveResult.Updated, primary.StaticBuffs.InsertOrUpdateAsync(buff).GetAwaiter().GetResult(),
            "static buff async update");
        Check(primary.StaticBuffs.LoadById(buffId)?.RemainingTime == 77, "static buff stable identity");
        var invalidBuff = new StaticBuffDTO { CharacterId = ids[0], CardId = short.MaxValue, RemainingTime = 99 };
        Equal(SaveResult.Error, primary.StaticBuffs.InsertOrUpdateAsync(invalidBuff).GetAwaiter().GetResult(),
            "invalid card fails instead of reporting inserted");
        invalidBuff = new StaticBuffDTO { CharacterId = long.MaxValue, CardId = FixtureCard, RemainingTime = 99 };
        Equal(SaveResult.Error, primary.StaticBuffs.InsertOrUpdate(ref invalidBuff),
            "invalid character fails instead of reporting inserted");

        var bonus = new StaticBonusDTO { CharacterId = ids[0], StaticBonusType = StaticBonusType.BackPack,
            DateEnd = PlayerFixtureDate };
        Equal(SaveResult.Inserted, primary.StaticBonuses.InsertOrUpdate(ref bonus), "static bonus insert");
        long bonusId = bonus.StaticBonusId;
        bonus.DateEnd = PlayerFixtureDate.AddDays(1);
        Equal(SaveResult.Updated, primary.StaticBonuses.InsertOrUpdateAsync(bonus).GetAwaiter().GetResult(),
            "static bonus async update");
        Check(primary.StaticBonuses.LoadById(bonusId)?.DateEnd == PlayerFixtureDate.AddDays(1),
            "static bonus stable identity");
        var expired = new StaticBonusDTO { CharacterId = ids[0], StaticBonusType = StaticBonusType.PetBasket,
            DateEnd = new DateTime(2000, 1, 1) };
        Equal(SaveResult.Inserted, primary.StaticBonuses.InsertOrUpdate(ref expired), "expired bonus fixture");
        Check(primary.StaticBonuses.LoadByCharacterId(ids[0]).Count() == 1, "expiry filter preserved");
        Check(primary.StaticBonuses.LoadTypeByCharacterId(ids[0]).Count() == 2, "type projection preserves history");
        primary.StaticBonuses.Delete((short)StaticBonusType.PetBasket, ids[0]);
        var badBonus = new StaticBonusDTO { CharacterId = long.MaxValue, StaticBonusType = StaticBonusType.BackPack,
            DateEnd = PlayerFixtureDate };
        Equal(SaveResult.Error, primary.StaticBonuses.InsertOrUpdateAsync(badBonus).GetAwaiter().GetResult(),
            "invalid bonus fails honestly");
        var outcomes = Race<SaveResult>(
            () => { var row = new StaticBuffDTO { CharacterId = ids[1], CardId = FixtureCard,
                RemainingTime = 20 }; return primary.StaticBuffs.InsertOrUpdate(ref row); },
            () => { var row = new StaticBuffDTO { CharacterId = ids[1], CardId = FixtureCard,
                RemainingTime = 21 }; return primary.StaticBuffs.InsertOrUpdate(ref row); });
        Equal(1, outcomes.Count(x => x == SaveResult.Inserted), "static buff concurrent natural-key insert");
        Check(outcomes.All(x => x == SaveResult.Inserted || x == SaveResult.Updated || x == SaveResult.Error),
            "static buff concurrent outcomes");
        Equal(1, primary.StaticBuffs.LoadByCharacterId(ids[1]).Count(), "single durable concurrent buff");
        Pass("Foundation 8 static buffs/bonuses, expiry, async, constraints and natural-key race");

        VerifyFoundation8PlayerScenarios();
        var retained = secondary.Mates;
        secondary.Dispose();
        ExpectDisposed(() => retained.LoadByCharacterId(ids[0]).ToList(), "disposed player scope");
    }

    private static void VerifyFoundation8PlayerScenarios()
    {
        using var primary = new PlayerDaoScope(CreateContext);
        using var secondary = new PlayerDaoScope(CreateSecondaryDefinitionContext);
        AssertPlayerQuest(primary, 4, 7, true);
        AssertPlayerQuest(secondary, 9, 11, false);
        Check(primary.Quests.LoadById(RemovedQuestKey) == null &&
            secondary.Quests.LoadById(RemovedQuestKey) != null && primary.Quests.LoadById(22003) == null,
            "quest deletion and failed import remain isolated");
        var progress = primary.CharacterQuests.LoadByCharacterId(ids[0]).Single();
        Check(progress.Id == Id(81) && progress.FirstObjective == 6 && progress.SecondObjective == 2 &&
            progress.ThirdObjective == 3 && progress.FourthObjective == 4 && progress.FifthObjective == 5 &&
            progress.IsMainQuest, "recovered progress fields");
        Check(primary.CharacterQuests.LoadKeysByCharacterId(ids[0]).Single() == progress.Id &&
            !primary.CharacterQuests.LoadByCharacterId(ids[1]).Any(), "recovered key and absent scratch progress");
        Check(primary.QuestLogs.LoadByCharacterId(ids[0]).Single().LastDaily == PlayerFixtureDate.AddDays(1),
            "recovered quest log");
        var mates = primary.Mates.LoadByCharacterId(ids[0]).ToList();
        Equal(2, mates.Count, "recovered pet and partner");
        var pet = mates.Single(x => x.MateType == MateType.Pet);
        Check(pet.CurrentEXP == 25 && pet.EXPNeeded == 40 && pet.IsTeamMember && pet.StarRating == 2 &&
            pet.TrainerLevel == 3 && pet.Skill1 == 41 && pet.Skill2 == 42 && pet.Name == "foundation8-pet",
            "recovered pet progression");
        Check(!primary.Mates.LoadByCharacterId(ids[1]).Any(), "failed ownership change");
        var skill = primary.PartnerSkills.LoadByEquipmentSerialId(Serial(8)).Single();
        Check(skill.SkillVNum == FixtureSkill && skill.Level == 4, "recovered partner skill");
        var relation = primary.CharacterRelations.LoadAll().Single();
        Check(relation.CharacterId == ids[0] && relation.RelatedCharacterId == ids[1] &&
            relation.RelationType == CharacterRelationType.Blocked &&
            primary.CharacterRelations.LoadById(relation.CharacterRelationId) != null, "recovered directional relation");
        Check(primary.CharacterTitles.LoadByCharacterId(ids[0]).Single().Stat == 2 &&
            !primary.CharacterTitles.LoadByCharacterId(ids[1]).Any(), "recovered title ownership");
        Check(primary.StaticBuffs.LoadByCharacterId(ids[0]).Single().RemainingTime == 77 &&
            primary.StaticBuffs.LoadByTypeCharacterId(ids[0]).Single() == FixtureCard &&
            primary.StaticBuffs.LoadByCharacterId(ids[1]).Count() == 1, "recovered buffs without duplicates");
        Check(primary.StaticBonuses.LoadByCharacterId(ids[0]).Single().DateEnd == PlayerFixtureDate.AddDays(1) &&
            primary.StaticBonuses.LoadTypeByCharacterId(ids[0]).Count() == 1, "recovered bonus and deletion");

        Check(!secondary.CharacterQuests.LoadByCharacterId(ids[0]).Any() &&
            !secondary.QuestLogs.LoadByCharacterId(ids[0]).Any() &&
            !secondary.Mates.LoadByCharacterId(ids[0]).Any() &&
            !secondary.PartnerSkills.LoadByEquipmentSerialId(Serial(8)).Any() &&
            !secondary.CharacterRelations.LoadAll().Any() &&
            !secondary.CharacterTitles.LoadByCharacterId(ids[0]).Any() &&
            !secondary.StaticBuffs.LoadByCharacterId(ids[0]).Any() &&
            !secondary.StaticBonuses.LoadByCharacterId(ids[0]).Any(), "player data never crosses catalog");
        Pass("Foundation 8 fresh player scopes recover fields, ownership and catalog isolation");
    }
}
#endif
