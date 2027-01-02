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
using System.Data.Entity;
using System.Linq;

namespace NosGm.DAL.DAO
{
    public class MinigameLogDAO : IMinigameLogDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public MinigameLogDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();

        public SaveResult InsertOrUpdate(ref MinigameLogDTO minigameLog)
        {
            if (minigameLog == null) return SaveResult.Error;
            try
            {
                using var context = CreateContext();
                using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
                var id = minigameLog.MinigameLogId;
                var entity = id == 0 ? null : context.MinigameLog.Find(id);
                if (id != 0 && (entity == null || entity.CharacterId != minigameLog.CharacterId))
                    return SaveResult.Error;
                bool inserting = entity == null;
                if (inserting)
                {
                    entity = new MinigameLog();
                    context.MinigameLog.Add(entity);
                }
                if (!MinigameLogMapper.ToMinigameLog(minigameLog, entity)) return SaveResult.Error;
                context.SaveChanges();
                transaction.Commit();
                MinigameLogMapper.ToMinigameLogDTO(entity, minigameLog);
                return inserting ? SaveResult.Inserted : SaveResult.Updated;
            }
            catch (Exception e) { Logger.Error(e); return SaveResult.Error; }
        }

        public IEnumerable<MinigameLogDTO> LoadByCharacterId(long characterId)
        {
            using var context = CreateContext();
            var result = new List<MinigameLogDTO>();
            foreach (var entity in context.MinigameLog.Where(x => x.CharacterId == characterId))
            {
                var dto = new MinigameLogDTO();
                MinigameLogMapper.ToMinigameLogDTO(entity, dto);
                result.Add(dto);
            }
            return result;
        }

        public MinigameLogDTO LoadById(long minigameLogId)
        {
            using var context = CreateContext();
            var dto = new MinigameLogDTO();
            return MinigameLogMapper.ToMinigameLogDTO(context.MinigameLog.Find(minigameLogId), dto) ? dto : null;
        }
#else
        #region Methods

        public SaveResult InsertOrUpdate(ref MinigameLogDTO minigameLog)
        {
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                {
                    var minigameLogId = minigameLog.MinigameLogId;
                    var entity = context.MinigameLog.FirstOrDefault(c => c.MinigameLogId.Equals(minigameLogId));

                    if (entity == null)
                    {
                        minigameLog = insert(minigameLog, context);
                        return SaveResult.Inserted;
                    }

                    minigameLog = update(entity, minigameLog, context);
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return SaveResult.Error;
            }
        }

        public IEnumerable<MinigameLogDTO> LoadByCharacterId(long characterId)
        {
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                {
                    IEnumerable<MinigameLog> minigameLog =
                        context.MinigameLog.Where(a => a.CharacterId.Equals(characterId)).ToList();
                    if (minigameLog != null)
                    {
                        var result = new List<MinigameLogDTO>();
                        foreach (var input in minigameLog)
                        {
                            var dto = new MinigameLogDTO();
                            if (MinigameLogMapper.ToMinigameLogDTO(input, dto)) result.Add(dto);
                        }

                        return result;
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
            }

            return null;
        }

        public MinigameLogDTO LoadById(long minigameLogId)
        {
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                {
                    var minigameLog = context.MinigameLog.FirstOrDefault(a => a.MinigameLogId.Equals(minigameLogId));
                    if (minigameLog != null)
                    {
                        var minigameLogDTO = new MinigameLogDTO();
                        if (MinigameLogMapper.ToMinigameLogDTO(minigameLog, minigameLogDTO)) return minigameLogDTO;
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
            }

            return null;
        }

        private static MinigameLogDTO insert(MinigameLogDTO account, NosGmContext context)
        {
            var entity = new MinigameLog();
            MinigameLogMapper.ToMinigameLog(account, entity);
            context.MinigameLog.Add(entity);
            context.SaveChanges();
            MinigameLogMapper.ToMinigameLogDTO(entity, account);
            return account;
        }

        private static MinigameLogDTO update(MinigameLog entity, MinigameLogDTO account, NosGmContext context)
        {
            if (entity != null)
            {
                MinigameLogMapper.ToMinigameLog(account, entity);
                context.Entry(entity).State = EntityState.Modified;
                context.SaveChanges();
            }

            if (MinigameLogMapper.ToMinigameLogDTO(entity, account)) return account;

            return null;
        }

        #endregion
#endif
    }
}
