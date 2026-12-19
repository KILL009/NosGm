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
    public class CharacterRelationDAO : ICharacterRelationDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public CharacterRelationDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public DeleteResult Delete(long characterRelationId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var relation =
                        context.CharacterRelation.SingleOrDefault(
                            c => c.CharacterRelationId.Equals(characterRelationId));

                    if (relation != null)
                    {
                        context.CharacterRelation.Remove(relation);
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
                Logger.Error(
                    string.Format(Language.Instance.GetMessageFromKey("DELETE_CHARACTER_ERROR"), characterRelationId,
                        e.Message), e);
                return DeleteResult.Error;
            }
        }

        public SaveResult InsertOrUpdate(ref CharacterRelationDTO characterRelation)
        {
            try
            {
                using (var context = CreateContext())
                {
#if NET11_0_OR_GREATER
                    using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
#endif
                    var characterId = characterRelation.CharacterId;
                    var relatedCharacterId = characterRelation.RelatedCharacterId;
#if NET11_0_OR_GREATER
                    var entity = context.CharacterRelation.SingleOrDefault(c =>
                        c.CharacterId.Equals(characterId) && c.RelatedCharacterId.Equals(relatedCharacterId));
#else
                    var entity = context.CharacterRelation.FirstOrDefault(c =>
                        c.CharacterId.Equals(characterId) && c.RelatedCharacterId.Equals(relatedCharacterId));
#endif

                    if (entity == null)
                    {
                        characterRelation = insert(characterRelation, context);
#if NET11_0_OR_GREATER
                        if (characterRelation == null) return SaveResult.Error;
#endif
#if NET11_0_OR_GREATER
                        transaction.Commit();
#endif
                        return SaveResult.Inserted;
                    }

                    characterRelation.CharacterRelationId = entity.CharacterRelationId;
                    characterRelation = update(entity, characterRelation, context);
#if NET11_0_OR_GREATER
                    if (characterRelation == null) return SaveResult.Error;
#endif
#if NET11_0_OR_GREATER
                    transaction.Commit();
#endif
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
                Logger.Error(
                    string.Format(Language.Instance.GetMessageFromKey("UPDATE_CHARACTERRELATION_ERROR"),
                        characterRelation.CharacterRelationId, e.Message), e);
                return SaveResult.Error;
            }
        }

        public IEnumerable<CharacterRelationDTO> LoadAll()
        {
            using (var context = CreateContext())
            {
                var result = new List<CharacterRelationDTO>();
                foreach (var entity in context.CharacterRelation)
                {
                    var dto = new CharacterRelationDTO();
                    CharacterRelationMapper.ToCharacterRelationDTO(entity, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public CharacterRelationDTO LoadById(long characterId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var dto = new CharacterRelationDTO();
                    if (CharacterRelationMapper.ToCharacterRelationDTO(
                        context.CharacterRelation.FirstOrDefault(s => s.CharacterRelationId.Equals(characterId)), dto))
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

        private static CharacterRelationDTO insert(CharacterRelationDTO relation, NosGmContext context)
        {
            var entity = new CharacterRelation();
            CharacterRelationMapper.ToCharacterRelation(relation, entity);
            context.CharacterRelation.Add(entity);
            context.SaveChanges();
            if (CharacterRelationMapper.ToCharacterRelationDTO(entity, relation)) return relation;

            return null;
        }

        private static CharacterRelationDTO update(CharacterRelation entity, CharacterRelationDTO relation,
            NosGmContext context)
        {
            if (entity != null)
            {
                CharacterRelationMapper.ToCharacterRelation(relation, entity);
                context.SaveChanges();
            }

            if (CharacterRelationMapper.ToCharacterRelationDTO(entity, relation)) return relation;

            return null;
        }

        #endregion
    }
}