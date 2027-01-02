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
using System.Threading.Tasks;

namespace NosGm.DAL.DAO
{
    public class RespawnDAO : IRespawnDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        // Each operation owns a fresh context from this fixed-database factory.
        public RespawnDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public SaveResult InsertOrUpdate(ref RespawnDTO respawn)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var CharacterId = respawn.CharacterId;
                    var RespawnMapTypeId = respawn.RespawnMapTypeId;
#if NET11_0_OR_GREATER
                    using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
                    var entity = context.Respawn.SingleOrDefault(c => c.RespawnMapTypeId.Equals(RespawnMapTypeId) && c.CharacterId.Equals(CharacterId));
#else
                    var entity = context.Respawn.FirstOrDefault(c => c.RespawnMapTypeId.Equals(RespawnMapTypeId) && c.CharacterId.Equals(CharacterId));
#endif

                    if (entity == null)
                    {
#if NET11_0_OR_GREATER
                        var inserted = insert(respawn, context);
                        if (inserted == null) return SaveResult.Error;
                        transaction.Commit();
                        respawn = inserted;
#else
                        respawn = insert(respawn, context);
#endif
                        return SaveResult.Inserted;
                    }

                    respawn.RespawnId = entity.RespawnId;
#if NET11_0_OR_GREATER
                    var saved = update(entity, respawn, context);
                    if (saved == null) return SaveResult.Error;
                    transaction.Commit();
                    respawn = saved;
#else
                    respawn = update(entity, respawn, context);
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

        public IEnumerable<RespawnDTO> LoadByCharacter(long characterId)
        {
            using (var context = CreateContext())
            {
                var result = new List<RespawnDTO>();
                foreach (var Respawnobject in context.Respawn.Where(i => i.CharacterId.Equals(characterId)))
                {
                    var dto = new RespawnDTO();
                    RespawnMapper.ToRespawnDTO(Respawnobject, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public RespawnDTO LoadById(long respawnId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var dto = new RespawnDTO();
                    if (RespawnMapper.ToRespawnDTO(context.Respawn.FirstOrDefault(s => s.RespawnId.Equals(respawnId)),
                        dto)) return dto;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        private static RespawnDTO insert(RespawnDTO respawn, NosGmContext context)
        {
            try
            {
                var entity = new Respawn();
                RespawnMapper.ToRespawn(respawn, entity);
                context.Respawn.Add(entity);
                context.SaveChanges();
                if (RespawnMapper.ToRespawnDTO(entity, respawn)) return respawn;

                return null;
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        private static RespawnDTO update(Respawn entity, RespawnDTO respawn, NosGmContext context)
        {
            if (entity != null)
            {
                RespawnMapper.ToRespawn(respawn, entity);
                context.SaveChanges();
            }

            if (RespawnMapper.ToRespawnDTO(entity, respawn)) return respawn;

            return null;
        }

        public async Task<SaveResult>  InsertOrUpdateAsync(RespawnDTO respawn)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var CharacterId = respawn.CharacterId;
                    var RespawnMapTypeId = respawn.RespawnMapTypeId;
#if NET11_0_OR_GREATER
                    using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
                    var entity = context.Respawn.SingleOrDefault(c => c.RespawnMapTypeId.Equals(RespawnMapTypeId) && c.CharacterId.Equals(CharacterId));
#else
                    var entity = context.Respawn.FirstOrDefault(c => c.RespawnMapTypeId.Equals(RespawnMapTypeId) && c.CharacterId.Equals(CharacterId));
#endif

                    if (entity == null)
                    {
#if NET11_0_OR_GREATER
                        var inserted = await InsertAsync(respawn, context).ConfigureAwait(false);
                        if (inserted == null) return SaveResult.Error;
                        transaction.Commit();
                        respawn = inserted;
#else
                        respawn = await InsertAsync(respawn, context).ConfigureAwait(false);
#endif
                        return SaveResult.Inserted;
                    }

                    respawn.RespawnId = entity.RespawnId;
#if NET11_0_OR_GREATER
                    var saved = await UpdateAsync(entity, respawn, context).ConfigureAwait(false);
                    if (saved == null) return SaveResult.Error;
                    transaction.Commit();
                    respawn = saved;
#else
                    respawn = await UpdateAsync(entity, respawn, context).ConfigureAwait(false);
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

        private async Task<RespawnDTO> InsertAsync(RespawnDTO respawn, NosGmContext context)
        {
            try
            {
                var entity = new Respawn();
                RespawnMapper.ToRespawn(respawn, entity);
                context.Respawn.Add(entity);
                await context.SaveChangesAsync().ConfigureAwait(false);
                if (RespawnMapper.ToRespawnDTO(entity, respawn))
                {
                    return respawn;
                }

                return null;
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        private async Task<RespawnDTO> UpdateAsync(Respawn entity, RespawnDTO respawn, NosGmContext context)
        {
            if (entity != null)
            {
                RespawnMapper.ToRespawn(respawn, entity);
                await context.SaveChangesAsync().ConfigureAwait(false);
            }

            if (RespawnMapper.ToRespawnDTO(entity, respawn))
            {
                return respawn;
            }

            return null;
        }

        #endregion
    }
}