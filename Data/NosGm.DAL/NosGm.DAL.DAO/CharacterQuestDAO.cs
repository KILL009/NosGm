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
    public class CharacterQuestDAO : ICharacterQuestDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public CharacterQuestDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public DeleteResult Delete(long characterId, long questId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var charQuest = context.CharacterQuest.FirstOrDefault(i => i.CharacterId == characterId && i.QuestId == questId);
                    if (charQuest != null)
                    {
#if NET11_0_OR_GREATER
                        context.CharacterQuest.Remove(charQuest);
                        context.SaveChanges();
#else
                        context.CharacterQuest.DeleteByKey(charQuest);

                        //context.CharacterQuest.Remove(charQuest);
                        //context.SaveChanges();
#endif
                    }
#if NET11_0_OR_GREATER
                    else return DeleteResult.NotFound;
#endif

                    return DeleteResult.Deleted;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return DeleteResult.Error;
            }
        }

        public CharacterQuestDTO InsertOrUpdate(CharacterQuestDTO charQuest)
        {
            try
            {
                using (var context = CreateContext())
                {
                    return InsertOrUpdate(context, charQuest);
                }
            }
            catch (Exception e)
            {
                Logger.Error($"Message: {e.Message}", e);
                return null;
            }
        }

        public IEnumerable<CharacterQuestDTO> LoadByCharacterId(long characterId)
        {
            using (var context = CreateContext())
            {
                var result = new List<CharacterQuestDTO>();
                foreach (var charQuest in context.CharacterQuest.Where(s => s.CharacterId == characterId))
                {
                    var dto = new CharacterQuestDTO();
                    CharacterQuestMapper.ToCharacterQuestDTO(charQuest, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public IEnumerable<Guid> LoadKeysByCharacterId(long characterId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    return context.CharacterQuest.Where(i => i.CharacterId == characterId).Select(c => c.Id).ToList();
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        protected static CharacterQuestDTO InsertOrUpdate(NosGmContext context, CharacterQuestDTO dto)
        {
            var primaryKey = dto.Id;
            var entity = context.Set<CharacterQuest>().FirstOrDefault(c => c.Id == primaryKey);
            if (entity == null)
                return Insert(dto, context);
#if NET11_0_OR_GREATER
            // The existing progress identity cannot be reassigned to another character/quest.
            if (entity.CharacterId != dto.CharacterId || entity.QuestId != dto.QuestId)
                return null;
#endif
            return Update(entity, dto, context);
        }

        private static CharacterQuestDTO Insert(CharacterQuestDTO charQuest, NosGmContext context)
        {
            var entity = new CharacterQuest();
            CharacterQuestMapper.ToCharacterQuest(charQuest, entity);
            context.CharacterQuest.Add(entity);
            context.SaveChanges();
            if (CharacterQuestMapper.ToCharacterQuestDTO(entity, charQuest)) return charQuest;

            return null;
        }

        private static CharacterQuestDTO Update(CharacterQuest entity, CharacterQuestDTO charQuest,
            NosGmContext context)
        {
            if (entity != null)
            {
                CharacterQuestMapper.ToCharacterQuest(charQuest, entity);
                context.SaveChanges();
            }

            if (CharacterQuestMapper.ToCharacterQuestDTO(entity, charQuest)) return charQuest;

            return null;
        }

        #endregion
    }
}