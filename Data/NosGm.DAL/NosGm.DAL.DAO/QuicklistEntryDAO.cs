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
    public class QuicklistEntryDAO : IQuicklistEntryDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        // The caller owns configuration; each operation takes ownership of a fresh context.
        public QuicklistEntryDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public DeleteResult Delete(Guid id)
        {
            using (var context = CreateContext())
            {
                var entity = context.Set<QuicklistEntry>().FirstOrDefault(i => i.Id == id);
                if (entity != null)
                {
                    context.Set<QuicklistEntry>().Remove(entity);
                    context.SaveChanges();
                }

                return DeleteResult.Deleted;
            }
        }

        public IEnumerable<QuicklistEntryDTO> InsertOrUpdate(IEnumerable<QuicklistEntryDTO> dtos)
        {
            try
            {
                IList<QuicklistEntryDTO> results = new List<QuicklistEntryDTO>();
                using (var context = CreateContext())
                {
                    foreach (var dto in dtos) results.Add(InsertOrUpdate(context, dto));
                }

                return results;
            }
            catch (Exception e)
            {
                Logger.Error($"Message: {e.Message}", e);
                return Enumerable.Empty<QuicklistEntryDTO>();
            }
        }

        public QuicklistEntryDTO InsertOrUpdate(QuicklistEntryDTO dto)
        {
            try
            {
                using (var context = CreateContext())
                {
                    return InsertOrUpdate(context, dto);
                }
            }
            catch (Exception e)
            {
                Logger.Error($"Message: {e.Message}", e);
                return null;
            }
        }

        public IEnumerable<QuicklistEntryDTO> LoadByCharacterId(long characterId)
        {
            using (var context = CreateContext())
            {
                var result = new List<QuicklistEntryDTO>();
                foreach (var QuicklistEntryobject in context.QuicklistEntry.Where(i => i.CharacterId == characterId))
                {
                    var quicklistEntryDTO = new QuicklistEntryDTO();
                    QuicklistEntryMapper.ToQuicklistEntryDTO(QuicklistEntryobject, quicklistEntryDTO);
                    result.Add(quicklistEntryDTO);
                }

                return result;
            }
        }

        public QuicklistEntryDTO LoadById(Guid id)
        {
            using (var context = CreateContext())
            {
                var quicklistEntryDTO = new QuicklistEntryDTO();
                if (QuicklistEntryMapper.ToQuicklistEntryDTO(
                    context.QuicklistEntry.FirstOrDefault(i => i.Id.Equals(id)), quicklistEntryDTO))
                    return quicklistEntryDTO;

                return null;
            }
        }

        public IEnumerable<Guid> LoadKeysByCharacterId(long characterId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    return context.QuicklistEntry.Where(i => i.CharacterId == characterId).Select(qle => qle.Id)
                        .ToList();
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        protected static QuicklistEntryDTO Insert(QuicklistEntryDTO dto, NosGmContext context)
        {
            var entity = new QuicklistEntry();
            QuicklistEntryMapper.ToQuicklistEntry(dto, entity);
            context.Set<QuicklistEntry>().Add(entity);
            context.SaveChanges();
            if (QuicklistEntryMapper.ToQuicklistEntryDTO(entity, dto)) return dto;

            return null;
        }

        protected static QuicklistEntryDTO InsertOrUpdate(NosGmContext context, QuicklistEntryDTO dto)
        {
            var primaryKey = dto.Id;
            var entity = context.Set<QuicklistEntry>().FirstOrDefault(c => c.Id == primaryKey);
            if (entity == null)
                return Insert(dto, context);
            return Update(entity, dto, context);
        }

        protected static QuicklistEntryDTO Update(QuicklistEntry entity, QuicklistEntryDTO inventory,
            NosGmContext context)
        {
            if (entity != null)
            {
                QuicklistEntryMapper.ToQuicklistEntry(inventory, entity);
                context.SaveChanges();
            }

            if (QuicklistEntryMapper.ToQuicklistEntryDTO(entity, inventory)) return inventory;

            return null;
        }

        public async Task<QuicklistEntryDTO> InsertOrUpdateAsync(QuicklistEntryDTO dto)
        {
            try
            {
                using (var context = CreateContext())
                {
                    return await InsertOrUpdateAsync(context, dto).ConfigureAwait(false);
                }
            }
            catch (Exception e)
            {
                Logger.Error($"Message: {e.Message}", e);
                return null;
            }
        }

        protected static async Task<QuicklistEntryDTO> InsertOrUpdateAsync(NosGmContext context, QuicklistEntryDTO dto)
        {
            Guid primaryKey = dto.Id;
            QuicklistEntry entity = context.Set<QuicklistEntry>().FirstOrDefault(c => c.Id == primaryKey);
            if (entity == null)
            {
                return await InsertAsync(dto, context).ConfigureAwait(false);
            }
            else
            {
                return await UpdateAsync(entity, dto, context).ConfigureAwait(false);
            }
        }

        protected static async Task<QuicklistEntryDTO> UpdateAsync(QuicklistEntry entity, QuicklistEntryDTO inventory, NosGmContext context)
        {
            if (entity != null)
            {
                QuicklistEntryMapper.ToQuicklistEntry(inventory, entity);
                await context.SaveChangesAsync().ConfigureAwait(false);
            }

            if (QuicklistEntryMapper.ToQuicklistEntryDTO(entity, inventory))
            {
                return inventory;
            }

            return null;
        }

        protected static async Task<QuicklistEntryDTO> InsertAsync(QuicklistEntryDTO dto, NosGmContext context)
        {
            QuicklistEntry entity = new QuicklistEntry();
            QuicklistEntryMapper.ToQuicklistEntry(dto, entity);
            context.Set<QuicklistEntry>().Add(entity);
            await context.SaveChangesAsync().ConfigureAwait(false);
            if (QuicklistEntryMapper.ToQuicklistEntryDTO(entity, dto))
            {
                return dto;
            }
            return null;
        }

        #endregion
    }
}