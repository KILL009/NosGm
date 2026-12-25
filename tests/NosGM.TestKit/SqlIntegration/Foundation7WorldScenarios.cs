#if NET11_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Threading;
using NosGm.DAL.DAO;
using NosGm.DAL.EF;
using NosGm.Data;
using NosGm.Data.Enums;
using NosGm.Domain;

internal static partial class TradeSqlIntegration
{
    // Test-only identifiers, positions, stats, rates and values. Not game data.
    private const short WorldMap = 21001;
    private const short WorldMonster = 21001;
    private const short WorldNpc = 21002;
    private const int WorldSpawn = 21001;
    private const int WorldNpcSpawn = 21001;
    private const long WorldRespawnType = 21001;

    private static void SeedWorld(DefinitionDaoScope scope, string marker, short x)
    {
        Check(scope.Maps.Insert(new MapDTO { MapId = WorldMap, GridMapId = WorldMap, Name = marker + "-world",
            Data = new byte[] { 1, 2 } }) != null, "world fixture map");
        var monster = new NpcMonsterDTO { NpcMonsterVNum = WorldMonster, Name = marker + "-monster",
            Level = 7, MaxHP = 100 + x, MaxMP = 20, IsHostile = true };
        Check(scope.NpcMonsters.Insert(monster) != null, "monster definition insert");
        monster.Name = "mutated caller";
        Check(scope.NpcMonsters.LoadByVNum(WorldMonster)?.Name == marker + "-monster", "definition input cloned");
        scope.NpcMonsters.Insert(new List<NpcMonsterDTO> { new NpcMonsterDTO {
            NpcMonsterVNum = WorldNpc, Name = marker + "-npc", Level = 2, MaxHP = 40, MaxMP = 20 } });
        Check(scope.NpcMonsters.LoadAll().Any(n => n.NpcMonsterVNum == WorldNpc), "NPC bulk insert");

        var spawn = new MapMonsterDTO { MapMonsterId = WorldSpawn, MapId = WorldMap,
            MonsterVNum = WorldMonster, MapX = x, MapY = 9, Name = marker + "-spawn", IsMoving = true };
        Check(scope.MapMonsters.Insert(spawn) != null, "monster spawn insert");
        var npc = new MapNpcDTO { MapNpcId = WorldNpcSpawn, MapId = WorldMap,
            NpcVNum = WorldNpc, MapX = x, MapY = 10, Name = marker + "-placed-npc", Say = "fixture" };
        Check(scope.MapNpcs.Insert(npc) != null, "NPC spawn insert");

        var skill = new NpcMonsterSkillDTO { NpcMonsterVNum = WorldMonster, SkillVNum = DefinitionKey, Rate = x };
        Check(scope.NpcMonsterSkills.Insert(ref skill) != null && skill.NpcMonsterSkillId > 0,
            "monster skill association");
        var effect = new BCardDTO { NpcMonsterVNum = WorldMonster, Type = 200, SubType = 202,
            FirstData = x, SecondData = -2, ThirdData = 3 };
        Check(scope.BCards.Insert(ref effect) != null, "monster effect fixture");

        var respawnType = new RespawnMapTypeDTO { RespawnMapTypeId = WorldRespawnType, DefaultMapId = WorldMap,
            DefaultX = x, DefaultY = 8, Name = marker + "-respawn" };
        Equal(SaveResult.Inserted, scope.RespawnMapTypes.InsertOrUpdate(ref respawnType), "respawn definition insert");
        var type = new MapTypeDTO { MapTypeName = marker + "-type", PotionDelay = x,
            RespawnMapTypeId = WorldRespawnType, ReturnMapTypeId = WorldRespawnType };
        Check(scope.MapTypes.Insert(ref type) != null && type.MapTypeId > 0, "map type generated key");
        scope.MapTypeMaps.Insert(new List<MapTypeMapDTO> { new MapTypeMapDTO {
            MapId = WorldMap, MapTypeId = type.MapTypeId } });

        var portal = new PortalDTO { SourceMapId = WorldMap, DestinationMapId = DefinitionKey,
            SourceX = x, SourceY = 3, DestinationX = 4, DestinationY = 5, Type = 1,
            RequiredItem = DefinitionKey, RequiredClass = 2, LevelRequired = 6, NomeOggetto = marker + "-portal" };
        Check(scope.Portals.Insert(portal) != null && portal.PortalId > 0, "portal insert");
        scope.Portals.Insert(new List<PortalDTO> { new PortalDTO { SourceMapId = DefinitionKey,
            DestinationMapId = WorldMap, SourceX = 2, DestinationX = x } });
        var teleporter = new TeleporterDTO { MapNpcId = WorldNpcSpawn, MapId = DefinitionKey,
            MapX = x, MapY = 4, Index = 1, Type = TeleporterType.TeleportOnOtherMap };
        Check(scope.Teleporters.Insert(teleporter) != null && teleporter.TeleporterId > 0,
            "teleporter insert");
        Equal(TeleporterType.TeleportOnOtherMap, scope.Teleporters.LoadById(teleporter.TeleporterId).Type,
            "teleporter nondefault type roundtrip");

        var drop = new DropDTO { ItemVNum = DefinitionKey, Amount = x, DropChance = 123,
            MonsterVNum = WorldMonster };
        Check(scope.Drops.Insert(drop) != null && drop.DropId > 0, "single drop insert copies DTO");
        scope.Drops.Insert(new List<DropDTO> {
            new DropDTO { ItemVNum = DefinitionKey, Amount = 2, DropChance = 456, MapTypeId = type.MapTypeId },
            new DropDTO { ItemVNum = DefinitionKey, Amount = 3, DropChance = 789 },
            new DropDTO { ItemVNum = DefinitionKey, Amount = 4, DropChance = 100, MonsterVNum = WorldNpc }
        });
    }

