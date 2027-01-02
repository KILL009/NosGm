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
    public class BCardDAO : IBCardDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        // The caller owns configuration; each operation takes ownership of a fresh context.
        public BCardDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public DeleteResult DeleteByCardId(short cardId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    IEnumerable<BCard> bCards = context.BCard.Where(s => s.CardId == cardId);

                    foreach (var bcard in bCards) context.BCard.Remove(bcard);
                    context.SaveChanges();

                    return DeleteResult.Deleted;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return DeleteResult.Error;
            }
        }

        public DeleteResult DeleteByItemVNum(short itemVNum)
        {
            try
            {
                using (var context = CreateContext())
                {
                    IEnumerable<BCard> bCards = context.BCard.Where(s => s.ItemVNum == itemVNum);

                    foreach (var bcard in bCards) context.BCard.Remove(bcard);
                    context.SaveChanges();

                    return DeleteResult.Deleted;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return DeleteResult.Error;
            }
        }

        public DeleteResult DeleteByMonsterVNum(short monsterVNum)
        {
            try
            {
                using (var context = CreateContext())
                {
                    IEnumerable<BCard> bCards = context.BCard.Where(s => s.NpcMonsterVNum == monsterVNum);

                    foreach (var bcard in bCards) context.BCard.Remove(bcard);
                    context.SaveChanges();

                    return DeleteResult.Deleted;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return DeleteResult.Error;
            }
        }

        public DeleteResult DeleteBySkillVNum(short skillVNum)
        {
            try
            {
                using (var context = CreateContext())
                {
                    IEnumerable<BCard> bCards = context.BCard.Where(s => s.SkillVNum == skillVNum);

                    foreach (var bcard in bCards) context.BCard.Remove(bcard);
                    context.SaveChanges();

                    return DeleteResult.Deleted;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return DeleteResult.Error;
            }
        }

        public BCardDTO Insert(ref BCardDTO cardObject)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var entity = new BCard();
                    BCardMapper.ToBCard(cardObject, entity);
                    context.BCard.Add(entity);
                    context.SaveChanges();
                    if (BCardMapper.ToBCardDTO(entity, cardObject)) return cardObject;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public void Insert(List<BCardDTO> cards)
        {
            try
            {
                using (var context = CreateContext())
                {
                    context.Configuration.AutoDetectChangesEnabled = false;
                    foreach (var card in cards)
                    {
                        var entity = new BCard();
                        BCardMapper.ToBCard(card, entity);
                        context.BCard.Add(entity);
                    }

                    context.Configuration.AutoDetectChangesEnabled = true;
                    context.SaveChanges();
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
            }
        }

        public IEnumerable<BCardDTO> LoadAll()
        {
            using (var context = CreateContext())
            {
                var result = new List<BCardDTO>();
                foreach (var card in context.BCard)
                {
                    var dto = new BCardDTO();
                    BCardMapper.ToBCardDTO(card, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public IEnumerable<BCardDTO> LoadByCardId(short cardId)
        {
            using (var context = CreateContext())
            {
                var result = new List<BCardDTO>();
                foreach (var card in context.BCard.Where(s => s.CardId == cardId))
                {
                    var dto = new BCardDTO();
                    BCardMapper.ToBCardDTO(card, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public BCardDTO LoadById(short cardId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var dto = new BCardDTO();
                    if (BCardMapper.ToBCardDTO(context.BCard.FirstOrDefault(s => s.BCardId.Equals(cardId)), dto))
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

        public IEnumerable<BCardDTO> LoadByItemVNum(short vNum)
        {
            using (var context = CreateContext())
            {
                var result = new List<BCardDTO>();
                foreach (var card in context.BCard.Where(s => s.ItemVNum == vNum))
                {
                    var dto = new BCardDTO();
                    BCardMapper.ToBCardDTO(card, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public IEnumerable<BCardDTO> LoadByNpcMonsterVNum(short vNum)
        {
            using (var context = CreateContext())
            {
                var result = new List<BCardDTO>();
                foreach (var card in context.BCard.Where(s => s.NpcMonsterVNum == vNum))
                {
                    var dto = new BCardDTO();
                    BCardMapper.ToBCardDTO(card, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public IEnumerable<BCardDTO> LoadBySkillVNum(short vNum)
        {
            using (var context = CreateContext())
            {
                var result = new List<BCardDTO>();
                foreach (var card in context.BCard.Where(s => s.SkillVNum == vNum))
                {
                    var dto = new BCardDTO();
                    BCardMapper.ToBCardDTO(card, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        #endregion
    }
}