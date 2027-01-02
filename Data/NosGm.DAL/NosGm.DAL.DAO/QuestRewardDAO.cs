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
    public class QuestRewardDAO : IQuestRewardDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public QuestRewardDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public void Insert(List<QuestRewardDTO> questRewards)
        {
            try
            {
                using (var context = CreateContext())
                {
                    context.Configuration.AutoDetectChangesEnabled = false;
                    foreach (var rewards in questRewards)
                    {
                        var entity = new QuestReward();
#if NET11_0_OR_GREATER
                        if (!QuestRewardMapper.ToQuestReward(rewards, entity)) throw new ArgumentException("Null quest import entry.");
#else
                        QuestRewardMapper.ToQuestReward(rewards, entity);
#endif
                        context.QuestReward.Add(entity);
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

        public QuestRewardDTO Insert(QuestRewardDTO questReward)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var entity = new QuestReward();
#if NET11_0_OR_GREATER
                    if (!QuestRewardMapper.ToQuestReward(questReward, entity)) return null;
#else
                    QuestRewardMapper.ToQuestReward(questReward, entity);
#endif
                    context.QuestReward.Add(entity);
                    context.SaveChanges();
                    if (QuestRewardMapper.ToQuestRewardDTO(entity, questReward)) return questReward;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public List<QuestRewardDTO> LoadAll()
        {
            using (var context = CreateContext())
            {
                var result = new List<QuestRewardDTO>();
                foreach (var entity in context.QuestReward)
                {
                    var dto = new QuestRewardDTO();
                    QuestRewardMapper.ToQuestRewardDTO(entity, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public IEnumerable<QuestRewardDTO> LoadByQuestId(long questId)
        {
            using (var context = CreateContext())
            {
                var result = new List<QuestRewardDTO>();
                foreach (var reward in context.QuestReward.Where(s => s.QuestId == questId))
                {
                    var dto = new QuestRewardDTO();
                    QuestRewardMapper.ToQuestRewardDTO(reward, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        #endregion
    }
}