    private static void AssertWorld(DefinitionDaoScope scope, string marker, short x, bool changed)
    {
        var monster = scope.NpcMonsters.LoadByVNum(WorldMonster);
        Check(monster != null && monster.Name == marker + (changed ? "-monster-updated" : "-monster") &&
            monster.MaxHP == 100 + x && monster.IsHostile, "scoped monster stats");
        Check(scope.NpcMonsters.FindByName(marker + "-npc").Single().NpcMonsterVNum == WorldNpc,
            "scoped NPC definition lookup");
        var spawn = scope.MapMonsters.LoadFromMap(WorldMap).Single();
        Check(spawn.MapMonsterId == WorldSpawn && spawn.MonsterVNum == WorldMonster &&
            spawn.MapX == x && spawn.MapY == (changed ? 19 : 9) && spawn.IsMoving, "monster placement");
        var npc = scope.MapNpcs.LoadFromMap(WorldMap).Single();
        Check(npc.MapNpcId == WorldNpcSpawn && npc.NpcVNum == WorldNpc && npc.MapX == x &&
            npc.MapY == (changed ? 20 : 10), "NPC placement");
        var skill = scope.NpcMonsterSkills.LoadByNpcMonster(WorldMonster).Single();
        Check(skill.SkillVNum == DefinitionKey && skill.Rate == x, "monster skill fields");
        var effect = scope.BCards.LoadByNpcMonsterVNum(WorldMonster).Single();
        Check(effect.Type == 200 && effect.SubType == 202 && effect.FirstData == x &&
            effect.SecondData == -2 && effect.ThirdData == 3, "monster effect data without interpretation");
        var type = scope.MapTypes.LoadAll().Single(m => m.MapTypeName == marker + "-type");
        Check(type.PotionDelay == x && type.RespawnMapTypeId == WorldRespawnType &&
            type.ReturnMapTypeId == WorldRespawnType, "map type relations");
        Check(scope.MapTypeMaps.LoadByMapAndMapType(WorldMap, type.MapTypeId) != null &&
            scope.MapTypeMaps.LoadByMapId(WorldMap).Single().MapTypeId == type.MapTypeId &&
            scope.MapTypeMaps.LoadByMapTypeId(type.MapTypeId).Single().MapId == WorldMap, "both map relation filters");
        var respawnType = scope.RespawnMapTypes.LoadByMapId(WorldMap);
        Check(respawnType != null && respawnType.RespawnMapTypeId == WorldRespawnType &&
            respawnType.DefaultX == x && respawnType.DefaultY == (changed ? 18 : 8), "respawn map definition");
        var portal = scope.Portals.LoadByMap(WorldMap).Single();
        Check(portal.DestinationMapId == DefinitionKey && portal.SourceX == x && portal.RequiredClass == 2 &&
            portal.RequiredItem == DefinitionKey && portal.LevelRequired == 6 &&
            portal.NomeOggetto == marker + "-portal", "portal source/destination and requirements");
        Check(scope.Portals.LoadByMap(DefinitionKey).Single().DestinationMapId == WorldMap, "reverse portal lookup");
        var teleporter = scope.Teleporters.LoadFromNpc(WorldNpcSpawn).Single();
        Check(teleporter.MapX == x && teleporter.MapId == DefinitionKey &&
            teleporter.Type == TeleporterType.TeleportOnOtherMap && teleporter.Index == 1, "teleporter type and destination");
        var drops = scope.Drops.LoadByMapOrMonsters(type.MapTypeId, new List<short> { WorldMonster }).ToList();
        Equal(2, drops.Count, "map or monster drop filter");
        Check(drops.Any(d => d.MonsterVNum == WorldMonster && d.ItemVNum == DefinitionKey &&
            d.Amount == x && d.DropChance == 123) &&
            drops.Any(d => !d.MonsterVNum.HasValue && d.MapTypeId == type.MapTypeId && d.DropChance == 456),
            "single and map-only drop fields");
        Equal(1, scope.Drops.LoadByMapOrMonsters(type.MapTypeId, new List<short>()).Count(), "empty monster list keeps map drops");
        Check(scope.Drops.LoadByMonster(WorldMonster).Any(d => !d.MonsterVNum.HasValue && !d.MapTypeId.HasValue),
            "existing global drop selection semantics");
        Check(!scope.Drops.LoadByMapOrMonsters(type.MapTypeId, new List<short> { WorldMonster })
            .Any(d => d.MonsterVNum == WorldNpc || (!d.MonsterVNum.HasValue && !d.MapTypeId.HasValue)),
            "no unrelated/global drops added to map-or-monster filter");
    }

