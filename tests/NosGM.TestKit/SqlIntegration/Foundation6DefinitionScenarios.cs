#if NET11_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Threading;
using Microsoft.Data.SqlClient;
using NosGm.DAL.DAO;
using NosGm.DAL.EF;
using NosGm.Data;
using NosGm.Data.Enums;
using NosGm.Domain;

internal static partial class TradeSqlIntegration
{
    // All identifiers, map bytes, timings and BCard values below are invented SQL
    // test fixtures. They must never be imported as game definitions.
    private const short DefinitionKey = 20001;
    private const short DefinitionExtraKey = 20002;
    private const short DefinitionRejectedKey = 20003;
    private static string DefinitionDatabase => database + "_Definitions";

    private static NosGmContext CreateSecondaryDefinitionContext()
    {
        // The primary connection was already checked against the hosted runner's
        // validated unique instance and GUID token. Only its catalog is changed.
        var builder = new SqlConnectionStringBuilder(connection) { InitialCatalog = DefinitionDatabase };
        return new NosGmContext(new SqlConnection(builder.ConnectionString));
    }

    private static void CreateSecondaryDefinitionDatabase()
    {
        using var context = CreateSecondaryDefinitionContext();
        Check(!context.Database.Exists(), "secondary database must be fresh");
        var expected = new SqlConnectionStringBuilder(connection) { InitialCatalog = DefinitionDatabase };
        var actual = new SqlConnectionStringBuilder(context.Database.Connection.ConnectionString);
        Check(actual.EquivalentTo(expected), "secondary EF connection uses the same private instance");
        ((IObjectContextAdapter)context).ObjectContext.CreateDatabase();
        Check(context.Database.Exists(), "secondary private EF schema created");
    }

    private static void SeedDefinitions(DefinitionDaoScope scope, string marker, byte mapByte)
    {
        // Preserve the catalog marker as the width. Two rows distinguish X from Y.
        var grid = new byte[4 + 2 * mapByte];
        grid[0] = mapByte;
        grid[2] = 2;
        grid[4 + 2] = 1; // blocked (2, 0)
        grid[4 + mapByte + 1] = 19;
        var map = new MapDTO { MapId = DefinitionKey, GridMapId = DefinitionKey, Name = marker + "-map",
            Data = grid };
        Check(scope.Maps.Insert(map) != null, "map insert");
        map.Data[0] = 99;
        map.Name = "mutated input";
        var item = new ItemDTO { VNum = DefinitionKey, Name = marker + "-item",
            Type = InventoryType.Main, ItemType = ItemType.Main, IsTradable = true };
        Check(scope.Items.Insert(item) != null, "item insert");
        item.Name = "mutated input";
        var skill = new SkillDTO { SkillVNum = DefinitionKey, Name = marker + "-skill", Cooldown = 7 };
        Check(scope.Skills.Insert(skill) != null, "skill insert");
        skill.Name = "mutated input";
        var card = new CardDTO { CardId = DefinitionKey, Name = marker + "-card", Duration = 12 };
        Check(scope.Cards.Insert(ref card) != null, "card insert");
        card.Name = "mutated input";
        var effect = new BCardDTO { SkillVNum = DefinitionKey, Type = 200, SubType = 201,
            FirstData = mapByte, SecondData = -2, IsLevelDivided = true };
        Check(scope.BCards.Insert(ref effect) != null, "synthetic definition effect insert");
        AssertDefinitionNames(scope, marker, mapByte, marker + "-skill", marker + "-card");
    }

    private static void AssertDefinitionNames(DefinitionDaoScope scope, string marker, byte mapByte,
        string skillName, string cardName)
    {
        var map = scope.Maps.LoadById(DefinitionKey);
        Check(map != null && map.Name == marker + "-map" && map.Data[0] == mapByte,
            "scoped map name and bytes");
        Check(scope.Items.LoadById(DefinitionKey)?.Name == marker + "-item", "scoped item name");
        Check(scope.Skills.LoadById(DefinitionKey)?.Name == skillName, "scoped skill name");
        Check(scope.Cards.LoadById(DefinitionKey)?.Name == cardName, "scoped card name");
        var effect = scope.BCards.LoadBySkillVNum(DefinitionKey).Single();
        Check(effect.FirstData == mapByte && effect.Type == 200 && effect.SubType == 201 &&
            effect.SecondData == -2 && effect.IsLevelDivided, "effect scoped to its real database");
    }

