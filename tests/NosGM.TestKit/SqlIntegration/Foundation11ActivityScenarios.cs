#if NET11_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.Data.Entity.Infrastructure;
using System.Linq;
using NosGm.DAL.DAO;
using NosGm.Data;
using NosGm.Data.Enums;
using NosGm.Domain;

internal static partial class TradeSqlIntegration
{
    // Synthetic SQL fixtures only: no game rewards, rates, scripts or tuning data.
    private static readonly DateTime ActivityFixtureDate = new DateTime(2091, 2, 3, 12, 0, 0);

    private static ScriptedInstanceDTO ActivityInstance(string label) => new ScriptedInstanceDTO
    {
        MapId = DefinitionKey, Label = label, Info = "storage fixture", Script = "<fixture />",
        PositionX = 3, PositionY = 4, QuestTimeSpaceId = 123, Type = (ScriptedInstanceType)0
    };

    private static CharacterTimespaceLogDTO ActivityLog(short instance, long score) => new CharacterTimespaceLogDTO
    {
        CharacterId = ids[0], ScriptedInstanceId = instance, Date = ActivityFixtureDate, Score = score
    };

    private static FairyEnchantmentDTO ActivityEffect(Guid serial, byte subtype) => new FairyEnchantmentDTO
    {
        EquipmentSerialId = serial, Type = (BCardType.CardType)200, SubType = subtype,
        FirstData = -7, SecondData = 8, ThirdData = 9
    };

