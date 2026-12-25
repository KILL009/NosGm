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
    public class FamilyLogDAO : IFamilyLogDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public FamilyLogDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public DeleteResult Delete(long familyLogId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var famlog = context.FamilyLog.FirstOrDefault(c => c.FamilyLogId.Equals(familyLogId));

                    if (famlog != null)
                    {
                        context.FamilyLog.Remove(famlog);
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
                Logger.Error(string.Format(Language.Instance.GetMessageFromKey("DELETE_ERROR"), familyLogId, e.Message),
                    e);
                return DeleteResult.Error;
            }
        }

        public SaveResult InsertOrUpdate(ref FamilyLogDTO familyLog)
        {
            try
            {
                using (var context = CreateContext())
                {
#if NET11_0_OR_GREATER
                    if (familyLog == null) return SaveResult.Error;
#endif
                    var FamilyLog = familyLog.FamilyLogId;
                    var entity = context.FamilyLog.FirstOrDefault(c => c.FamilyLogId.Equals(FamilyLog));

#if NET11_0_OR_GREATER
                    if (entity != null && (entity.FamilyId != familyLog.FamilyId)) return SaveResult.Error;
                    if (entity == null && FamilyLog != 0) return SaveResult.Error;
#endif
                    if (entity == null)
                    {
                        familyLog = insert(familyLog, context);
#if NET11_0_OR_GREATER
                        if (familyLog == null) return SaveResult.Error;
#endif
                        return SaveResult.Inserted;
                    }

                    familyLog = update(entity, familyLog, context);
#if NET11_0_OR_GREATER
                    if (familyLog == null) return SaveResult.Error;
#endif
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
#if NET11_0_OR_GREATER
                Logger.Error(e);
#else
                Logger.Error(
                    string.Format(Language.Instance.GetMessageFromKey("UPDATE_FAMILYLOG_ERROR"), familyLog.FamilyLogId,
                        e.Message), e);
#endif
                return SaveResult.Error;
            }
        }

        public IEnumerable<FamilyLogDTO> LoadByFamilyId(long familyId)
        {
            using (var context = CreateContext())
            {
                var result = new List<FamilyLogDTO>();
                foreach (var familylog in context.FamilyLog.Where(fc => fc.FamilyId.Equals(familyId)))
                {
                    var dto = new FamilyLogDTO();
                    FamilyLogMapper.ToFamilyLogDTO(familylog, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        private static FamilyLogDTO insert(FamilyLogDTO famlog, NosGmContext context)
        {
            var entity = new FamilyLog();
            FamilyLogMapper.ToFamilyLog(famlog, entity);
            context.FamilyLog.Add(entity);
            context.SaveChanges();
            if (FamilyLogMapper.ToFamilyLogDTO(entity, famlog)) return famlog;

            return null;
        }

        private static FamilyLogDTO update(FamilyLog entity, FamilyLogDTO famlog, NosGmContext context)
        {
            if (entity != null)
            {
                FamilyLogMapper.ToFamilyLog(famlog, entity);
                context.SaveChanges();
            }

            if (FamilyLogMapper.ToFamilyLogDTO(entity, famlog)) return famlog;

            return null;
        }

        #endregion
    }
}