    private static void ExpectDisposed(Action action, string label)
    {
        try { action(); }
        catch (ObjectDisposedException) { return; }
        throw new InvalidOperationException("Expected ObjectDisposedException: " + label);
    }

    private static void RunFoundation6DefinitionScenarios()
    {
        CreateSecondaryDefinitionDatabase();
        int primaryContexts = 0;
        int secondaryContexts = 0;
        using var primary = new DefinitionDaoScope(() =>
        {
            Interlocked.Increment(ref primaryContexts);
            return CreateContext();
        });
        using var secondary = new DefinitionDaoScope(() =>
        {
            Interlocked.Increment(ref secondaryContexts);
            return CreateSecondaryDefinitionContext();
        });
        SeedDefinitions(primary, "primary", 11);
        SeedDefinitions(secondary, "secondary", 22);

        // Equal IDs across two distinct SQL catalogs and independent cache counters.
        primary.InvalidateCaches();
        secondary.InvalidateCaches();
        Equal(0L, primary.Maps.GetCacheStatistics().StoredItems, "primary empty cache after invalidation");
        Equal(0L, secondary.Maps.GetCacheStatistics().StoredItems, "secondary empty cache after invalidation");
        int before = primaryContexts;
        int secondaryBefore = secondaryContexts;
        var readers = Race(Enumerable.Range(0, 8).Select(_ => new Func<MapDTO>(() =>
            primary.Maps.LoadById(DefinitionKey))).ToArray());
        Equal(before + 1, primaryContexts, "eight same-key misses use one SQL load");
        Equal(secondaryBefore, secondaryContexts, "primary readers never call secondary context factory");
        Check(readers.All(x => x != null && x.Data[0] == 11 && x.Name == "primary-map"),
            "concurrent map reads return consistent payload");
        readers[0].Data[0] = 44;
        readers[0].Name = "mutated reader";
        Check(readers.Skip(1).All(x => x.Data[0] == 11 && x.Name == "primary-map"), "readers have deep copies");
        AssertDefinitionNames(secondary, "secondary", 22, "secondary-skill", "secondary-card");
        AssertDefinitionNames(primary, "primary", 11, "primary-skill", "primary-card");
        Check(primary.Maps.GetCacheStatistics().CacheHits >= 7, "cache hit statistics");
        Pass("Foundation 6 two private SQL catalogs, same IDs, single-flight map load and independent caches");

        // Full snapshots are defensive copies, including byte arrays, and a warm
        // load does not create any SQL context. BCard remains uncached as before.
        primary.Maps.LoadAll().Single(x => x.MapId == DefinitionKey).Data[0] = 90;
        primary.Items.LoadAll().Single(x => x.VNum == DefinitionKey).Name = "mutated item";
        primary.Skills.LoadAll().Single(x => x.SkillVNum == DefinitionKey).Name = "mutated skill";
        primary.Cards.LoadAll().Single(x => x.CardId == DefinitionKey).Name = "mutated card";
        before = primaryContexts;
        Check(primary.Maps.LoadAll().Single(x => x.MapId == DefinitionKey).Data[0] == 11, "bulk map copy");
        Check(primary.Items.LoadAll().Single(x => x.VNum == DefinitionKey).Name == "primary-item", "bulk item copy");
        Check(primary.Skills.LoadAll().Single(x => x.SkillVNum == DefinitionKey).Name == "primary-skill", "bulk skill copy");
        Check(primary.Cards.LoadAll().Single(x => x.CardId == DefinitionKey).Name == "primary-card", "bulk card copy");
        Equal(before, primaryContexts, "all four warmed full snapshots avoid SQL");
        Check(primary.Maps.GetCacheStatistics().BulkCacheHits > 0, "bulk cache counters");

        // Import maps/items through the actual bulk DAO paths; cached full snapshots
        // must include new rows on the next load.
        primary.Maps.Insert(new List<MapDTO> { new MapDTO { MapId = DefinitionExtraKey,
            GridMapId = DefinitionExtraKey, Name = "primary-map-extra", Data = new byte[] { 1 } } });
        primary.Items.Insert(new[] { new ItemDTO { VNum = DefinitionExtraKey, Name = "primary-item-extra",
            Type = InventoryType.Main, ItemType = ItemType.Main } });
        Check(primary.Maps.LoadAll().Any(x => x.MapId == DefinitionExtraKey), "map bulk invalidation");
        Check(primary.Items.LoadAll().Any(x => x.VNum == DefinitionExtraKey), "item bulk invalidation");
        Check(primary.Items.FindByName("primary-item-extra").Single().VNum == DefinitionExtraKey,
            "actual item name query uses the correct database");
        Check(!secondary.Items.FindByName("primary-item-extra").Any(), "item name query stays isolated");
        var skill = primary.Skills.LoadById(DefinitionKey);
        skill.Name = "primary-skill-batch";
        var card = primary.Cards.LoadById(DefinitionKey);
        card.Name = "primary-card-batch";
        before = primaryContexts;
        primary.Skills.Insert(new List<SkillDTO> { skill, new SkillDTO { SkillVNum = DefinitionExtraKey,
            Name = "primary-skill-extra" } });
        primary.Cards.Insert(new List<CardDTO> { card, new CardDTO { CardId = DefinitionExtraKey,
            Name = "primary-card-extra" } });
        Equal(before + 2, primaryContexts, "each definition batch uses exactly one SQL context");
        Check(primary.Skills.LoadAll().Single(x => x.SkillVNum == DefinitionKey).Name == "primary-skill-batch",
            "skill batch update reflected in full cache");
        Check(primary.Cards.LoadAll().Single(x => x.CardId == DefinitionKey).Name == "primary-card-batch",
            "card batch update reflected in full cache");
        Check(primary.Skills.LoadAll().Any(x => x.SkillVNum == DefinitionExtraKey), "skill batch insert");
        Check(primary.Cards.LoadAll().Any(x => x.CardId == DefinitionExtraKey), "card batch insert");
        var cardUpdate = primary.Cards.LoadById(DefinitionKey);
        cardUpdate.Duration = 33;
        Equal(SaveResult.Updated, primary.Cards.InsertOrUpdate(cardUpdate), "single card update after full load");
        Equal(33, primary.Cards.LoadAll().Single(x => x.CardId == DefinitionKey).Duration, "full cache sees card update");
        Pass("Foundation 6 defensive full snapshots and committed map/item/skill/card batch invalidation");

        // Real SQL errors, not mocked failures. The whole batch must roll back, and
        // the old cache must remain valid without a premature full reload.
        Execute("CREATE TRIGGER dbo.TestKitFoundation6RejectSkill ON dbo.Skill AFTER INSERT, UPDATE AS " +
            "BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM inserted WHERE Name=N'fixture-rejected') " +
            "THROW 51001, 'Synthetic fixture skill rejection', 1; END");
        try
        {
            long reloads = primary.Skills.GetCacheStatistics().FullReloads;
            var changed = primary.Skills.LoadById(DefinitionKey);
            changed.Name = "must-not-persist";
            bool failed = false;
            try
            {
                primary.Skills.Insert(new List<SkillDTO> { changed,
                    new SkillDTO { SkillVNum = DefinitionRejectedKey, Name = "fixture-rejected" } });
            }
            catch (DbUpdateException) { failed = true; }
            Check(failed, "SQL skill fault reaches caller");
            Check(primary.Skills.LoadAll().Single(x => x.SkillVNum == DefinitionKey).Name == "primary-skill-batch",
                "failed skill batch preserves cached old name");
            Equal(reloads, primary.Skills.GetCacheStatistics().FullReloads, "failed skill batch does not reload cache");
            using var context = CreateContext();
            Check(context.Skill.Find(DefinitionKey).Name == "primary-skill-batch" &&
                context.Skill.Find(DefinitionRejectedKey) == null, "failed skill batch rolled back in SQL");
        }
        finally { Execute("DROP TRIGGER dbo.TestKitFoundation6RejectSkill"); }

        Execute("CREATE TRIGGER dbo.TestKitFoundation6RejectCard ON dbo.Card AFTER INSERT, UPDATE AS " +
            "BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM inserted WHERE Name=N'fixture-rejected') " +
            "THROW 51002, 'Synthetic fixture card rejection', 1; END");
        try
        {
            long reloads = primary.Cards.GetCacheStatistics().FullReloads;
            var changed = primary.Cards.LoadById(DefinitionKey);
            changed.Name = "must-not-persist";
            bool failed = false;
            try
            {
                primary.Cards.Insert(new List<CardDTO> { changed,
                    new CardDTO { CardId = DefinitionRejectedKey, Name = "fixture-rejected" } });
            }
            catch (DbUpdateException) { failed = true; }
            Check(failed, "SQL card fault reaches caller");
            Check(primary.Cards.LoadAll().Single(x => x.CardId == DefinitionKey).Name == "primary-card-batch",
                "failed card batch preserves cached old name");
            Equal(reloads, primary.Cards.GetCacheStatistics().FullReloads, "failed card batch does not reload cache");
            using var context = CreateContext();
            Check(context.Card.Find(DefinitionKey).Name == "primary-card-batch" &&
                context.Card.Find(DefinitionRejectedKey) == null, "failed card batch rolled back in SQL");
        }
        finally { Execute("DROP TRIGGER dbo.TestKitFoundation6RejectCard"); }
        Pass("Foundation 6 real SQL skill/card batch rollback without publishing failed definitions");

        // Concurrent writes to the same scope must not publish an older snapshot after
        // a newer commit. Compare actual SQL with cache before the deterministic reset.
        var one = primary.Skills.LoadById(DefinitionKey);
        var two = one.Clone();
        one.Name = "skill-race-one";
        two.Name = "skill-race-two";
        var outcomes = Race<SaveResult>(() => primary.Skills.InsertOrUpdate(one),
            () => primary.Skills.InsertOrUpdate(two));
        Check(outcomes.All(x => x == SaveResult.Updated), "concurrent skill saves succeed");
        using (var context = CreateContext())
        {
            Equal(context.Skill.Find(DefinitionKey).Name, primary.Skills.LoadById(DefinitionKey).Name,
                "cache agrees with last SQL commit");
            // External writers are supported by explicit scope invalidation, not global
            // synchronization or implicit cross-database sharing.
            var external = context.Skill.Find(DefinitionKey);
            external.Name = "primary-skill-final";
            context.SaveChanges();
        }
        primary.InvalidateCaches();
        Check(primary.Skills.LoadById(DefinitionKey)?.Name == "primary-skill-final", "explicit reload of external change");
        AssertDefinitionNames(secondary, "secondary", 22, "secondary-skill", "secondary-card");

        // Closing one scope must invalidate its lifetime and leave the other untouched.
        var retainedMap = secondary.Maps;
        secondary.Dispose();
        secondary.Dispose();
        ExpectDisposed(() => retainedMap.LoadById(DefinitionKey), "retained map after scope dispose");
        ExpectDisposed(() => secondary.Items.GetCacheStatistics(), "disposed cache statistics");
        ExpectDisposed(() => secondary.InvalidateCaches(), "disposed scope invalidation");
        ExpectDisposed(() => secondary.BCards.LoadBySkillVNum(DefinitionKey).ToList(), "disposed BCard factory");
        AssertDefinitionNames(primary, "primary", 11, "primary-skill-final", "primary-card-batch");
        using var reopened = new DefinitionDaoScope(CreateSecondaryDefinitionContext);
        AssertDefinitionNames(reopened, "secondary", 22, "secondary-skill", "secondary-card");
        Pass("Foundation 6 serialized publication, explicit external invalidation and idempotent scoped disposal");
        VerifyFoundation6DefinitionScenarios();
    }

