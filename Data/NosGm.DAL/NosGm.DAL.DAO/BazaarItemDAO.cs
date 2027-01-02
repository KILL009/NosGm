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
using System.Data.Entity;
using System.Linq;

namespace NosGm.DAL.DAO
{
    public class BazaarItemDAO : IBazaarItemDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public BazaarItemDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public DeleteResult Delete(long bazaarItemId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    BazaarItem bazaarItem = context.BazaarItem.FirstOrDefault(c => c.BazaarItemId == bazaarItemId);

                    if (bazaarItem != null)
                    {
                        context.BazaarItem.Remove(bazaarItem);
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
                    string.Format(Language.Instance.GetMessageFromKey("DELETE_ERROR"), bazaarItemId, e.Message), e);
                return DeleteResult.Error;
            }
        }

        public SaveResult InsertOrUpdate(ref BazaarItemDTO bazaarItem)
        {
            try
            {
                using (var context = CreateContext())
                {
#if NET11_0_OR_GREATER
                    if (bazaarItem == null) return SaveResult.Error;
#endif
                    long bazaarItemId = bazaarItem.BazaarItemId;
                    BazaarItem entity = context.BazaarItem.FirstOrDefault(c => c.BazaarItemId == bazaarItemId);

#if NET11_0_OR_GREATER
                    if (entity != null && (entity.SellerId != bazaarItem.SellerId || entity.AccountId != bazaarItem.AccountId || entity.ItemInstanceId != bazaarItem.ItemInstanceId)) return SaveResult.Error;
                    if (entity == null && bazaarItemId != 0) return SaveResult.Error;
#endif
                    if (entity == null)
                    {
                        bazaarItem = Insert(bazaarItem, context);
#if NET11_0_OR_GREATER
                        if (bazaarItem == null) return SaveResult.Error;
#endif
                        return SaveResult.Inserted;
                    }

                    bazaarItem = Update(entity, bazaarItem, context);
#if NET11_0_OR_GREATER
                    if (bazaarItem == null) return SaveResult.Error;
#endif
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
#if NET11_0_OR_GREATER
                Logger.Error(e);
#else
                Logger.Error($"BazaarItemId: {bazaarItem.BazaarItemId} Message: {e.Message}", e);
#endif
                return SaveResult.Error;
            }
        }

        public IEnumerable<BazaarItemDTO> LoadAll()
        {
            using (var context = CreateContext())
            {
                return context.BazaarItem.AsNoTracking()
                    .Select(entity => new BazaarItemDTO
                    {
                        AccountId = entity.AccountId,
                        RegistrationIP = entity.RegistrationIP,
                        CurrentIp = entity.CurrentIp,
                        Amount = entity.Amount,
                        BazaarItemId = entity.BazaarItemId,
                        DateStart = entity.DateStart,
                        Duration = entity.Duration,
                        IsPackage = entity.IsPackage,
                        ItemInstanceId = entity.ItemInstanceId,
                        MedalUsed = entity.MedalUsed,
                        Price = entity.Price,
                        SellerId = entity.SellerId
                    })
                    .ToList();
            }
        }

        public IEnumerable<BazaarItemLoadDTO> LoadAllHydrated()
        {
            using (var context = CreateContext())
            {
                List<BazaarItem> entities = context.BazaarItem.AsNoTracking()
                    .Include(entity => entity.Character)
                    .Include(entity => entity.ItemInstance)
                    .ToList();

                var result = new List<BazaarItemLoadDTO>(entities.Count);
                foreach (BazaarItem entity in entities)
                {
                    var bazaarItem = new BazaarItemDTO();
                    BazaarItemMapper.ToBazaarItemDTO(entity, bazaarItem);

                    ItemInstanceDTO itemInstance = null;
                    if (entity.ItemInstance != null)
                    {
                        itemInstance = new ItemInstanceDTO();
                        ItemInstanceMapper.ToItemInstanceDTO(entity.ItemInstance, itemInstance);
                    }

                    result.Add(new BazaarItemLoadDTO
                    {
                        BazaarItem = bazaarItem,
                        ItemInstance = itemInstance,
                        OwnerName = entity.Character?.Name
                    });
                }

                return result;
            }
        }

        public BazaarItemDTO LoadById(long bazaarItemId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var dto = new BazaarItemDTO();
                    return BazaarItemMapper.ToBazaarItemDTO(
                        context.BazaarItem.AsNoTracking()
                            .FirstOrDefault(item => item.BazaarItemId == bazaarItemId), dto)
                        ? dto
                        : null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public void RemoveOutDated()
        {
            try
            {
                using (var context = CreateContext())
                {
                    List<BazaarItem> expiredItems = context.BazaarItem.Where(entity =>
                            DbFunctions.AddDays(DbFunctions.AddHours(entity.DateStart, entity.Duration),
                                entity.MedalUsed ? 30 : 7) < DateTime.Now)
                        .ToList();

                    if (expiredItems.Count == 0)
                    {
                        return;
                    }

                    context.BazaarItem.RemoveRange(expiredItems);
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

        public IEnumerable<BazaarItemDTO> LoadByCharacterId(long characterId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    return context.BazaarItem.AsNoTracking()
                        .Where(item => item.SellerId == characterId)
                        .Select(entity => new BazaarItemDTO
                        {
                            AccountId = entity.AccountId,
                            RegistrationIP = entity.RegistrationIP,
                            CurrentIp = entity.CurrentIp,
                            Amount = entity.Amount,
                            BazaarItemId = entity.BazaarItemId,
                            DateStart = entity.DateStart,
                            Duration = entity.Duration,
                            IsPackage = entity.IsPackage,
                            ItemInstanceId = entity.ItemInstanceId,
                            MedalUsed = entity.MedalUsed,
                            Price = entity.Price,
                            SellerId = entity.SellerId
                        })
                        .ToList();
                }
            }
            catch (Exception e)
            {
#if NET11_0_OR_GREATER
                Logger.Error("LoadByCharacterId", e);
                throw;
#else
                Logger.Log.Error("LoadByCharacterId", e);
                return Enumerable.Empty<BazaarItemDTO>();
#endif
            }
        }

        private static BazaarItemDTO Insert(BazaarItemDTO bazaarItem, NosGmContext context)
        {
            var entity = new BazaarItem();
            BazaarItemMapper.ToBazaarItem(bazaarItem, entity);
            context.BazaarItem.Add(entity);
            context.SaveChanges();
            return BazaarItemMapper.ToBazaarItemDTO(entity, bazaarItem) ? bazaarItem : null;
        }

        private static BazaarItemDTO Update(BazaarItem entity, BazaarItemDTO bazaarItem, NosGmContext context)
        {
            if (entity != null)
            {
                BazaarItemMapper.ToBazaarItem(bazaarItem, entity);
                context.SaveChanges();
            }

            return BazaarItemMapper.ToBazaarItemDTO(entity, bazaarItem) ? bazaarItem : null;
        }

        #endregion
    }
}
