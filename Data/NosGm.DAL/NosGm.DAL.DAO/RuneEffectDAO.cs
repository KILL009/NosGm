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
    public class RuneEffectDAO : IRuneEffectDAO
#else
    public class RuneEffectDAO : GenericDAO<RuneEffectDTO, RuneEffect>, IRuneEffectDAO
#endif
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public RuneEffectDAO(Func<NosGmContext> createContext)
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
                var remove = context.RuneEffects.Where(x => x.EquipmentSerialId == equipmentSerialId).ToList();
#else
                var remove = context.RuneEffects.Where(x => x.EquipmentSerialId == equipmentSerialId);
#endif
                context.RuneEffects.RemoveRange(remove);
                context.SaveChanges();
            }
        }

        public RuneEffectDTO InsertOrUpdate(RuneEffectDTO dto)
        {
#if NET11_0_OR_GREATER
            if (dto == null) return null;
            using var context = CreateContext();
            using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
            var pending = StageEffects(context, new List<RuneEffectDTO> { dto }, dto.EquipmentSerialId);
            context.SaveChanges();
            transaction.Commit();
            PublishEffects(pending);
            return dto;
#else
            using (var context = CreateContext())
            {
                var result = InsertOrUpdate(context, dto, context.RuneEffects, new RuneEffectMapper(), x => x.RuneEffectId == dto.RuneEffectId);
                context.SaveChanges();
                return result;
            }
#endif
        }

        public void InsertOrUpdateFromList(List<RuneEffectDTO> runeEffects, Guid equipmentSerialId)
        {
#if NET11_0_OR_GREATER
            using var context = CreateContext();
            using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
            var pending = StageEffects(context, runeEffects, equipmentSerialId);
            context.SaveChanges();
            transaction.Commit();
            PublishEffects(pending);
#else
            if (!runeEffects.Any()) return;

            using (var context = CreateContext())
            {
                foreach (var dto in runeEffects)
                {
                    dto.EquipmentSerialId = equipmentSerialId;
                    InsertOrUpdate(context, dto, context.RuneEffects, new RuneEffectMapper(), x => x.RuneEffectId == dto.RuneEffectId);
                    context.SaveChanges();
                }
            }
#endif
        }

        public IEnumerable<RuneEffectDTO> LoadByEquipmentSerialId(Guid id)
        {
            using (var context = CreateContext())
            {
                var result = new List<RuneEffectDTO>();
                foreach (var entity in context.RuneEffects.Where(c => c.EquipmentSerialId == id))
                {
                    var dto = new RuneEffectDTO();
                    RuneEffectMapper.ToDTOStatic(entity, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

#if NET11_0_OR_GREATER
        // Stage the whole batch before one SQL commit. Existing effect identities
        // belong to their equipment serial; DTO identities are published after commit.
        private static List<KeyValuePair<RuneEffectDTO, RuneEffect>> StageEffects(
            NosGmContext context, List<RuneEffectDTO> effects, Guid equipmentSerialId)
        {
            if (effects == null) throw new ArgumentNullException(nameof(effects));
            if (equipmentSerialId == Guid.Empty) throw new ArgumentException("Equipment serial is required.", nameof(equipmentSerialId));
            var pending = new List<KeyValuePair<RuneEffectDTO, RuneEffect>>();
            var seen = new HashSet<int>();
            foreach (var dto in effects)
            {
                if (dto == null) throw new ArgumentException("Null effect in batch.", nameof(effects));
                var id = dto.RuneEffectId;
                if (id != 0 && !seen.Add(id)) throw new InvalidOperationException("Duplicate existing effect identity in batch.");
                var entity = id == 0 ? null : context.RuneEffects.Find(id);
                if (id != 0 && (entity == null || entity.EquipmentSerialId != equipmentSerialId))
                    throw new InvalidOperationException("Effect identity does not belong to the selected equipment.");
                if (entity == null)
                {
                    entity = new RuneEffect();
                    context.RuneEffects.Add(entity);
                }
                if (!RuneEffectMapper.ToEntityStatic(dto, entity))
                    throw new ArgumentException("Unable to map effect.", nameof(effects));
                entity.EquipmentSerialId = equipmentSerialId;
                pending.Add(new KeyValuePair<RuneEffectDTO, RuneEffect>(dto, entity));
            }
            return pending;
        }

        private static void PublishEffects(List<KeyValuePair<RuneEffectDTO, RuneEffect>> pending)
        {
            foreach (var pair in pending) RuneEffectMapper.ToDTOStatic(pair.Value, pair.Key);
        }
#endif
    }
}
