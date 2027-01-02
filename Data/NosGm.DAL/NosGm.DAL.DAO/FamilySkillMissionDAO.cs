#if NET11_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NosGm.Core;
using NosGm.DAL.EF;
using NosGm.DAL.Interface;
using NosGm.Data;
using NosGm.Data.Enums;
using NosGm.Domain;
using NosGm.Mapper.Mappers;

namespace NosGm.DAL.DAO
{
    public class FamilySkillMissionDAO : IFamilySkillMissionDAO
    {
        private readonly Func<NosGmContext> _createContext;

        public FamilySkillMissionDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        public void DailyReset(FamilySkillMissionDTO value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            // Preserve the existing reset rule, but publish it only after a durable write.
            var copy = new FamilySkillMissionDTO { FamilySkillMissionId = value.FamilySkillMissionId,
                FamilyId = value.FamilyId, ItemVNum = value.ItemVNum, TotalValue = value.TotalValue,
                Date = value.Date, CurrentValue = (short)(value.ItemVNum < 9604 ? 1 : 0) };
            if (InsertOrUpdate(ref copy) == SaveResult.Error)
                throw new InvalidOperationException("Family mission reset was not persisted.");
            value.FamilySkillMissionId = copy.FamilySkillMissionId;
            value.CurrentValue = copy.CurrentValue;
        }

        public SaveResult InsertOrUpdate(ref FamilySkillMissionDTO value)
        {
            if (value == null) return SaveResult.Error;
            try
            {
                using var context = _createContext();
                using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
                var familyId = value.FamilyId;
                var item = value.ItemVNum;
                var rows = context.FamilySkillMission.Where(x => x.FamilyId == familyId && x.ItemVNum == item).Take(2).ToList();
                if (rows.Count > 1) return SaveResult.Error;
                var entity = rows.SingleOrDefault();
                if (value.FamilySkillMissionId != 0 &&
                    (entity == null || entity.FamilySkillMissionId != value.FamilySkillMissionId)) return SaveResult.Error;
                bool inserting = entity == null;
                if (inserting)
                {
                    entity = new FamilySkillMission();
                    context.FamilySkillMission.Add(entity);
                }
                if (!FamilySkillMissionMapper.ToFamilySkillMission(value, entity)) return SaveResult.Error;
                context.SaveChanges();
                transaction.Commit();
                FamilySkillMissionMapper.ToFamilySkillMissionDTO(entity, value);
                return inserting ? SaveResult.Inserted : SaveResult.Updated;
            }
            catch (Exception e) { Logger.Error(e); return SaveResult.Error; }
        }

        public DeleteResult Delete(long itemVNum, long familyId)
        {
            try
            {
                using var context = _createContext();
                using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
                var rows = context.FamilySkillMission.Where(x => x.FamilyId == familyId && x.ItemVNum == itemVNum).Take(2).ToList();
                if (rows.Count == 0) return DeleteResult.NotFound;
                if (rows.Count != 1) return DeleteResult.Error;
                context.FamilySkillMission.Remove(rows[0]);
                context.SaveChanges();
                transaction.Commit();
                return DeleteResult.Deleted;
            }
            catch (Exception e) { Logger.Error(e); return DeleteResult.Error; }
        }

        public IList<FamilySkillMissionDTO> LoadByFamilyId(long familyId)
        {
            using var context = _createContext();
            return Project(context.FamilySkillMission.Where(x => x.FamilyId == familyId));
        }

        public IEnumerable<FamilySkillMissionDTO> LoadAll()
        {
            using var context = _createContext();
            return Project(context.FamilySkillMission);
        }