    private static void RunFoundation11ActivityScenarios()
    {
        using var primary = new PlayerDaoScope(CreateContext);
        using var secondary = new PlayerDaoScope(CreateSecondaryDefinitionContext);

        var placement = new MinilandObjectDTO { CharacterId = ids[0], ItemInstanceId = Id(8),
            MapX = 4, MapY = 5, Level1BoxAmount = 1, Level5BoxAmount = 2 };
        Equal(SaveResult.Inserted, primary.MinilandObjects.InsertOrUpdate(ref placement), "Miniland insert");
        Check(placement.MinilandObjectId > 0, "Miniland generated identity");
        placement.MapX = 6;
        Equal(SaveResult.Updated, primary.MinilandObjects.InsertOrUpdateAsync(placement).GetAwaiter().GetResult(),
            "Miniland async update");
        var stolen = new MinilandObjectDTO { MinilandObjectId = placement.MinilandObjectId, CharacterId = ids[1] };
        Equal(SaveResult.Error, primary.MinilandObjects.InsertOrUpdate(ref stolen), "Miniland identity owner");
        var wrongItem = new MinilandObjectDTO { CharacterId = ids[1], ItemInstanceId = Id(8) };
        Equal(SaveResult.Error, primary.MinilandObjects.InsertOrUpdate(ref wrongItem), "Miniland item owner");
        var missing = new MinilandObjectDTO { MinilandObjectId = long.MaxValue, CharacterId = ids[0] };
        Equal(SaveResult.Error, primary.MinilandObjects.InsertOrUpdateAsync(missing).GetAwaiter().GetResult(),
            "Miniland stale identity");
        var invalidPlacement = new MinilandObjectDTO { CharacterId = long.MaxValue };
        Equal(SaveResult.Error, primary.MinilandObjects.InsertOrUpdateAsync(invalidPlacement).GetAwaiter().GetResult(),
            "Miniland FK failure");
        Equal(0L, invalidPlacement.MinilandObjectId, "failed placement does not publish identity");
        var scratch = new MinilandObjectDTO { CharacterId = ids[1], MapX = 1 };
        Equal(SaveResult.Inserted, primary.MinilandObjects.InsertOrUpdateAsync(scratch).GetAwaiter().GetResult(),
            "Miniland async insert");
        Equal(DeleteResult.Deleted, primary.MinilandObjects.DeleteById(scratch.MinilandObjectId),
            "Miniland delete");
        Equal(DeleteResult.NotFound, primary.MinilandObjects.DeleteById(scratch.MinilandObjectId),
            "Miniland missing delete");
        Pass("Foundation 11 Miniland sync/async placement, inventory association and FK failure");

        var game = new MinigameLogDTO { CharacterId = ids[0], Minigame = 1, StartTime = 11,
            EndTime = 22, Score = 33 };
        Equal(SaveResult.Inserted, primary.MinigameLogs.InsertOrUpdate(ref game), "minigame log insert");
        Check(game.MinigameLogId > 0, "minigame generated identity");
        game.Score = 44;
        Equal(SaveResult.Updated, primary.MinigameLogs.InsertOrUpdate(ref game), "minigame log update");
        var stolenGame = new MinigameLogDTO { MinigameLogId = game.MinigameLogId, CharacterId = ids[1], Score = 99 };
        Equal(SaveResult.Error, primary.MinigameLogs.InsertOrUpdate(ref stolenGame), "minigame log owner");
        var invalidGame = new MinigameLogDTO { CharacterId = long.MaxValue };
        Equal(SaveResult.Error, primary.MinigameLogs.InsertOrUpdate(ref invalidGame), "minigame FK failure");
        Equal(0L, invalidGame.MinigameLogId, "failed minigame identity not published");
        Check(primary.MinigameLogs.LoadById(long.MaxValue) == null, "missing minigame log");
        Pass("Foundation 11 minigame log identity and truthful failures");

        var combo = new ComboDTO { SkillVNum = DefinitionKey, Hit = 1, Effect = 2, Animation = 3 };
        Check(primary.Combos.Insert(combo) != null && combo.ComboId > 0, "combo identity");
        primary.Combos.Insert(new List<ComboDTO> { new ComboDTO { SkillVNum = DefinitionKey, Hit = 2, Effect = 3, Animation = 4 } });
        Check(secondary.Combos.Insert(new ComboDTO { SkillVNum = DefinitionKey, Hit = 1, Effect = 2, Animation = 9 }) != null,
            "isolated combo definition");
        try
        {
            primary.Combos.Insert(new List<ComboDTO> {
                new ComboDTO { SkillVNum = DefinitionKey, Hit = 7 },
                new ComboDTO { SkillVNum = short.MaxValue, Hit = 8 } });
            throw new InvalidOperationException("invalid combo batch reported success");
        }
        catch (DbUpdateException) { }
        Equal(2, primary.Combos.LoadBySkillVnum(DefinitionKey).Count(), "combo FK batch rolled back");
        Check(primary.Combos.Insert((ComboDTO)null) == null, "null combo rejected");

        var first = ActivityInstance("instance-one");
        var second = ActivityInstance("instance-two");
        Check(primary.ScriptedInstances.Insert(first) != null && first.ScriptedInstanceId > 0, "instance identity");
        primary.ScriptedInstances.Insert(new List<ScriptedInstanceDTO> { second });
        second = primary.ScriptedInstances.LoadByMap(DefinitionKey).Single(x => x.Label == "instance-two");
        Check(second.ScriptedInstanceId > 0 && first.ScriptedInstanceId != second.ScriptedInstanceId, "distinct instance identity");
        Check(secondary.ScriptedInstances.Insert(ActivityInstance("secondary-instance")) != null, "isolated instance");
        var invalidInstance = ActivityInstance("invalid-instance");
        invalidInstance.MapId = short.MaxValue;
        try
        {
            primary.ScriptedInstances.Insert(new List<ScriptedInstanceDTO> { ActivityInstance("rolled-back-instance"), invalidInstance });
            throw new InvalidOperationException("invalid instance batch reported success");
        }
        catch (DbUpdateException) { }
        Equal(2, primary.ScriptedInstances.LoadByMap(DefinitionKey).Count(), "instance FK batch rolled back");
        Pass("Foundation 11 combo and scripted-instance definition imports, SQL FK rollback and catalog isolation");

        Check(primary.TimeSpaceLogs.GetHighestScoreByScriptedInstanceId(first.ScriptedInstanceId) == null, "empty high score");
        var log = ActivityLog(first.ScriptedInstanceId, 100);
        var otherLog = ActivityLog(second.ScriptedInstanceId, 100);
        Equal(SaveResult.Inserted, primary.TimeSpaceLogs.InsertOrUpdate(log), "first TimeSpace log");
        Equal(SaveResult.Inserted, primary.TimeSpaceLogs.InsertOrUpdate(otherLog), "different instance same historical values");
        Check(log.LogId > 0 && otherLog.LogId > 0 && log.LogId != otherLog.LogId, "real log identity, not character identity");
        var priorId = log.LogId;
        var retry = ActivityLog(first.ScriptedInstanceId, 100);
        retry.IsFailed = true;
        Equal(SaveResult.Updated, primary.TimeSpaceLogs.InsertOrUpdate(retry), "retry updates matching historical key");
        Equal(priorId, retry.LogId, "log key remains stable");
        var wrongLog = ActivityLog(second.ScriptedInstanceId, 100);
        wrongLog.LogId = priorId;
        Equal(SaveResult.Error, primary.TimeSpaceLogs.InsertOrUpdate(wrongLog), "log identity cannot cross instances");
        var append = ActivityLog(first.ScriptedInstanceId, 200);
        Check(primary.TimeSpaceLogs.Insert(append) != null && append.LogId != priorId &&
            primary.TimeSpaceLogs.IdAlreadySet(append.LogId), "append API returns generated SQL key");
        var batch = ActivityLog(second.ScriptedInstanceId, 300);
        var batch2 = ActivityLog(first.ScriptedInstanceId, 150);
        Equal(SaveResult.Inserted, primary.TimeSpaceLogs.InsertOrUpdateFromList(new[] { batch, batch2 }), "atomic log batch");
        Check(batch.LogId > 0 && batch2.LogId > 0, "batch identity publication");
        var incomplete = ActivityLog(second.ScriptedInstanceId, 666);
        Equal(SaveResult.Error, primary.TimeSpaceLogs.InsertOrUpdateFromList(new[] { incomplete, wrongLog }),
            "bad log batch rejected");
        Equal(0L, incomplete.LogId, "failed log batch retains caller identity");
        // Force a genuine SQL failure in a private catalog; keep every existing row and caller identity.
        Execute("CREATE TRIGGER dbo.TestKitFoundation11RejectTimeSpace ON dbo.CharacterTimespaceLog AFTER INSERT AS " +
            "BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM inserted WHERE Score=999) THROW 51000, 'fixture rejection', 1; END");
        try
        {
            var ok = ActivityLog(first.ScriptedInstanceId, 998);
            var bad = ActivityLog(first.ScriptedInstanceId, 999);
            Equal(SaveResult.Error, primary.TimeSpaceLogs.InsertOrUpdateFromList(new[] { ok, bad }), "SQL TimeSpace rollback");
            Check(ok.LogId == 0 && bad.LogId == 0 && primary.TimeSpaceLogs.LoadAll().Count == 5,
                "failed SQL log batch leaves neither rows nor identities");
        }
        finally { Execute("DROP TRIGGER dbo.TestKitFoundation11RejectTimeSpace"); }
        Pass("Foundation 11 TimeSpace true log identities, instance-specific upsert, atomic SQL rollback and high score");

        var raidbox = new RaidboxDTO { OriginalItemVNum = DefinitionKey, OriginalItemDesign = 2,
            ItemGeneratedVNum = DefinitionKey, ItemGeneratedAmount = 3, Probability = 4,
            ItemGeneratedDesign = 5, IsRareRandom = true, MaximumOriginalItemRare = 6, MinimumOriginalItemRare = 1 };
        Check(primary.Raidboxes.Insert(raidbox) != null && raidbox.RaidboxId > 0, "raidbox generated identity");
        Check(primary.Raidboxes.LoadById(raidbox.RaidboxId)?.Probability == 4 &&
            primary.Raidboxes.LoadByItemVNumAndDesign(DefinitionKey, 2).Count() == 1, "raidbox projections");
        var serial = Serial(8);
        var otherSerial = Serial(6);
        var fairy = ActivityEffect(serial, 201);
        Check(primary.FairyEnchantments.InsertOrUpdate(fairy) != null && fairy.FairyEnchantmentId > 0, "fairy generated identity");
        fairy.FirstData = -11;
        var fairy2 = ActivityEffect(serial, 202);
        primary.FairyEnchantments.InsertOrUpdateFromList(new List<FairyEnchantmentDTO> { fairy, fairy2 }, serial);
        Check(fairy2.FairyEnchantmentId > 0, "fairy batch generated identity");
        var uncommitted = ActivityEffect(otherSerial, 203);
        try
        {
            primary.FairyEnchantments.InsertOrUpdateFromList(new List<FairyEnchantmentDTO> { uncommitted, fairy }, otherSerial);
            throw new Exception("cross-equipment fairy batch reported success");
        }
        catch (InvalidOperationException) { }
        Check(uncommitted.FairyEnchantmentId == 0 && !primary.FairyEnchantments.LoadByEquipmentSerialId(otherSerial).Any(),
            "cross-equipment fairy batch atomic");
        var scratchFairy = ActivityEffect(otherSerial, 204);
        Check(primary.FairyEnchantments.InsertOrUpdate(scratchFairy) != null, "scratch fairy effect");
        primary.FairyEnchantments.DeleteByEquipmentSerialId(otherSerial);
        Check(!primary.FairyEnchantments.LoadByEquipmentSerialId(otherSerial).Any(), "fairy scoped delete");
        Pass("Foundation 11 raidbox definition and fairy batch identity; no rewards granted");

        VerifyFoundation11ActivityScenarios();
        var retained = secondary.Combos;
        secondary.Dispose();
        ExpectDisposed(() => retained.LoadAll().ToList(), "disposed activity scope");
    }

