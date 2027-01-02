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
    public class CharacterFishDao : ICharacterFishDao
    {
        private readonly Func<NosGmContext> _createContext;

        public CharacterFishDao(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private SaveResult Save(IEnumerable<CharacterFishDto> values, SaveResult result)
        {
            try
            {
                ActivityDaoBatch.Write<CharacterFishDto, CharacterFish>(_createContext, c => c.CharacterFish, values, dto => dto.Id, entity => entity.Id,
                CharacterFIshMapper.ToCharacterFish, (dto, id) => dto.Id = id, (dto, entity) => entity.CharacterId == dto.CharacterId && entity.FishId == dto.FishId);
                return result;
            }
            catch (Exception e) { Logger.Error(e); return SaveResult.Error; }
        }

        public IEnumerable<CharacterFishDto> LoadByCharacterId(long characterId)
        {
            using var context = _createContext();
            var result = new List<CharacterFishDto>();
            foreach (var entity in context.CharacterFish.Where(x => x.CharacterId == characterId))
            {
                var dto = new CharacterFishDto();
                if (CharacterFIshMapper.ToCharacterFishDto(entity, dto)) result.Add(dto);
            }
            return result;
        }

        public SaveResult InsertOrUpdateFromList(IEnumerable<CharacterFishDto> values) => InsertOrUpdate(values);
        public SaveResult InsertOrUpdate(IEnumerable<CharacterFishDto> values) => Save(values, SaveResult.Inserted);
        public SaveResult InsertOrUpdates(CharacterFishDto value) => value == null ? SaveResult.Error :
            Save(new[] { value }, value.Id == 0 ? SaveResult.Inserted : SaveResult.Updated);

        private async Task<SaveResult> SaveAsync(IEnumerable<CharacterFishDto> values, SaveResult result)
        {
            try
            {
                await ActivityDaoBatch.WriteAsync<CharacterFishDto, CharacterFish>(_createContext, c => c.CharacterFish, values, dto => dto.Id, entity => entity.Id,
                CharacterFIshMapper.ToCharacterFish, (dto, id) => dto.Id = id, (dto, entity) => entity.CharacterId == dto.CharacterId && entity.FishId == dto.FishId).ConfigureAwait(false);
                return result;
            }
            catch (Exception e) { Logger.Error(e); return SaveResult.Error; }
        }

        public Task<SaveResult> InsertOrUpdateAsync(IEnumerable<CharacterFishDto> values) => SaveAsync(values, SaveResult.Inserted);
        public Task<SaveResult> InsertOrUpdatesAsync(CharacterFishDto value) => value == null ? Task.FromResult(SaveResult.Error) :
            SaveAsync(new[] { value }, value.Id == 0 ? SaveResult.Inserted : SaveResult.Updated);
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
using System.Threading.Tasks;

namespace NosGm.DAL.DAO
{
    public class CharacterFishDao : ICharacterFishDao
    {
        public IEnumerable<CharacterFishDto> LoadByCharacterId(long characterId)
        {
            var context = DataAccessHelper.CreateContext();
            var result = new List<CharacterFishDto>();
            foreach (var entity in context.CharacterFish.Where(s => s.CharacterId == characterId))
            {
                var dto = new CharacterFishDto();
                Mapper.Mappers.CharacterFIshMapper.ToCharacterFishDto(entity, dto);
                result.Add(dto);
            }
            return result;
        }

        public SaveResult InsertOrUpdateFromList(IEnumerable<CharacterFishDto> fishes)
        {
            try
            {
                var context = DataAccessHelper.CreateContext();

                foreach (var card in fishes)
                {
                    InsertOrUpdate(fishes);
                }
                context.SaveChanges();
                return SaveResult.Inserted;
            }
            catch (Exception e)
            {
                Logger.Log.Error("InsertOrUpdateFromList", e);
                return SaveResult.Error;
            }
        }

        public SaveResult InsertOrUpdate(IEnumerable<CharacterFishDto> fishes)
        {
            try
            {
                var context = DataAccessHelper.CreateContext();
                context.Configuration.AutoDetectChangesEnabled = false;
                foreach (var card in fishes)
                {
                    InsertOrUpdates(card);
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

        public SaveResult InsertOrUpdates(CharacterFishDto card)
        {
            try
            {
                var context = DataAccessHelper.CreateContext();
                long CardId = card.Id;
                var entity = context.CharacterFish.FirstOrDefault(c => c.Id == CardId);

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

        private static CharacterFishDto insert(CharacterFishDto card, NosGmContext context)
        {
            var entity = new CharacterFish();
            Mapper.Mappers.CharacterFIshMapper.ToCharacterFish(card, entity);
            context.CharacterFish.Add(entity);
            context.SaveChanges();
            if (Mapper.Mappers.CharacterFIshMapper.ToCharacterFishDto(entity, card))
            {
                return card;
            }

            return null;
        }

        private static CharacterFishDto update(CharacterFish entity, CharacterFishDto card, NosGmContext context)
        {
            if (entity != null)
            {
                Mapper.Mappers.CharacterFIshMapper.ToCharacterFish(card, entity);
                context.SaveChanges();
            }

            if (Mapper.Mappers.CharacterFIshMapper.ToCharacterFishDto(entity, card))
            {
                return card;
            }

            return null;
        }

        public async Task<SaveResult> InsertOrUpdateAsync(IEnumerable<CharacterFishDto> fishes)
        {
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                {
                    context.Configuration.AutoDetectChangesEnabled = false;
                    foreach (var card in fishes)
                    {
                        InsertOrUpdates(card);
                    }
                    context.Configuration.AutoDetectChangesEnabled = true;
                    await context.SaveChangesAsync().ConfigureAwait(false);
                    return SaveResult.Inserted;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return SaveResult.Error;
            }
        }

        public async Task<SaveResult> InsertOrUpdatesAsync(CharacterFishDto card)
        {
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                {
                    long CardId = card.Id;
                    var entity = context.CharacterFish.FirstOrDefault(c => c.Id == CardId);

                    if (entity == null)
                    {
                        card = await InsertAsync(card, context).ConfigureAwait(false);
                        return SaveResult.Inserted;
                    }

                    card = await UpdateAsync(entity, card, context).ConfigureAwait(false);
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
                Logger.Error(string.Format(Language.Instance.GetMessageFromKey("UPDATE_CARD_ERROR"), card.Id, e.Message), e);
                return SaveResult.Error;
            }
        }

        private static async Task<CharacterFishDto> InsertAsync(CharacterFishDto card, NosGmContext context)
        {
            var entity = new CharacterFish();
            Mapper.Mappers.CharacterFIshMapper.ToCharacterFish(card, entity);
            context.CharacterFish.Add(entity);
            await context.SaveChangesAsync().ConfigureAwait(false);
            if (Mapper.Mappers.CharacterFIshMapper.ToCharacterFishDto(entity, card))
            {
                return card;
            }

            return null;
        }

        private static async Task<CharacterFishDto> UpdateAsync(CharacterFish entity, CharacterFishDto card, NosGmContext context)
        {
            if (entity != null)
            {
                Mapper.Mappers.CharacterFIshMapper.ToCharacterFish(card, entity);
                await context.SaveChangesAsync().ConfigureAwait(false);
            }

            if (Mapper.Mappers.CharacterFIshMapper.ToCharacterFishDto(entity, card))
            {
                return card;
            }

            return null;
        }
    }
}
#endif