    private static void RunFoundation7WorldScenarios()
    {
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
        SeedWorld(primary, "primary", 11);
        SeedWorld(secondary, "secondary", 22);
        primary.NpcMonsters.InvalidateCache();
        secondary.NpcMonsters.InvalidateCache();
        int before = primaryContexts;
        int otherBefore = secondaryContexts;
        var readers = Race(Enumerable.Range(0, 8).Select(_ => new Func<NpcMonsterDTO>(() =>
            primary.NpcMonsters.LoadByVNum(WorldMonster))).ToArray());
        Equal(before + 1, primaryContexts, "concurrent NPC cache miss uses one context");
        Equal(otherBefore, secondaryContexts, "primary cache load never calls secondary factory");
        readers[0].Name = "mutated caller";
        Check(readers.Skip(1).All(n => n.Name == "primary-monster"), "NPC defensive cache copies");
        AssertWorld(primary, "primary", 11, false);
        AssertWorld(secondary, "secondary", 22, false);
        Pass("Foundation 7 independent NPC definitions and actual world relations in two private SQL catalogs");

        var monster = primary.NpcMonsters.LoadByVNum(WorldMonster);
        monster.Name = "primary-monster-updated";
        Equal(SaveResult.Updated, primary.NpcMonsters.InsertOrUpdate(ref monster), "monster update");
        Check(primary.NpcMonsters.LoadAll().Single(n => n.NpcMonsterVNum == WorldMonster).Name == monster.Name,
            "full NPC cache sees committed update");
        var spawn = primary.MapMonsters.LoadById(WorldSpawn);
        spawn.MapY = 19;
        Equal(SaveResult.Updated, primary.MapMonsters.Update(ref spawn), "monster placement update");
        var npc = primary.MapNpcs.LoadById(WorldNpcSpawn);
        npc.MapY = 20;
        Equal(SaveResult.Updated, primary.MapNpcs.Update(ref npc), "NPC placement update");
        var missingMonster = new MapMonsterDTO { MapMonsterId = 21099 };
        var missingNpc = new MapNpcDTO { MapNpcId = 21099 };
        Equal(SaveResult.Error, primary.MapMonsters.Update(ref missingMonster), "missing monster update is not success");
        Equal(SaveResult.Error, primary.MapNpcs.Update(ref missingNpc), "missing NPC update is not success");
        Check(missingMonster != null && missingNpc != null, "missing updates preserve caller DTO");
        Equal(DeleteResult.NotFound, primary.MapMonsters.DeleteById(21099), "missing monster delete");
        Equal(DeleteResult.NotFound, primary.MapNpcs.DeleteById(21099), "missing NPC delete");

        // SQL foreign key failure in a single list insert must roll back every spawn.
        bool failed = false;
        try
        {
            primary.MapMonsters.Insert(new[] {
                new MapMonsterDTO { MapMonsterId = 21098, MapId = WorldMap, MonsterVNum = WorldMonster },
                new MapMonsterDTO { MapMonsterId = 21099, MapId = short.MaxValue, MonsterVNum = WorldMonster }
            });
        }
        catch (DbUpdateException) { failed = true; }
        Check(failed, "spawn SQL FK error reaches caller");
        Check(!primary.MapMonsters.DoesMonsterExist(21098) && !primary.MapMonsters.DoesMonsterExist(21099),
            "failed batch rolled back in SQL");
        Check(primary.MapMonsters.Insert(new MapMonsterDTO { MapMonsterId = 21098, MapId = WorldMap,
            MonsterVNum = WorldMonster }) != null, "scratch monster insert");
        Equal(DeleteResult.Deleted, primary.MapMonsters.DeleteById(21098), "scratch monster delete");
        Check(primary.MapNpcs.Insert(new MapNpcDTO { MapNpcId = 21098, MapId = WorldMap,
            NpcVNum = WorldNpc }) != null, "scratch NPC insert");
        Equal(DeleteResult.Deleted, primary.MapNpcs.DeleteById(21098), "scratch NPC delete");
        Check(!primary.MapNpcs.DoesNpcExist(21098), "scratch NPC absent after delete");
        Pass("Foundation 7 placement CRUD, truthful missing-row results and real FK rollback");

        var respawnType = primary.RespawnMapTypes.LoadById(WorldRespawnType);
        respawnType.DefaultY = 18;
        Equal(SaveResult.Updated, primary.RespawnMapTypes.InsertOrUpdate(ref respawnType), "respawn type update");
        var invalidType = new RespawnMapTypeDTO { RespawnMapTypeId = WorldRespawnType + 1,
            DefaultMapId = short.MaxValue, Name = "invalid fixture" };
        Equal(SaveResult.Error, primary.RespawnMapTypes.InsertOrUpdate(ref invalidType), "bad respawn type FK not success");
        Check(primary.RespawnMapTypes.LoadById(WorldRespawnType + 1) == null, "invalid type absent");
        var respawn = new RespawnDTO { CharacterId = ids[0], MapId = WorldMap,
            RespawnMapTypeId = WorldRespawnType, X = 11, Y = 15 };
        Equal(SaveResult.Inserted, primary.Respawns.InsertOrUpdate(ref respawn), "character respawn insert");
        long id = respawn.RespawnId;
        Check(id > 0, "respawn generated identity");
        respawn.RespawnId = 0;
        respawn.Y = 16;
        Equal(SaveResult.Updated, primary.Respawns.InsertOrUpdateAsync(respawn).GetAwaiter().GetResult(),
            "async respawn upsert uses character and type key");
        Equal(id, respawn.RespawnId, "respawn identity preserved");
        Equal(1, primary.Respawns.LoadByCharacter(ids[0]).Count(), "one respawn per character/type after upsert");
        var invalid = new RespawnDTO { CharacterId = ids[1], RespawnMapTypeId = WorldRespawnType, MapId = short.MaxValue };
        Equal(SaveResult.Error, primary.Respawns.InsertOrUpdate(ref invalid), "sync invalid respawn fails honestly");
        Equal(SaveResult.Error, primary.Respawns.InsertOrUpdateAsync(invalid).GetAwaiter().GetResult(),
            "async invalid respawn fails honestly");
        Check(!primary.Respawns.LoadByCharacter(ids[1]).Any(), "no invalid respawn persisted");

        // SQL serializable transaction protects the existing natural key even when
        // two new contexts race; one may fail on a deadlock, never report a duplicate insert.
        var outcomes = Race<SaveResult>(
            () => { var row = new RespawnDTO { CharacterId = ids[2], MapId = WorldMap,
                RespawnMapTypeId = WorldRespawnType, X = 1, Y = 2 }; return primary.Respawns.InsertOrUpdate(ref row); },
            () => { var row = new RespawnDTO { CharacterId = ids[2], MapId = WorldMap,
                RespawnMapTypeId = WorldRespawnType, X = 2, Y = 3 }; return primary.Respawns.InsertOrUpdate(ref row); });
        Equal(1, outcomes.Count(x => x == SaveResult.Inserted), "one concurrent natural-key insert");
        Check(outcomes.All(x => x == SaveResult.Inserted || x == SaveResult.Updated || x == SaveResult.Error),
            "concurrent respawn outcomes");
        Equal(1, primary.Respawns.LoadByCharacter(ids[2]).Count(), "one durable concurrent respawn");
        Pass("Foundation 7 respawn sync/async failure, identity, natural-key race and rollback");

        AssertWorld(primary, "primary", 11, true);
        AssertWorld(secondary, "secondary", 22, false);
        var retained = secondary.NpcMonsters;
        secondary.Dispose();
        ExpectDisposed(() => retained.LoadByVNum(WorldMonster), "NPC cache disposed");
        ExpectDisposed(() => secondary.Portals.LoadAll().ToList(), "uncached portal factory disposed");
        VerifyFoundation7WorldScenarios();
    }

    private static void VerifyFoundation7WorldScenarios()
    {
        using var primary = new DefinitionDaoScope(CreateContext);
        using var secondary = new DefinitionDaoScope(CreateSecondaryDefinitionContext);
        AssertWorld(primary, "primary", 11, true);
        AssertWorld(secondary, "secondary", 22, false);
        Check(primary.Respawns.LoadByCharacter(ids[0]).Single().Y == 16, "recovered character respawn");
        Check(primary.Respawns.LoadByCharacter(ids[2]).Count() == 1, "recovered concurrent respawn");
        Check(!primary.Respawns.LoadByCharacter(ids[1]).Any(), "failed respawn absent after recovery");
        Check(!secondary.Respawns.LoadByCharacter(ids[0]).Any(), "player respawn not shared across databases");
        Check(!primary.MapMonsters.DoesMonsterExist(21098) && !primary.MapMonsters.DoesMonsterExist(21099) &&
            !primary.MapNpcs.DoesNpcExist(21098) && !primary.MapNpcs.DoesNpcExist(21099),
            "failed and deleted placements remain absent");
        Pass("Foundation 7 fresh scopes recover world relationships and isolated respawns");
    }
}
#endif
