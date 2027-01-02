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
    public class BattlePassQuestDAO : IBattlePassQuestDAO
    {
        private readonly Func<NosGmContext> _createContext;

        public BattlePassQuestDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private SaveResult Save(IEnumerable<BattlePassQuestDTO> values, SaveResult result)
        {
            try
            {
                ActivityDaoBatch.Write<BattlePassQuestDTO, BattlePassQuest>(_createContext, c => c.BattlePassQuest, values, dto => dto.BpQuestId, entity => entity.BpQuestId,
                BattlePassQuestMapper.ToBpQuest, (dto, id) => dto.BpQuestId = id, null);
                return result;
            }
            catch (Exception e) { Logger.Error(e); return SaveResult.Error; }
        }

        public IEnumerable<BattlePassQuestDTO> LoadAll()
        {
            using var context = _createContext();
            var result = new List<BattlePassQuestDTO>();
            foreach (var entity in context.BattlePassQuest)
            {
                var dto = new BattlePassQuestDTO();
                if (BattlePassQuestMapper.ToBpQuestDTO(entity, dto)) result.Add(dto);
            }
            return result;
        }

        public SaveResult InsertOrUpdate(ref BattlePassQuestDTO value) => value == null ? SaveResult.Error :
            Save(new[] { value }, value.BpQuestId == 0 ? SaveResult.Inserted : SaveResult.Updated);

        public void Insert(List<BattlePassQuestDTO> values)
        {
            ActivityDaoBatch.Write<BattlePassQuestDTO, BattlePassQuest>(_createContext, c => c.BattlePassQuest, values, dto => dto.BpQuestId, entity => entity.BpQuestId,
                BattlePassQuestMapper.ToBpQuest, (dto, id) => dto.BpQuestId = id, null, insertOnly: true);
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
    public class BattlePassQuestDAO : IBattlePassQuestDAO
    {
        public SaveResult InsertOrUpdate(ref BattlePassQuestDTO battlePassQuest)
        {
            try
            {
                using (NosGmContext context = DataAccessHelper.CreateContext())
                {
                    long id = battlePassQuest.BpQuestId;
                    BattlePassQuest entity = context.BattlePassQuest.FirstOrDefault(c => c.BpQuestId.Equals(id));

                    if (entity == null)
                    {
                        battlePassQuest = Insert(battlePassQuest, context);
                        return SaveResult.Inserted;
                    }
                    battlePassQuest = Update(entity, battlePassQuest, context);
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
                Logger.Error(string.Format(Language.Instance.GetMessageFromKey("UPDATE_ACCOUNT_ERROR"), battlePassQuest.BpQuestId, e.Message), e);
                return SaveResult.Error;
            }
        }

        public IEnumerable<BattlePassQuestDTO> LoadAll()
        {
            using (NosGmContext context = DataAccessHelper.CreateContext())
            {
                List<BattlePassQuestDTO> result = new List<BattlePassQuestDTO>();
                foreach (BattlePassQuest prize in context.BattlePassQuest)
                {
                    BattlePassQuestDTO dto = new BattlePassQuestDTO();
                    Mapper.Mappers.BattlePassQuestMapper.ToBpQuestDTO(prize, dto);
                    result.Add(dto);
                }
                return result;
            }
        }

        private BattlePassQuestDTO Update(BattlePassQuest entity, BattlePassQuestDTO battlePass, NosGmContext connection)
        {
            if (entity != null)
            {
                Mapper.Mappers.BattlePassQuestMapper.ToBpQuest(battlePass, entity);
                connection.SaveChanges();
            }
            if (Mapper.Mappers.BattlePassQuestMapper.ToBpQuestDTO(entity, battlePass))
            {
                return battlePass;
            }

            return null;
        }

        private BattlePassQuestDTO Insert(BattlePassQuestDTO battlePass, NosGmContext connection)
        {
            BattlePassQuest entity = new BattlePassQuest();
            Mapper.Mappers.BattlePassQuestMapper.ToBpQuest(battlePass, entity);
            connection.BattlePassQuest.Add(entity);
            connection.SaveChanges();
            Mapper.Mappers.BattlePassQuestMapper.ToBpQuestDTO(entity, battlePass);
            return battlePass;
        }

        public void Insert(List<BattlePassQuestDTO> battlePassQuests)
        {
            using (NosGmContext context = DataAccessHelper.CreateContext())
            {
                List<BattlePassQuest> battlePasses = new List<BattlePassQuest>();

                foreach (var battlePass in battlePassQuests)
                {
                    BattlePassQuest passQuest = new BattlePassQuest();
                    Mapper.Mappers.BattlePassQuestMapper.ToBpQuest(battlePass, passQuest);
                    battlePasses.Add(passQuest);
                }

                context.BattlePassQuest.AddRange(battlePasses);
                context.SaveChanges();
            }
        }
    }
}
#endif
