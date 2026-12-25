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
using System.Linq;

namespace NosGm.DAL.DAO
{
    public class RespawnMapTypeDAO : IRespawnMapTypeDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        // Each operation owns a fresh context from this fixed-database factory.
        public RespawnMapTypeDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public void Insert(List<RespawnMapTypeDTO> respawnMapTypes)
        {
            try
            {
                using (var context = CreateContext())
                {
                    context.Configuration.AutoDetectChangesEnabled = false;
                    foreach (var RespawnMapType in respawnMapTypes)
                    {
                        var entity = new RespawnMapType();
#if NET11_0_OR_GREATER
                        if (!RespawnMapTypeMapper.ToRespawnMapType(RespawnMapType, entity)) throw new ArgumentException("Null definition or relationship in batch.");
#else
                        RespawnMapTypeMapper.ToRespawnMapType(RespawnMapType, entity);
#endif
                        context.RespawnMapType.Add(entity);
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

        public SaveResult InsertOrUpdate(ref RespawnMapTypeDTO respawnMapType)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var mapId = respawnMapType.DefaultMapId;
#if NET11_0_OR_GREATER
                    using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
                    var entity = context.RespawnMapType.SingleOrDefault(c => c.DefaultMapId.Equals(mapId));
#else
                    var entity = context.RespawnMapType.FirstOrDefault(c => c.DefaultMapId.Equals(mapId));
#endif

                    if (entity == null)
                    {
#if NET11_0_OR_GREATER
                        var inserted = insert(respawnMapType, context);
                        if (inserted == null) return SaveResult.Error;
                        transaction.Commit();
                        respawnMapType = inserted;
#else
                        respawnMapType = insert(respawnMapType, context);
#endif
                        return SaveResult.Inserted;
                    }

                    respawnMapType.RespawnMapTypeId = entity.RespawnMapTypeId;
#if NET11_0_OR_GREATER
                    var saved = update(entity, respawnMapType, context);
                    if (saved == null) return SaveResult.Error;
                    transaction.Commit();
                    respawnMapType = saved;
#else
                    respawnMapType = update(entity, respawnMapType, context);
#endif
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return SaveResult.Error;
            }
        }

        public RespawnMapTypeDTO LoadById(long respawnMapTypeId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var dto = new RespawnMapTypeDTO();
                    if (RespawnMapTypeMapper.ToRespawnMapTypeDTO(
                        context.RespawnMapType.FirstOrDefault(s => s.RespawnMapTypeId.Equals(respawnMapTypeId)), dto))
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

        public IEnumerable<RespawnMapTypeDTO> LoadAll()
        {
            using (var context = CreateContext())
            {
                var result = new List<RespawnMapTypeDTO>();
                foreach (var Map in context.RespawnMapType)
                {
                    var dto = new RespawnMapTypeDTO();
                    RespawnMapTypeMapper.ToRespawnMapTypeDTO(Map, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public RespawnMapTypeDTO LoadByMapId(short mapId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var dto = new RespawnMapTypeDTO();
                    if (RespawnMapTypeMapper.ToRespawnMapTypeDTO(
                        context.RespawnMapType.FirstOrDefault(s => s.DefaultMapId.Equals(mapId)), dto)) return dto;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        private static RespawnMapTypeDTO insert(RespawnMapTypeDTO respawnMapType, NosGmContext context)
        {
            try
            {
                var entity = new RespawnMapType();
                RespawnMapTypeMapper.ToRespawnMapType(respawnMapType, entity);
                context.RespawnMapType.Add(entity);
                context.SaveChanges();
                if (RespawnMapTypeMapper.ToRespawnMapTypeDTO(entity, respawnMapType)) return respawnMapType;

                return null;
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        private static RespawnMapTypeDTO update(RespawnMapType entity, RespawnMapTypeDTO respawnMapType,
            NosGmContext context)
        {
            if (entity != null)
            {
                RespawnMapTypeMapper.ToRespawnMapType(respawnMapType, entity);
                context.SaveChanges();
            }

            if (RespawnMapTypeMapper.ToRespawnMapTypeDTO(entity, respawnMapType)) return respawnMapType;

            return null;
        }

        #endregion
    }
}