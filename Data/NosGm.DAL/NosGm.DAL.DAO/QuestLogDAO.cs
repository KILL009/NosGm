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
    public class QuestLogDAO : IQuestLogDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public QuestLogDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

#if NET11_0_OR_GREATER
        private QuestLogDTO Insert(QuestLogDTO questLog, NosGmContext context)
#else
        public QuestLogDTO Insert(QuestLogDTO questLog, NosGmContext context)
#endif
        {
            try
            {
                var entity = new QuestLog();
                QuestLogMapper.ToQuestLog(questLog, entity);
                context.QuestLog.Add(entity);
                context.SaveChanges();
                if (QuestLogMapper.ToQuestLogDTO(entity, questLog)) return questLog;

                return null;
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public SaveResult InsertOrUpdate(ref QuestLogDTO quest)
        {
            try
            {
                using (var context = CreateContext())
                {
#if NET11_0_OR_GREATER
                    using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
#endif
                    var questId = quest.QuestId;
                    var characterId = quest.CharacterId;
#if NET11_0_OR_GREATER
                    var entity = context.QuestLog.SingleOrDefault(c =>
                        c.QuestId.Equals(questId) && c.CharacterId.Equals(characterId));
#else
                    var entity = context.QuestLog.FirstOrDefault(c =>
                        c.QuestId.Equals(questId) && c.CharacterId.Equals(characterId));
#endif

                    if (entity == null)
                    {
                        quest = Insert(quest, context);
#if NET11_0_OR_GREATER
                        if (quest == null) return SaveResult.Error;
#endif
#if NET11_0_OR_GREATER
                        transaction.Commit();
#endif
                        return SaveResult.Inserted;
                    }

                    quest.QuestId = entity.QuestId;
                    quest = Update(entity, quest, context);
#if NET11_0_OR_GREATER
                    if (quest == null) return SaveResult.Error;
#endif
#if NET11_0_OR_GREATER
                    transaction.Commit();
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

        public IEnumerable<QuestLogDTO> LoadByCharacterId(long characterId)
        {
            using (var context = CreateContext())
            {
                var result = new List<QuestLogDTO>();
                foreach (var questLog in context.QuestLog.Where(s => s.CharacterId == characterId))
                {
                    var dto = new QuestLogDTO();
                    QuestLogMapper.ToQuestLogDTO(questLog, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public QuestLogDTO LoadById(long id)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var dto = new QuestLogDTO();
                    if (QuestLogMapper.ToQuestLogDTO(context.QuestLog.FirstOrDefault(i => i.Id.Equals(id)), dto))
                        return dto;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

#if NET11_0_OR_GREATER
        private QuestLogDTO Update(QuestLog old, QuestLogDTO replace, NosGmContext context)
#else
        public QuestLogDTO Update(QuestLog old, QuestLogDTO replace, NosGmContext context)
#endif
        {
            if (old != null)
            {
                QuestLogMapper.ToQuestLog(replace, old);
                context.Entry(old).State = EntityState.Modified;
                context.SaveChanges();
            }

            if (QuestLogMapper.ToQuestLogDTO(old, replace)) return replace;

            return null;
        }

        #endregion
    }
}