    private static void VerifyFoundation6DefinitionScenarios()
    {
        using var primary = new DefinitionDaoScope(CreateContext);
        using var secondary = new DefinitionDaoScope(CreateSecondaryDefinitionContext);
        AssertDefinitionNames(primary, "primary", 11, "primary-skill-final", "primary-card-batch");
        AssertDefinitionNames(secondary, "secondary", 22, "secondary-skill", "secondary-card");
        Check(primary.Maps.LoadById(DefinitionExtraKey)?.Name == "primary-map-extra", "recovered map import");
        Check(primary.Items.LoadById(DefinitionExtraKey)?.Name == "primary-item-extra", "recovered item import");
        Check(primary.Skills.LoadById(DefinitionExtraKey)?.Name == "primary-skill-extra", "recovered skill import");
        Check(primary.Cards.LoadById(DefinitionExtraKey)?.Name == "primary-card-extra", "recovered card import");
        Equal(33, primary.Cards.LoadById(DefinitionKey).Duration, "recovered card update");
        Equal(12, secondary.Cards.LoadById(DefinitionKey).Duration, "secondary card unchanged");
        Check(primary.Skills.LoadById(DefinitionRejectedKey) == null && primary.Cards.LoadById(DefinitionRejectedKey) == null,
            "failed definitions remain absent");
        Check(secondary.Maps.LoadById(DefinitionExtraKey) == null && secondary.Items.LoadById(DefinitionExtraKey) == null &&
            secondary.Skills.LoadById(DefinitionExtraKey) == null && secondary.Cards.LoadById(DefinitionExtraKey) == null,
            "primary imports never appear in secondary database");
        Pass("Foundation 6 fresh scopes read independent durable definitions and effects");
    }
}
#endif
