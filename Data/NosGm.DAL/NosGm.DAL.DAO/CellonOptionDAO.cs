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
    public class CellonOptionDAO : ICellonOptionDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public CellonOptionDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public DeleteResult DeleteByEquipmentSerialId(Guid id)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var deleteentities = context.CellonOption.Where(s => s.EquipmentSerialId == id).ToList();
                    if (deleteentities.Count != 0)
                    {
                        context.CellonOption.RemoveRange(deleteentities);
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
                Logger.Error(string.Format(Language.Instance.GetMessageFromKey("DELETE_ERROR"), id, e.Message), e);
                return DeleteResult.Error;
            }
        }

        public IEnumerable<CellonOptionDTO> GetOptionsByWearableInstanceId(Guid wearableInstanceId)
        {
            using (var context = CreateContext())
            {
                var result = new List<CellonOptionDTO>();
                foreach (var entity in context.CellonOption.Where(c => c.EquipmentSerialId == wearableInstanceId))
                {
                    var dto = new CellonOptionDTO();
                    CellonOptionMapper.ToCellonOptionDTO(entity, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public CellonOptionDTO InsertOrUpdate(CellonOptionDTO cellonOption)
        {
#if NET11_0_OR_GREATER
            try
            {
                if (cellonOption == null) return null;
                using var context = CreateContext();
                using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
                var pending = StageEffects(context, new List<CellonOptionDTO> { cellonOption }, cellonOption.EquipmentSerialId);
                context.SaveChanges();
                transaction.Commit();
                PublishEffects(pending);
                return cellonOption;
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
#else
            try
            {
                using (var context = CreateContext())
                {
                    var cellonOptionId = cellonOption.CellonOptionId;
                    var entity = context.CellonOption.FirstOrDefault(c => c.CellonOptionId.Equals(cellonOptionId));

                    if (entity == null)
                    {
                        return insert(cellonOption, context);
                    }

                    return update(entity, cellonOption, context);
                }
            }
            catch (Exception e)
            {
                Logger.Error(
                    string.Format(Language.Instance.GetMessageFromKey("INSERT_ERROR"), cellonOption, e.Message), e);
                return cellonOption;
            }
#endif
        }

        public void InsertOrUpdateFromList(List<CellonOptionDTO> cellonOption, Guid equipmentSerialId)
        {
#if NET11_0_OR_GREATER
            using var context = CreateContext();
            using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
            var pending = StageEffects(context, cellonOption, equipmentSerialId);
            context.SaveChanges();
            transaction.Commit();
            PublishEffects(pending);
#else
            try
            {
                if (!cellonOption.Any()) return;

                using (var context = CreateContext())
                {
                    void insert(CellonOptionDTO cellonoption)
                    {
                        var _entity = new CellonOption();
                        CellonOptionMapper.ToCellonOption(cellonoption, _entity);
                        context.CellonOption.Add(_entity);
                        context.SaveChanges();
                        cellonoption.CellonOptionId = _entity.CellonOptionId;
                    }

                    void update(CellonOption _entity, CellonOptionDTO cellonoption)
                    {
                        if (_entity != null)
                        {
                            CellonOptionMapper.ToCellonOption(cellonoption, _entity);
                        }
                    }

                    foreach (var item in cellonOption)
                    {
                        item.EquipmentSerialId = equipmentSerialId;
                        var entity = context.CellonOption.FirstOrDefault(c => c.CellonOptionId == item.CellonOptionId);

                        if (entity == null)
                        {
                            insert(item);
                        }
                        else
                        {
                            update(entity, item);
                        }
                    }

                    context.SaveChanges();
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
            }
#endif
        }

        private static CellonOptionDTO insert(CellonOptionDTO cellonOption, NosGmContext context)
        {
            var entity = new CellonOption();
            CellonOptionMapper.ToCellonOption(cellonOption, entity);
            context.CellonOption.Add(entity);
            context.SaveChanges();
            if (CellonOptionMapper.ToCellonOptionDTO(entity, cellonOption))
            {
                return cellonOption;
            }

            return null;
        }

        private static CellonOptionDTO update(CellonOption entity, CellonOptionDTO cellonOption, NosGmContext context)
        {
            if (entity != null)
            {
                CellonOptionMapper.ToCellonOption(cellonOption, entity);
                context.SaveChanges();
            }

            if (CellonOptionMapper.ToCellonOptionDTO(entity, cellonOption))
            {
                return cellonOption;
            }

            return null;
        }

        public async Task InsertOrUpdateFromListAsync(List<CellonOptionDTO> cellonOption, Guid equipmentSerialId)
        {
#if NET11_0_OR_GREATER
            using var context = CreateContext();
            using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
            var pending = StageEffects(context, cellonOption, equipmentSerialId);
            await context.SaveChangesAsync().ConfigureAwait(false);
            transaction.Commit();
            PublishEffects(pending);
#else
            try
            {
                if (!cellonOption.Any()) return;

                using (var context = CreateContext())
                {
                    async Task InsertAsync(CellonOptionDTO cellonoption)
                    {
                        var _entity = new CellonOption();
                        CellonOptionMapper.ToCellonOption(cellonoption, _entity);
                        context.CellonOption.Add(_entity);
                        await context.SaveChangesAsync().ConfigureAwait(false);
                        cellonoption.CellonOptionId = _entity.CellonOptionId;
                    }

                    async Task UpdateAsync(CellonOption _entity, CellonOptionDTO cellonoption)
                    {
                        if (_entity != null)
                        {
                            CellonOptionMapper.ToCellonOption(cellonoption, _entity);
                            await context.SaveChangesAsync().ConfigureAwait(false);
                        }
                    }

                    foreach (var item in cellonOption)
                    {
                        item.EquipmentSerialId = equipmentSerialId;
                        var entity = context.CellonOption.FirstOrDefault(c => c.CellonOptionId == item.CellonOptionId);

                        if (entity == null)
                        {
                            await InsertAsync(item).ConfigureAwait(false);
                        }
                        else
                        {
                            await UpdateAsync(entity, item).ConfigureAwait(false);
                        }
                    }

                    await context.SaveChangesAsync().ConfigureAwait(false);
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
            }
#endif
        }

#if NET11_0_OR_GREATER
        // Stage the whole batch before one SQL commit. Existing effect identities
        // belong to their equipment serial; DTO identities are published after commit.
        private static List<KeyValuePair<CellonOptionDTO, CellonOption>> StageEffects(
            NosGmContext context, List<CellonOptionDTO> effects, Guid equipmentSerialId)
        {
            if (effects == null) throw new ArgumentNullException(nameof(effects));
            if (equipmentSerialId == Guid.Empty) throw new ArgumentException("Equipment serial is required.", nameof(equipmentSerialId));
            var pending = new List<KeyValuePair<CellonOptionDTO, CellonOption>>();
            var seen = new HashSet<long>();
            foreach (var dto in effects)
            {
                if (dto == null) throw new ArgumentException("Null effect in batch.", nameof(effects));
                var id = dto.CellonOptionId;
                if (id != 0 && !seen.Add(id)) throw new InvalidOperationException("Duplicate existing effect identity in batch.");
                var entity = id == 0 ? null : context.CellonOption.Find(id);
                if (id != 0 && (entity == null || entity.EquipmentSerialId != equipmentSerialId))
                    throw new InvalidOperationException("Effect identity does not belong to the selected equipment.");
                if (entity == null)
                {
                    entity = new CellonOption();
                    context.CellonOption.Add(entity);
                }
                if (!CellonOptionMapper.ToCellonOption(dto, entity))
                    throw new ArgumentException("Unable to map effect.", nameof(effects));
                entity.EquipmentSerialId = equipmentSerialId;
                pending.Add(new KeyValuePair<CellonOptionDTO, CellonOption>(dto, entity));
            }
            return pending;
        }

        private static void PublishEffects(List<KeyValuePair<CellonOptionDTO, CellonOption>> pending)
        {
            foreach (var pair in pending) CellonOptionMapper.ToCellonOptionDTO(pair.Value, pair.Key);
        }
#endif

        #endregion
    }
}