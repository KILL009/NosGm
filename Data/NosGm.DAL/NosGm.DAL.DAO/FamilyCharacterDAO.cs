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
    public class FamilyCharacterDAO : IFamilyCharacterDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public FamilyCharacterDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public DeleteResult Delete(long characterId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var familyCharacter = context.FamilyCharacter.FirstOrDefault(c => c.CharacterId == characterId);

                    if (familyCharacter == null) return DeleteResult.NotFound;

                    context.FamilyCharacter.Remove(familyCharacter);
                    context.SaveChanges();

                    return DeleteResult.Deleted;
                }
            }
            catch (Exception e)
            {
                Logger.Error(
                    string.Format(Language.Instance.GetMessageFromKey("DELETE_FAMILYCHARACTER_ERROR"), e.Message), e);
                return DeleteResult.Error;
            }
        }

        public SaveResult InsertOrUpdate(ref FamilyCharacterDTO character)
        {
            try
            {
                using (var context = CreateContext())
                {
#if NET11_0_OR_GREATER
                    if (character == null) return SaveResult.Error;
#endif
#if NET11_0_OR_GREATER
                    using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
#endif
                    var familyCharacterId = character.FamilyCharacterId;
                    var entity =
                        context.FamilyCharacter.FirstOrDefault(c => c.FamilyCharacterId.Equals(familyCharacterId));

#if NET11_0_OR_GREATER
                    var characterId = character.CharacterId;
                    if ((entity != null && entity.CharacterId != characterId) ||
                        context.FamilyCharacter.Any(c => c.CharacterId == characterId && c.FamilyCharacterId != familyCharacterId))
                        return SaveResult.Error;
                    if (entity == null && familyCharacterId != 0) return SaveResult.Error;
#endif
                    if (entity == null)
                    {
                        character = insert(character, context);
#if NET11_0_OR_GREATER
                        if (character == null) return SaveResult.Error;
#endif
#if NET11_0_OR_GREATER
                        transaction.Commit();
#endif
                        return SaveResult.Inserted;
                    }

                    character = update(entity, character, context);
#if NET11_0_OR_GREATER
                    if (character == null) return SaveResult.Error;
#endif
#if NET11_0_OR_GREATER
                    transaction.Commit();
#endif
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
#if NET11_0_OR_GREATER
                Logger.Error(e);
#else
                Logger.Error(string.Format(Language.Instance.GetMessageFromKey("INSERT_ERROR"), character, e.Message),
                    e);
#endif
                return SaveResult.Error;
            }
        }

        public FamilyCharacterDTO LoadByCharacterId(long characterId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var dto = new FamilyCharacterDTO();
                    if (FamilyCharacterMapper.ToFamilyCharacterDTO(
                        context.FamilyCharacter.FirstOrDefault(c => c.CharacterId == characterId), dto)) return dto;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public IList<FamilyCharacterDTO> LoadByFamilyId(long familyId)
        {
            using (var context = CreateContext())
            {
                var result = new List<FamilyCharacterDTO>();
                foreach (var entity in context.FamilyCharacter.Where(fc => fc.FamilyId.Equals(familyId)))
                {
                    var dto = new FamilyCharacterDTO();
                    FamilyCharacterMapper.ToFamilyCharacterDTO(entity, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public FamilyCharacterDTO LoadById(long familyCharacterId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var dto = new FamilyCharacterDTO();
                    if (FamilyCharacterMapper.ToFamilyCharacterDTO(
                        context.FamilyCharacter.FirstOrDefault(c => c.FamilyCharacterId.Equals(familyCharacterId)),
                        dto)) return dto;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        private static FamilyCharacterDTO insert(FamilyCharacterDTO character, NosGmContext context)
        {
            var entity = new FamilyCharacter();
            FamilyCharacterMapper.ToFamilyCharacter(character, entity);
            context.FamilyCharacter.Add(entity);
            context.SaveChanges();
            if (FamilyCharacterMapper.ToFamilyCharacterDTO(entity, character)) return character;

            return null;
        }

        private static FamilyCharacterDTO update(FamilyCharacter entity, FamilyCharacterDTO character,
            NosGmContext context)
        {
            if (entity != null)
            {
                FamilyCharacterMapper.ToFamilyCharacter(character, entity);
                context.SaveChanges();
            }

            if (FamilyCharacterMapper.ToFamilyCharacterDTO(entity, character)) return character;

            return null;
        }

        #endregion
    }
}