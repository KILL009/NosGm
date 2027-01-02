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
    public class FishingInformationsDao : IFishingInformationsDao
    {
        private readonly Func<NosGmContext> _createContext;

        public FishingInformationsDao(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private SaveResult Save(IEnumerable<FishingInformationsDto> values, SaveResult result)
        {
            try
            {
                ActivityDaoBatch.Write<FishingInformationsDto, FishingInformations>(_createContext, c => c.FishingInformations, values, dto => dto.Id, entity => entity.Id,
                FishingInformationsMapper.ToFishingInformations, (dto, id) => dto.Id = id, null);
                return result;
            }
            catch (Exception e) { Logger.Error(e); return SaveResult.Error; }
        }

        public IEnumerable<FishingInformationsDto> LoadAll()
        {
            using var context = _createContext();
            var result = new List<FishingInformationsDto>();
            foreach (var entity in context.FishingInformations)
            {
                var dto = new FishingInformationsDto();
                if (FishingInformationsMapper.ToFishingInformationsDto(entity, dto)) result.Add(dto);
            }
            return result;
        }

        public SaveResult InsertorUpdate(List<FishingInformationsDto> values) => Save(values, SaveResult.Inserted);
        public SaveResult InsertOrUpdate(FishingInformationsDto value) => value == null ? SaveResult.Error :
            Save(new[] { value }, value.Id == 0 ? SaveResult.Inserted : SaveResult.Updated);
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
    public class FishingInformationsDao : IFishingInformationsDao
    {
        public SaveResult InsertorUpdate(List<FishingInformationsDto> fishes)
        {
            try
            {
                var context = DataAccessHelper.CreateContext();
                context.Configuration.AutoDetectChangesEnabled = false;
                foreach (var card in fishes)
                {
                    InsertOrUpdate(card);
                }
                context.Configuration.AutoDetectChangesEnabled = true;
                context.SaveChanges();
                return SaveResult.Inserted;
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return SaveResult.Error;
            }
        }

        public IEnumerable<FishingInformationsDto> LoadAll()
        {
            var context = DataAccessHelper.CreateContext();
            var result = new List<FishingInformationsDto>();
            foreach (var entity in context.FishingInformations)
            {
                var dto = new FishingInformationsDto();
                Mapper.Mappers.FishingInformationsMapper.ToFishingInformationsDto(entity, dto);
                result.Add(dto);
            }
            return result;
        }

        public SaveResult InsertOrUpdate(FishingInformationsDto card)
        {
            try
            {
                var context = DataAccessHelper.CreateContext();
                long CardId = card.Id;
                var entity = context.FishingInformations.FirstOrDefault(c => c.Id == CardId);

                if (entity == null)
                {
                    card = insert(card, context);
                    return SaveResult.Inserted;
                }

                card = update(entity, card, context);
                return SaveResult.Updated;
            }
            catch (Exception e)
            {
                Logger.Error(string.Format(Language.Instance.GetMessageFromKey("UPDATE_CARD_ERROR"), card.Id, e.Message), e);
                return SaveResult.Error;
            }
        }

        private static FishingInformationsDto insert(FishingInformationsDto card, NosGmContext context)
        {
            var entity = new FishingInformations();
            Mapper.Mappers.FishingInformationsMapper.ToFishingInformations(card, entity);
            context.FishingInformations.Add(entity);
            context.SaveChanges();
            if (Mapper.Mappers.FishingInformationsMapper.ToFishingInformationsDto(entity, card))
            {
                return card;
            }

            return null;
        }

        private static FishingInformationsDto update(FishingInformations entity, FishingInformationsDto card, NosGmContext context)
        {
            if (entity != null)
            {
                Mapper.Mappers.FishingInformationsMapper.ToFishingInformations(card, entity);
                context.SaveChanges();
            }

            if (Mapper.Mappers.FishingInformationsMapper.ToFishingInformationsDto(entity, card))
            {
                return card;
            }

            return null;
        }
    }
}
#endif
