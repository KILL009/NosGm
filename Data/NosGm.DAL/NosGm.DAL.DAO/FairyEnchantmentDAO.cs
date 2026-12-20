#if !NET11_0_OR_GREATER
using NosGm.DAL.DAO.Generic;
#endif
using NosGm.DAL.EF;
#if !NET11_0_OR_GREATER
using NosGm.DAL.EF.Helpers;
#endif
using NosGm.DAL.Interface;
using NosGm.Data;
using NosGm.Mapper.Mappers;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NosGm.DAL.DAO
{
#if NET11_0_OR_GREATER
    public class FairyEnchantmentDAO : IFairyEnchantmentDAO
#else
    public class FairyEnchantmentDAO : GenericDAO<FairyEnchantmentDTO, FairyEnchantment>, IFairyEnchantmentDAO
#endif
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public FairyEnchantmentDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        public void DeleteByEquipmentSerialId(Guid equipmentSerialId)
        {
            using (var context = CreateContext())
            {
#if NET11_0_OR_GREATER
                var remove = context.FairyEnchantment.Where(x => x.EquipmentSerialId == equipmentSerialId).ToList();
#else
                var remove = context.FairyEnchantment.Where(x => x.EquipmentSerialId == equipmentSerialId);
#endif
                context.FairyEnchantment.RemoveRange(remove);
                context.SaveChanges();
            }
        }

        public FairyEnchantmentDTO InsertOrUpdate(FairyEnchantmentDTO dto)
        {
#if NET11_0_OR_GREATER
            if (dto == null) return null;
            InsertOrUpdateFromList(new List<FairyEnchantmentDTO> { dto }, dto.EquipmentSerialId);
            return dto;
#else
            using (var context = CreateContext())
            {
                var result = InsertOrUpdate(context, dto, context.FairyEnchantment, new FairyEnchantmentMapper(), x => x.FairyEnchantmentId == dto.FairyEnchantmentId);
                context.SaveChanges();
                return result;
            }
#endif
        }

        public void InsertOrUpdateFromList(List<FairyEnchantmentDTO> fairyEnchantments, Guid equipmentSerialId)
        {
#if NET11_0_OR_GREATER
            ArgumentNullException.ThrowIfNull(fairyEnchantments);
            if (equipmentSerialId == Guid.Empty)
                throw new ArgumentException("Equipment serial is required.", nameof(equipmentSerialId));
            using var context = CreateContext();
            using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
            var pending = new List<KeyValuePair<FairyEnchantmentDTO, FairyEnchantment>>();
            var seen = new HashSet<long>();
            foreach (var dto in fairyEnchantments)
            {
                if (dto == null) throw new ArgumentException("Null enchantment in batch.", nameof(fairyEnchantments));
                var id = dto.FairyEnchantmentId;
                if (id != 0 && !seen.Add(id)) throw new InvalidOperationException("Duplicate existing enchantment identity.");
                var entity = id == 0 ? null : context.FairyEnchantment.Find(id);
                if (id != 0 && (entity == null || entity.EquipmentSerialId != equipmentSerialId))
                    throw new InvalidOperationException("Enchantment identity does not belong to the selected equipment.");
                if (entity == null)
                {
                    entity = new FairyEnchantment();
                    context.FairyEnchantment.Add(entity);
                }
                if (!FairyEnchantmentMapper.ToEntityStatic(dto, entity))
                    throw new ArgumentException("Unable to map enchantment.", nameof(fairyEnchantments));
                entity.EquipmentSerialId = equipmentSerialId;
                pending.Add(new KeyValuePair<FairyEnchantmentDTO, FairyEnchantment>(dto, entity));
            }
            context.SaveChanges();
            transaction.Commit();
            foreach (var pair in pending) FairyEnchantmentMapper.ToDTOStatic(pair.Value, pair.Key);
#else
            if (!fairyEnchantments.Any()) return;

            using (var context = CreateContext())
            {
                foreach (var dto in fairyEnchantments)
                {
                    dto.EquipmentSerialId = equipmentSerialId;
                    InsertOrUpdate(context, dto, context.FairyEnchantment, new FairyEnchantmentMapper(), x => x.FairyEnchantmentId == dto.FairyEnchantmentId);
                    context.SaveChanges();
                }
            }
#endif
        }

        public IEnumerable<FairyEnchantmentDTO> LoadByEquipmentSerialId(Guid id)
        {
            using (var context = CreateContext())
            {
                var result = new List<FairyEnchantmentDTO>();
                foreach (var entity in context.FairyEnchantment.Where(c => c.EquipmentSerialId == id))
                {
                    var dto = new FairyEnchantmentDTO();
                    FairyEnchantmentMapper.ToDTOStatic(entity, dto);
                    result.Add(dto);
                }

                return result;
            }
        }
    }
}
