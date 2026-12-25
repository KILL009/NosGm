using NosGm.Core;
using NosGm.DAL.EF;
using NosGm.DAL.EF.Entities;
#if !NET11_0_OR_GREATER
using NosGm.DAL.EF.Helpers;
#endif
using NosGm.DAL.Interface;
using NosGm.Data;
using NosGm.Data.Enums;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NosGm.DAL.DAO
{
    public class MateDAO : IMateDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public MateDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public DeleteResult Delete(long id)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var mate = context.Mate.FirstOrDefault(c => c.MateId.Equals(id));
                    if (mate != null)
                    {
                        context.Mate.Remove(mate);
                        context.SaveChanges();
                    }
#if NET11_0_OR_GREATER
                    else return DeleteResult.NotFound;
#endif

                    return DeleteResult.Deleted;
                }
            }
            catch (Exception e)
            {
                Logger.Error(string.Format(Language.Instance.GetMessageFromKey("DELETE_MATE_ERROR"), e.Message), e);
                return DeleteResult.Error;
            }
        }

        public SaveResult InsertOrUpdate(ref MateDTO mate)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var MateId = mate.MateId;
                    var entity = context.Mate.FirstOrDefault(c => c.MateId.Equals(MateId));

                    if (entity == null)
                    {
                        mate = insert(mate, context);
#if NET11_0_OR_GREATER
                        if (mate == null) return SaveResult.Error;
#endif
                        return SaveResult.Inserted;
                    }

#if NET11_0_OR_GREATER
                    if (entity.CharacterId != mate.CharacterId) return SaveResult.Error;
#endif
                    mate = update(entity, mate, context);
#if NET11_0_OR_GREATER
                    if (mate == null) return SaveResult.Error;
#endif
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
                Logger.Error(string.Format(Language.Instance.GetMessageFromKey("INSERT_ERROR"), mate, e.Message), e);
                return SaveResult.Error;
            }
        }

        public IEnumerable<MateDTO> LoadByCharacterId(long characterId)
        {
            using (var context = CreateContext())
            {
                var result = new List<MateDTO>();
                foreach (var mate in context.Mate.Where(s => s.CharacterId == characterId))
                {
                    var dto = new MateDTO();
                    Mapper.Mappers.MateMapper.ToMateDTO(mate, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        private static MateDTO insert(MateDTO mate, NosGmContext context)
        {
            var entity = new Mate();
            Mapper.Mappers.MateMapper.ToMate(mate, entity);
            context.Mate.Add(entity);
            context.SaveChanges();
            if (Mapper.Mappers.MateMapper.ToMateDTO(entity, mate)) return mate;

            return null;
        }

        private static MateDTO update(Mate entity, MateDTO character, NosGmContext context)
        {
            if (entity != null)
            {
                Mapper.Mappers.MateMapper.ToMate(character, entity);
                context.SaveChanges();
            }

            if (Mapper.Mappers.MateMapper.ToMateDTO(entity, character)) return character;

            return null;
        }

        public async Task<SaveResult> InsertOrUpdateAsync(MateDTO mate)
        {
            try
            {
                using (var context = CreateContext())
                {
                    long MateId = mate.MateId;
                    Mate entity = context.Mate.FirstOrDefault(c => c.MateId.Equals(MateId));

                    if (entity == null)
                    {
                        mate = await InsertAsync(mate, context);
#if NET11_0_OR_GREATER
                        if (mate == null) return SaveResult.Error;
#endif
                        return SaveResult.Inserted;
                    }

#if NET11_0_OR_GREATER
                    if (entity.CharacterId != mate.CharacterId) return SaveResult.Error;
#endif
                    mate = await UpdateAsync(entity, mate, context);
#if NET11_0_OR_GREATER
                    if (mate == null) return SaveResult.Error;
#endif
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
                Logger.Error(string.Format(Language.Instance.GetMessageFromKey("INSERT_ERROR"), mate, e.Message), e);
                return SaveResult.Error;
            }
        }

        private async Task<MateDTO> UpdateAsync(Mate entity, MateDTO mate, NosGmContext context)
        {
            if (entity != null)
            {
                Mapper.Mappers.MateMapper.ToMate(mate, entity);
                await context.SaveChangesAsync().ConfigureAwait(false);
            }

            if (Mapper.Mappers.MateMapper.ToMateDTO(entity, mate))
            {
                return mate;
            }

            return null;
        }

        private async Task<MateDTO> InsertAsync(MateDTO mate, NosGmContext context)
        {
            Mate entity = new Mate();
            Mapper.Mappers.MateMapper.ToMate(mate, entity);
            context.Mate.Add(entity);
            await context.SaveChangesAsync().ConfigureAwait(false);
            if (Mapper.Mappers.MateMapper.ToMateDTO(entity, mate))
            {
                return mate;
            }

            return null;
        }

        #endregion
    }
}