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
    public class BattlePassPrizeDAO : IBattlePassPrizeDAO
    {
        private readonly Func<NosGmContext> _createContext;

        public BattlePassPrizeDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        public IEnumerable<BattlePassPrizeDTO> LoadAll()
        {
            using var context = _createContext();
            var result = new List<BattlePassPrizeDTO>();
            foreach (var entity in context.BattlePassPrize)
            {
                var dto = new BattlePassPrizeDTO();
                if (BattlePassPrizeMapper.ToBpQuestDTOPrize(entity, dto)) result.Add(dto);
            }
            return result;
        }
    }
}
#else
using NosGm.DAL.EF;
using NosGm.DAL.EF.Helpers;
using NosGm.DAL.Interface;
using NosGm.Data;
using System.Collections.Generic;

namespace NosGm.DAL.DAO
{
    public class BattlePassPrizeDAO : IBattlePassPrizeDAO
    {
        public IEnumerable<BattlePassPrizeDTO> LoadAll()
        {
            using (NosGmContext context = DataAccessHelper.CreateContext())
            {
                List<BattlePassPrizeDTO> result = new List<BattlePassPrizeDTO>();
                foreach (BattlePassPrize prize in context.BattlePassPrize)
                {
                    BattlePassPrizeDTO dto = new BattlePassPrizeDTO();
                    Mapper.Mappers.BattlePassPrizeMapper.ToBpQuestDTOPrize(prize, dto);
                    result.Add(dto);
                }
                return result;
            }
        }
    }
}
#endif
