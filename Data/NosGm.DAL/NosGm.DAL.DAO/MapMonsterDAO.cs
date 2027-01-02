using NosGm.Core;
using NosGm.DAL.EF;
#if !NET11_0_OR_GREATER
using NosGm.DAL.EF.Helpers;
#endif
using NosGm.DAL.Interface;
using NosGm.Data;
using NosGm.Data.Enums;
using NosGm.Mapper.Mappers;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;

namespace NosGm.DAL.DAO
{
    public class MapMonsterDAO : IMapMonsterDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        // Each operation owns a fresh context from this fixed-database factory.
        public MapMonsterDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public IEnumerable<MapMonsterDTO> LoadAll()
        {
            using (var context = CreateContext())
            {
                var result = new List<MapMonsterDTO>();
                foreach (var MapMonster in context.MapMonster)
                {
                    var dto = new MapMonsterDTO();
                    MapMonsterMapper.ToMapMonsterDTO(MapMonster, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public DeleteResult DeleteById(int mapMonsterId)
        {
            try
            {
                using (var context = CreateContext())
                {
#if NET11_0_OR_GREATER
                    var monster = context.MapMonster.FirstOrDefault(i => i.MapMonsterId.Equals(mapMonsterId));
                    if (monster == null) return DeleteResult.NotFound;
#else
                    var monster = context.MapMonster.First(i => i.MapMonsterId.Equals(mapMonsterId));
#endif

                    if (monster != null)
                    {
                        context.MapMonster.Remove(monster);
                        context.SaveChanges();
                    }

                    return DeleteResult.Deleted;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return DeleteResult.Error;
            }
        }

        public bool DoesMonsterExist(int mapMonsterId)
        {
            using (var context = CreateContext())
            {
                return context.MapMonster.Any(i => i.MapMonsterId.Equals(mapMonsterId));
            }
        }

        public void Insert(IEnumerable<MapMonsterDTO> mapMonsters)
        {
            try
            {
                using (var context = CreateContext())
                {
                    context.Configuration.AutoDetectChangesEnabled = false;
                    foreach (var monster in mapMonsters)
                    {
                        var entity = new MapMonster();
#if NET11_0_OR_GREATER
                        if (!MapMonsterMapper.ToMapMonster(monster, entity)) throw new ArgumentException("Null definition or relationship in batch.");
#else
                        MapMonsterMapper.ToMapMonster(monster, entity);
#endif
                        context.MapMonster.Add(entity);
                    }

                    context.Configuration.AutoDetectChangesEnabled = true;
                    context.SaveChanges();
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
#if NET11_0_OR_GREATER
                throw;
#endif
            }
        }

        public MapMonsterDTO Insert(MapMonsterDTO mapMonster)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var entity = new MapMonster();
#if NET11_0_OR_GREATER
                    if (!MapMonsterMapper.ToMapMonster(mapMonster, entity)) return null;
#else
                    MapMonsterMapper.ToMapMonster(mapMonster, entity);
#endif
                    context.MapMonster.Add(entity);
                    context.SaveChanges();
                    if (MapMonsterMapper.ToMapMonsterDTO(entity, mapMonster)) return mapMonster;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public MapMonsterDTO LoadById(int mapMonsterId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var dto = new MapMonsterDTO();
                    if (MapMonsterMapper.ToMapMonsterDTO(
                        context.MapMonster.FirstOrDefault(i => i.MapMonsterId.Equals(mapMonsterId)), dto)) return dto;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public IEnumerable<MapMonsterDTO> LoadFromMap(short mapId)
        {
            using (var context = CreateContext())
            {
                var result = new List<MapMonsterDTO>();
                foreach (var MapMonsterobject in context.MapMonster.Where(c => c.MapId.Equals(mapId)))
                {
                    var dto = new MapMonsterDTO();
                    MapMonsterMapper.ToMapMonsterDTO(MapMonsterobject, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public SaveResult Update(ref MapMonsterDTO mapMonster)
        {
#if NET11_0_OR_GREATER
            if (mapMonster == null) return SaveResult.Error;
#endif
            try
            {
                using (var context = CreateContext())
                {
                    var mapMonsterId = mapMonster.MapMonsterId;
                    var entity = context.MapMonster.FirstOrDefault(c => c.MapMonsterId.Equals(mapMonsterId));

#if NET11_0_OR_GREATER
                    if (entity == null) return SaveResult.Error;
                    var saved = update(entity, mapMonster, context);
                    if (saved == null) return SaveResult.Error;
                    mapMonster = saved;
#else
                    mapMonster = update(entity, mapMonster, context);
#endif
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
#if NET11_0_OR_GREATER
                Logger.Error($"MapMonster placement update failed ({e.GetType().Name}).");
#else
                Logger.Error(
                    string.Format(Language.Instance.GetMessageFromKey("UPDATE_MAPMONSTER_ERROR"),
                        mapMonster.MapMonsterId, e.Message), e);
#endif
                return SaveResult.Error;
            }
        }

        private static MapMonsterDTO update(MapMonster entity, MapMonsterDTO mapMonster, NosGmContext context)
        {
            if (entity != null)
            {
                MapMonsterMapper.ToMapMonster(mapMonster, entity);
                context.Entry(entity).State = EntityState.Modified;
                context.SaveChanges();
            }

            if (MapMonsterMapper.ToMapMonsterDTO(entity, mapMonster)) return mapMonster;

            return null;
        }

        #endregion
    }
}