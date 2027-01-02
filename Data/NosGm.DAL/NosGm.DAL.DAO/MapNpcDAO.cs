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
    public class MapNpcDAO : IMapNpcDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        // Each operation owns a fresh context from this fixed-database factory.
        public MapNpcDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public DeleteResult DeleteById(int mapNpcId)
        {
            try
            {
                using (var context = CreateContext())
                {
#if NET11_0_OR_GREATER
                    var npc = context.MapNpc.FirstOrDefault(i => i.MapNpcId.Equals(mapNpcId));
                    if (npc == null) return DeleteResult.NotFound;
#else
                    var npc = context.MapNpc.First(i => i.MapNpcId.Equals(mapNpcId));
#endif

                    if (npc != null)
                    {
                        context.MapNpc.Remove(npc);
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

        public bool DoesNpcExist(int mapNpcId)
        {
            using (var context = CreateContext())
            {
                return context.MapNpc.Any(i => i.MapNpcId.Equals(mapNpcId));
            }
        }

        public void Insert(List<MapNpcDTO> npcs)
        {
            try
            {
                using (var context = CreateContext())
                {
                    context.Configuration.AutoDetectChangesEnabled = false;
                    foreach (var Item in npcs)
                    {
                        var entity = new MapNpc();
#if NET11_0_OR_GREATER
                        if (!MapNpcMapper.ToMapNpc(Item, entity)) throw new ArgumentException("Null definition or relationship in batch.");
#else
                        MapNpcMapper.ToMapNpc(Item, entity);
#endif
                        context.MapNpc.Add(entity);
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

        public MapNpcDTO Insert(MapNpcDTO npc)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var entity = new MapNpc();
#if NET11_0_OR_GREATER
                    if (!MapNpcMapper.ToMapNpc(npc, entity)) return null;
#else
                    MapNpcMapper.ToMapNpc(npc, entity);
#endif
                    context.MapNpc.Add(entity);
                    context.SaveChanges();
                    if (MapNpcMapper.ToMapNpcDTO(entity, npc)) return npc;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public IEnumerable<MapNpcDTO> LoadAll()
        {
            using (var context = CreateContext())
            {
                var result = new List<MapNpcDTO>();
                foreach (var entity in context.MapNpc)
                {
                    var dto = new MapNpcDTO();
                    MapNpcMapper.ToMapNpcDTO(entity, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public MapNpcDTO LoadById(int mapNpcId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var dto = new MapNpcDTO();
                    if (MapNpcMapper.ToMapNpcDTO(context.MapNpc.FirstOrDefault(i => i.MapNpcId.Equals(mapNpcId)), dto))
                        return dto;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public IEnumerable<MapNpcDTO> LoadFromMap(short mapId)
        {
            using (var context = CreateContext())
            {
                var result = new List<MapNpcDTO>();
                foreach (var npcobject in context.MapNpc.Where(c => c.MapId.Equals(mapId)))
                {
                    var dto = new MapNpcDTO();
                    MapNpcMapper.ToMapNpcDTO(npcobject, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public SaveResult Update(ref MapNpcDTO mapNpc)
        {
#if NET11_0_OR_GREATER
            if (mapNpc == null) return SaveResult.Error;
#endif
            try
            {
                using (var context = CreateContext())
                {
                    var mapNpcId = mapNpc.MapNpcId;
                    var entity = context.MapNpc.FirstOrDefault(c => c.MapNpcId.Equals(mapNpcId));

#if NET11_0_OR_GREATER
                    if (entity == null) return SaveResult.Error;
                    var saved = update(entity, mapNpc, context);
                    if (saved == null) return SaveResult.Error;
                    mapNpc = saved;
#else
                    mapNpc = update(entity, mapNpc, context);
#endif
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
#if NET11_0_OR_GREATER
                Logger.Error($"MapNpc placement update failed ({e.GetType().Name}).");
#else
                Logger.Error(
                    string.Format(Language.Instance.GetMessageFromKey("UPDATE_MAPNPC_ERROR"), mapNpc.MapNpcId,
                        e.Message), e);
#endif
                return SaveResult.Error;
            }
        }

        private static MapNpcDTO update(MapNpc entity, MapNpcDTO mapNpc, NosGmContext context)
        {
            if (entity != null)
            {
                MapNpcMapper.ToMapNpc(mapNpc, entity);
                context.Entry(entity).State = EntityState.Modified;
                context.SaveChanges();
            }

            if (MapNpcMapper.ToMapNpcDTO(entity, mapNpc)) return mapNpc;

            return null;
        }

        #endregion
    }
}