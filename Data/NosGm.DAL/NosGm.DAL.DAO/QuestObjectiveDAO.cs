using NosGm.Core;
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
    public class QuestObjectiveDAO : IQuestObjectiveDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public QuestObjectiveDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public void Insert(List<QuestObjectiveDTO> quests)
        {
            try
            {
                using (var context = CreateContext())
                {
                    context.Configuration.AutoDetectChangesEnabled = false;
                    foreach (var quest in quests)
                    {
                        var entity = new QuestObjective();
#if NET11_0_OR_GREATER
                        if (!QuestObjectiveMapper.ToQuestObjective(quest, entity)) throw new ArgumentException("Null quest import entry.");
#else
                        QuestObjectiveMapper.ToQuestObjective(quest, entity);
#endif
                        context.QuestObjective.Add(entity);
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

        public QuestObjectiveDTO Insert(QuestObjectiveDTO questObjective)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var entity = new QuestObjective();
#if NET11_0_OR_GREATER
                    if (!QuestObjectiveMapper.ToQuestObjective(questObjective, entity)) return null;
#else
                    QuestObjectiveMapper.ToQuestObjective(questObjective, entity);
#endif
                    context.QuestObjective.Add(entity);
                    context.SaveChanges();
                    if (QuestObjectiveMapper.ToQuestObjectiveDTO(entity, questObjective)) return questObjective;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public List<QuestObjectiveDTO> LoadAll()
        {
            using (var context = CreateContext())
            {
                var result = new List<QuestObjectiveDTO>();
                foreach (var questObjective in context.QuestObjective)
                {
                    var dto = new QuestObjectiveDTO();
                    QuestObjectiveMapper.ToQuestObjectiveDTO(questObjective, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public IEnumerable<QuestObjectiveDTO> LoadByQuestId(long questId)
        {
            using (var context = CreateContext())
            {
                var result = new List<QuestObjectiveDTO>();
                foreach (var questObjective in context.QuestObjective.Where(s => s.QuestId == questId))
                {
                    var dto = new QuestObjectiveDTO();
                    QuestObjectiveMapper.ToQuestObjectiveDTO(questObjective, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        #endregion
    }
}