        private static List<FamilySkillMissionDTO> Project(IEnumerable<FamilySkillMission> entities)
        {
            var result = new List<FamilySkillMissionDTO>();
            foreach (var entity in entities)
            {
                var dto = new FamilySkillMissionDTO();
                if (FamilySkillMissionMapper.ToFamilySkillMissionDTO(entity, dto)) result.Add(dto);
            }
            return result;
        }
    }
}
#else
using NosGm.Core;
using NosGm.DAL.EF;
using NosGm.DAL.EF.Helpers;
using NosGm.DAL.Interface;
using NosGm.Data;
using NosGm.Data.Enums;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NosGm.DAL.DAO
{
    public class FamilySkillMissionDAO : IFamilySkillMissionDAO
    {
        public void DailyReset(FamilySkillMissionDTO fsm)
        {
            try
            {
                fsm.CurrentValue = (short)(fsm.ItemVNum < 9604 ? 1 : 0);
                InsertOrUpdate(ref fsm);

            }
            catch (Exception e)
            {
                Logger.Error(string.Format(Language.Instance.GetMessageFromKey("INSERT_ERROR"), "famskillmission", e.Message), e);
            }
        }
        public DeleteResult Delete(long itemVNum, long familyId)
        {
            try
            {
                using (NosGmContext context = DataAccessHelper.CreateContext())
                {
                    FamilySkillMission famskillmission = context.FamilySkillMission.FirstOrDefault(c => c.ItemVNum.Equals(itemVNum) && c.FamilyId.Equals(familyId));

                    if (famskillmission != null)
                    {
                        context.FamilySkillMission.Remove(famskillmission);
                        context.SaveChanges();
                    }

                    return DeleteResult.Deleted;
                }
            }
            catch (Exception e)
            {
                Logger.Error(string.Format(Language.Instance.GetMessageFromKey("DELETE_ERROR"), "famskillmission", e.Message), e);
                return DeleteResult.Error;
            }
        }

        public SaveResult InsertOrUpdate(ref FamilySkillMissionDTO familySkillMission)
        {
            try
            {
                using (NosGmContext context = DataAccessHelper.CreateContext())
                {
                    short ItemVNum = familySkillMission.ItemVNum;
                    long FamilyId = familySkillMission.FamilyId;
                    FamilySkillMission entity = context.FamilySkillMission.FirstOrDefault(c => c.ItemVNum.Equals(ItemVNum) && c.FamilyId.Equals(FamilyId));

                    if (entity == null)
                    {
                        familySkillMission = Insert(familySkillMission, context);
                        return SaveResult.Inserted;
                    }

                    familySkillMission = Update(entity, familySkillMission, context);
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
                Logger.Error(string.Format(Language.Instance.GetMessageFromKey("UPDATE_FamilySkillMission_ERROR"), familySkillMission.FamilySkillMissionId, e.Message), e);
                return SaveResult.Error;
            }
        }

        public IList<FamilySkillMissionDTO> LoadByFamilyId(long familyId)
        {
            using (NosGmContext context = DataAccessHelper.CreateContext())
            {
                List<FamilySkillMissionDTO> result = new List<FamilySkillMissionDTO>();
                foreach (FamilySkillMission entity in context.FamilySkillMission.Where(fs => fs.FamilyId.Equals(familyId)))
                {
                    FamilySkillMissionDTO dto = new FamilySkillMissionDTO();
                    Mapper.Mappers.FamilySkillMissionMapper.ToFamilySkillMissionDTO(entity, dto);
                    result.Add(dto);
                }
                return result;
            }
        }
        public IEnumerable<FamilySkillMissionDTO> LoadAll()
        {
            using (NosGmContext context = DataAccessHelper.CreateContext())
            {
                List<FamilySkillMissionDTO> result = new List<FamilySkillMissionDTO>();
                foreach (FamilySkillMission FamilySkillMission in context.FamilySkillMission)
                {
                    FamilySkillMissionDTO dto = new FamilySkillMissionDTO();
                    Mapper.Mappers.FamilySkillMissionMapper.ToFamilySkillMissionDTO(FamilySkillMission, dto);
                    result.Add(dto);
                }
                return result;
            }
        }

        private static FamilySkillMissionDTO Insert(FamilySkillMissionDTO famskillmission, NosGmContext context)
        {
            FamilySkillMission entity = new FamilySkillMission();
            Mapper.Mappers.FamilySkillMissionMapper.ToFamilySkillMission(famskillmission, entity);
            context.FamilySkillMission.Add(entity);
            context.SaveChanges();
            if (Mapper.Mappers.FamilySkillMissionMapper.ToFamilySkillMissionDTO(entity, famskillmission))
            {
                return famskillmission;
            }

            return null;
        }

        private static FamilySkillMissionDTO Update(FamilySkillMission entity, FamilySkillMissionDTO famskillmission, NosGmContext context)
        {
            if (entity != null)
            {
                Mapper.Mappers.FamilySkillMissionMapper.ToFamilySkillMission(famskillmission, entity);
                context.SaveChanges();
            }

            if (Mapper.Mappers.FamilySkillMissionMapper.ToFamilySkillMissionDTO(entity, famskillmission))
            {
                return famskillmission;
            }

            return null;
        }
    }
}
#endif
