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

namespace NosGm.DAL.DAO
{
    public class QuestDAO : IQuestDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public QuestDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public DeleteResult DeleteById(long id)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var deleteEntity = context.Quest.Find(id);
                    if (deleteEntity != null)
                    {
                        context.Quest.Remove(deleteEntity);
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

        public void Insert(List<QuestDTO> questList)
        {
            try
            {
                using (var context = CreateContext())
                {
                    context.Configuration.AutoDetectChangesEnabled = false;
                    foreach (var quest in questList)
                    {
                        var entity = new Quest();
#if NET11_0_OR_GREATER
                        if (!QuestMapper.ToQuest(quest, entity)) throw new ArgumentException("Null quest import entry.");
#else
                        QuestMapper.ToQuest(quest, entity);
#endif
                        context.Quest.Add(entity);
                    }

                    context.Configuration.AutoDetectChangesEnabled = true;
                    context.SaveChanges();
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
#if NET11_0_OR_GREATER
                throw;
#endif
            }
        }

        public QuestDTO InsertOrUpdate(QuestDTO quest)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var entity = context.Quest.Find(quest.QuestId);

                    if (entity == null) return insert(quest, context);
                    return update(entity, quest, context);
                }
            }
            catch (Exception e)
            {
                Logger.Error(string.Format(Language.Instance.GetMessageFromKey("INSERT_ERROR"), quest, e.Message), e);
#if NET11_0_OR_GREATER
                return null;
#else
                return quest;
#endif
            }
        }

        public IEnumerable<QuestDTO> LoadAll()
        {
            using (var context = CreateContext())
            {
                var result = new List<QuestDTO>();
                foreach (var entity in context.Quest)
                {
                    var dto = new QuestDTO();
                    QuestMapper.ToQuestDTO(entity, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public QuestDTO LoadById(long id)
        {
            using (var context = CreateContext())
            {
                var dto = new QuestDTO();
                if (QuestMapper.ToQuestDTO(context.Quest.Find(id), dto)) return dto;

                return null;
            }
        }

        private static QuestDTO insert(QuestDTO quest, NosGmContext context)
        {
            var entity = new Quest();
            QuestMapper.ToQuest(quest, entity);
            context.Quest.Add(entity);
            context.SaveChanges();
            if (QuestMapper.ToQuestDTO(entity, quest)) return quest;

            return null;
        }

        private static QuestDTO update(Quest entity, QuestDTO quest, NosGmContext context)
        {
            if (entity != null)
            {
                QuestMapper.ToQuest(quest, entity);
                context.SaveChanges();
            }

            if (QuestMapper.ToQuestDTO(entity, quest)) return quest;

            return null;
        }

        #endregion
    }
}