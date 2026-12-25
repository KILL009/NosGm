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
    public class MinilandObjectDAO : IMinilandObjectDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public MinilandObjectDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();

        public DeleteResult DeleteById(long id)
        {
            try
            {
                using var context = CreateContext();
                var entity = context.MinilandObject.Find(id);
                if (entity == null) return DeleteResult.NotFound;
                context.MinilandObject.Remove(entity);
                context.SaveChanges();
                return DeleteResult.Deleted;
            }
            catch (Exception e) { Logger.Error(e); return DeleteResult.Error; }
        }

        public SaveResult InsertOrUpdate(ref MinilandObjectDTO obj) =>
            SaveObject(obj, false).GetAwaiter().GetResult();

        public Task<SaveResult> InsertOrUpdateAsync(MinilandObjectDTO obj) => SaveObject(obj, true);

        private async Task<SaveResult> SaveObject(MinilandObjectDTO dto, bool asynchronous)
        {
            if (dto == null) return SaveResult.Error;
            try
            {
                using var context = CreateContext();
                using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
                var id = dto.MinilandObjectId;
                var entity = id == 0 ? null : context.MinilandObject.Find(id);
                if (id != 0 && (entity == null || entity.CharacterId != dto.CharacterId))
                    return SaveResult.Error;
                // A placement may reference an inventory row but must not attach another character's item.
                if (dto.ItemInstanceId.HasValue)
                {
                    var item = context.ItemInstance.Find(dto.ItemInstanceId.Value);
                    if (item == null || item.CharacterId != dto.CharacterId) return SaveResult.Error;
                }
                bool inserting = entity == null;
                if (inserting)
                {
                    entity = new MinilandObject();
                    context.MinilandObject.Add(entity);
                }
                if (!MinilandObjectMapper.ToMinilandObject(dto, entity)) return SaveResult.Error;
                if (asynchronous) await context.SaveChangesAsync().ConfigureAwait(false);
                else context.SaveChanges();
                transaction.Commit();
                MinilandObjectMapper.ToMinilandObjectDTO(entity, dto);
                return inserting ? SaveResult.Inserted : SaveResult.Updated;
            }
            catch (Exception e) { Logger.Error(e); return SaveResult.Error; }
        }

        public IEnumerable<MinilandObjectDTO> LoadByCharacterId(long characterId)
        {
            using var context = CreateContext();
            var result = new List<MinilandObjectDTO>();
            foreach (var entity in context.MinilandObject.Where(x => x.CharacterId == characterId))
            {
                var dto = new MinilandObjectDTO();
                MinilandObjectMapper.ToMinilandObjectDTO(entity, dto);
                result.Add(dto);
            }
            return result;
        }
#else
        #region Methods

        public DeleteResult DeleteById(long id)
        {
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                {
                    var item = context.MinilandObject.First(i => i.MinilandObjectId.Equals(id));

                    if (item != null)
                    {
                        context.MinilandObject.Remove(item);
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

        public SaveResult InsertOrUpdate(ref MinilandObjectDTO obj)
        {
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                {
                    var id = obj.MinilandObjectId;
                    var entity = context.MinilandObject.FirstOrDefault(c => c.MinilandObjectId.Equals(id));

                    if (entity == null)
                    {
                        obj = insert(obj, context);
                        return SaveResult.Inserted;
                    }

                    obj.MinilandObjectId = entity.MinilandObjectId;
                    obj = update(entity, obj, context);
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return SaveResult.Error;
            }
        }

        public IEnumerable<MinilandObjectDTO> LoadByCharacterId(long characterId)
        {
            using (var context = DataAccessHelper.CreateContext())
            {
                var result = new List<MinilandObjectDTO>();
                foreach (var obj in context.MinilandObject.Where(s => s.CharacterId == characterId))
                {
                    var dto = new MinilandObjectDTO();
                    MinilandObjectMapper.ToMinilandObjectDTO(obj, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        private static MinilandObjectDTO insert(MinilandObjectDTO obj, NosGmContext context)
        {
            try
            {
                var entity = new MinilandObject();
                MinilandObjectMapper.ToMinilandObject(obj, entity);
                context.MinilandObject.Add(entity);
                context.SaveChanges();
                if (MinilandObjectMapper.ToMinilandObjectDTO(entity, obj))
                {
                    return obj;
                }

                return null;
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        private static MinilandObjectDTO update(MinilandObject entity, MinilandObjectDTO respawn,
            NosGmContext context)
        {
            if (entity != null)
            {
                MinilandObjectMapper.ToMinilandObject(respawn, entity);
                context.SaveChanges();
            }

            if (MinilandObjectMapper.ToMinilandObjectDTO(entity, respawn))
            {
                return respawn;
            }

            return null;
        }

        public async Task<SaveResult> InsertOrUpdateAsync (MinilandObjectDTO obj)
        {
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                {
                    var id = obj.MinilandObjectId;
                    var entity = context.MinilandObject.FirstOrDefault(c => c.MinilandObjectId.Equals(id));

                    if (entity == null)
                    {
                        obj = await InsertAsync(obj, context).ConfigureAwait(false);
                        return SaveResult.Inserted;
                    }
                    obj.MinilandObjectId = entity.MinilandObjectId;
                    obj = await UpdateAsync(entity, obj, context).ConfigureAwait(false);
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return SaveResult.Error;
            }
        }

        private async Task<MinilandObjectDTO> InsertAsync(MinilandObjectDTO obj, NosGmContext context)
        {
            try
            {
                var entity = new MinilandObject();
                MinilandObjectMapper.ToMinilandObject(obj, entity);
                context.MinilandObject.Add(entity);
                await context.SaveChangesAsync().ConfigureAwait(false);
                if (MinilandObjectMapper.ToMinilandObjectDTO(entity, obj))
                {
                    return obj;
                }

                return null;
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        private async Task<MinilandObjectDTO> UpdateAsync(MinilandObject entity, MinilandObjectDTO respawn, NosGmContext context)
        {
            if (entity != null)
            {
                MinilandObjectMapper.ToMinilandObject(respawn, entity);
                await context.SaveChangesAsync().ConfigureAwait(false);
            }

            if (MinilandObjectMapper.ToMinilandObjectDTO(entity, respawn))
            {
                return respawn;
            }

            return null;
        }

        #endregion
#endif
    }
}