    private static void VerifyFoundation11ActivityScenarios()
    {
        using var primary = new PlayerDaoScope(CreateContext);
        using var secondary = new PlayerDaoScope(CreateSecondaryDefinitionContext);
        var placement = primary.MinilandObjects.LoadByCharacterId(ids[0]).Single();
        Check(placement.ItemInstanceId == Id(8) && placement.MapX == 6 && placement.MapY == 5 &&
            placement.Level1BoxAmount == 1 && placement.Level5BoxAmount == 2 &&
            !primary.MinilandObjects.LoadByCharacterId(ids[1]).Any() &&
            !secondary.MinilandObjects.LoadByCharacterId(ids[0]).Any(), "recovered Miniland fields");
        var game = primary.MinigameLogs.LoadByCharacterId(ids[0]).Single();
        Check(game.Score == 44 && game.StartTime == 11 && game.EndTime == 22 && game.Minigame == 1 &&
            primary.MinigameLogs.LoadById(game.MinigameLogId)?.Score == 44 &&
            !primary.MinigameLogs.LoadByCharacterId(ids[1]).Any(), "recovered minigame log");
        var combo = primary.Combos.LoadByVNumHitAndEffect(DefinitionKey, 1, 2).Single();
        Check(combo.Animation == 3 && primary.Combos.LoadBySkillVnum(DefinitionKey).Count() == 2 &&
            primary.Combos.LoadById(DefinitionKey)?.SkillVNum == DefinitionKey &&
            secondary.Combos.LoadBySkillVnum(DefinitionKey).Single().Animation == 9, "recovered scoped combos");
        var instances = primary.ScriptedInstances.LoadByMap(DefinitionKey).ToList();
        var first = instances.Single(x => x.Label == "instance-one");
        var second = instances.Single(x => x.Label == "instance-two");
        Check(instances.Count == 2 && first.Script == "<fixture />" && first.Info == "storage fixture" &&
            first.PositionX == 3 && first.PositionY == 4 && first.QuestTimeSpaceId == 123 &&
            secondary.ScriptedInstances.LoadByMap(DefinitionKey).Single().Label == "secondary-instance", "recovered instances");
        var logs = primary.TimeSpaceLogs.LoadByCharactedId(ids[0]).ToList();
        Check(logs.Count == 5 && logs.Select(x => x.LogId).Distinct().Count() == 5 &&
            logs.Single(x => x.ScriptedInstanceId == first.ScriptedInstanceId && x.Score == 100).IsFailed &&
            !logs.Single(x => x.ScriptedInstanceId == second.ScriptedInstanceId && x.Score == 100).IsFailed &&
            primary.TimeSpaceLogs.GetHighestScoreByScriptedInstanceId(first.ScriptedInstanceId)?.Score == 200 &&
            primary.TimeSpaceLogs.GetHighestScoreByScriptedInstanceId(second.ScriptedInstanceId)?.Score == 300 &&
            !secondary.TimeSpaceLogs.LoadAll().Any(), "recovered TimeSpace scores and keys");
        var raid = primary.Raidboxes.LoadByItemVNum(DefinitionKey).Single();
        Check(raid.ItemGeneratedVNum == DefinitionKey && raid.ItemGeneratedAmount == 3 && raid.Probability == 4 &&
            raid.IsRareRandom && raid.OriginalItemDesign == 2 && raid.ItemGeneratedDesign == 5 &&
            !secondary.Raidboxes.LoadAll().Any(), "recovered raidbox definition");
        var effects = primary.FairyEnchantments.LoadByEquipmentSerialId(Serial(8)).ToList();
        var fairy = effects.Single(x => x.SubType == 201);
        Check(effects.Count == 2 && fairy.FirstData == -11 && fairy.SecondData == 8 && fairy.ThirdData == 9 &&
            !secondary.FairyEnchantments.LoadByEquipmentSerialId(Serial(8)).Any(), "recovered fairy effects");
        Pass("Foundation 11 fresh scopes recover activity definitions, player logs and enchantments");
    }
}
#endif
