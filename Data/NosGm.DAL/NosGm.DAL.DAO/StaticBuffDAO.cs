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
using System.Threading.Tasks;

namespace NosGm.DAL.DAO
{
    public class StaticBuffDAO : IStaticBuffDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public StaticBuffDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

#if NET11_0_OR_GREATER
        public StaticBuffDTO LoadById(long sbId)
#else
        public static StaticBuffDTO LoadById(long sbId)
#endif
        {
            try
            {
                using (var context = CreateContext())
                {
                    var dto = new StaticBuffDTO();
                    if (StaticBuffMapper.ToStaticBuffDTO(context.StaticBuff.FirstOrDefault(s => s.StaticBuffId.Equals(sbId)), dto))
                    {
                        return dto;
                    }

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public void Delete(short bonusToDelete, long characterId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var bon = context.StaticBuff.FirstOrDefault(c =>
                        c.CardId == bonusToDelete && c.CharacterId == characterId);

                    if (bon != null)
                    {
                        context.StaticBuff.Remove(bon);
                        context.SaveChanges();
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Error(
                    string.Format(Language.Instance.GetMessageFromKey("DELETE_ERROR"), bonusToDelete, e.Message), e);
            }
        }

        public SaveResult InsertOrUpdate(ref StaticBuffDTO staticBuff)
        {
            try
            {
                using (var context = CreateContext())
                {
#if NET11_0_OR_GREATER
                    using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
#endif
                    var id = staticBuff.CharacterId;
                    var cardid = staticBuff.CardId;
#if NET11_0_OR_GREATER
                    var entity = context.StaticBuff.SingleOrDefault(c => c.CardId == cardid && c.CharacterId == id);
#else
                    var entity = context.StaticBuff.FirstOrDefault(c => c.CardId == cardid && c.CharacterId == id);
#endif

                    if (entity == null)
                    {
                        staticBuff = insert(staticBuff, context);
#if NET11_0_OR_GREATER
                        if (staticBuff == null) return SaveResult.Error;
#endif
#if NET11_0_OR_GREATER
                        transaction.Commit();
#endif
                        return SaveResult.Inserted;
                    }

                    staticBuff.StaticBuffId = entity.StaticBuffId;
                    staticBuff = update(entity, staticBuff, context);
#if NET11_0_OR_GREATER
                    if (staticBuff == null) return SaveResult.Error;
#endif
#if NET11_0_OR_GREATER
                    transaction.Commit();
#endif
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return SaveResult.Error;
            }
        }

        public IEnumerable<StaticBuffDTO> LoadByCharacterId(long characterId)
        {
            using (var context = CreateContext())
            {
                var result = new List<StaticBuffDTO>();
                foreach (var entity in context.StaticBuff.Where(i => i.CharacterId == characterId))
                {
                    var dto = new StaticBuffDTO();
                    StaticBuffMapper.ToStaticBuffDTO(entity, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public IEnumerable<short> LoadByTypeCharacterId(long characterId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    return context.StaticBuff.Where(i => i.CharacterId == characterId).Select(qle => qle.CardId)
                        .ToList();
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        private static StaticBuffDTO insert(StaticBuffDTO sb, NosGmContext context)
        {
            try
            {
                var entity = new StaticBuff();
                StaticBuffMapper.ToStaticBuff(sb, entity);
                context.StaticBuff.Add(entity);
                context.SaveChanges();
                if (StaticBuffMapper.ToStaticBuffDTO(entity, sb)) return sb;

                return null;
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        private static StaticBuffDTO update(StaticBuff entity, StaticBuffDTO sb, NosGmContext context)
        {
            if (entity != null)
            {
                StaticBuffMapper.ToStaticBuff(sb, entity);
                context.SaveChanges();
            }

            if (StaticBuffMapper.ToStaticBuffDTO(entity, sb)) return sb;

            return null;
        }

        public async Task<SaveResult> InsertOrUpdateAsync (StaticBuffDTO staticBuff)
        {
            try
            {
                using (var context = CreateContext())
                {
#if NET11_0_OR_GREATER
                    using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
#endif
                    var id = staticBuff.CharacterId;
                    var cardid = staticBuff.CardId;
#if NET11_0_OR_GREATER
                    var entity = context.StaticBuff.SingleOrDefault(c => c.CardId == cardid && c.CharacterId == id);
#else
                    var entity = context.StaticBuff.FirstOrDefault(c => c.CardId == cardid && c.CharacterId == id);
#endif

                    if (entity == null)
                    {
                        staticBuff = await InsertAsync(staticBuff, context).ConfigureAwait(false);
#if NET11_0_OR_GREATER
                        if (staticBuff == null) return SaveResult.Error;
#endif
#if NET11_0_OR_GREATER
                        transaction.Commit();
#endif
                        return SaveResult.Inserted;
                    }

                    staticBuff.StaticBuffId = entity.StaticBuffId;
                    staticBuff = await UpdateAsync(entity, staticBuff, context).ConfigureAwait(false);
#if NET11_0_OR_GREATER
                    if (staticBuff == null) return SaveResult.Error;
#endif
#if NET11_0_OR_GREATER
                    transaction.Commit();
#endif
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return SaveResult.Error;
            }
        }

        private async Task<StaticBuffDTO> InsertAsync (StaticBuffDTO sb, NosGmContext context)
        {
            try
            {
                var entity = new StaticBuff();
                StaticBuffMapper.ToStaticBuff(sb, entity);
                context.StaticBuff.Add(entity);
                await context.SaveChangesAsync().ConfigureAwait(false);
                if (StaticBuffMapper.ToStaticBuffDTO(entity, sb))
                {
                    return sb;
                }

                return null;
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        private async Task<StaticBuffDTO> UpdateAsync (StaticBuff entity, StaticBuffDTO sb, NosGmContext context)
        {
            if (entity != null)
            {
                StaticBuffMapper.ToStaticBuff(sb, entity);
                await context.SaveChangesAsync().ConfigureAwait(false);
            }

            if (StaticBuffMapper.ToStaticBuffDTO(entity, sb))
            {
                return sb;
            }

            return null;
        }

        #endregion
    }
}