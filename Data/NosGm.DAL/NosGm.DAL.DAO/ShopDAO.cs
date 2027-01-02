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
    public class ShopDAO : IShopDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public ShopDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public DeleteResult DeleteByNpcId(int mapNpcId)
        {
            try
            {
                using (var context = CreateContext())
                {
#if NET11_0_OR_GREATER
                    var shop = context.Shop.SingleOrDefault(i => i.MapNpcId == mapNpcId);
                    if (shop == null) return DeleteResult.NotFound;
                    var shopId = shop.ShopId;
                    // Materialize dependents before deleting; one SaveChanges is atomic.
                    var shopItem = context.ShopItem.Where(s => s.ShopId == shopId).ToList();
                    var shopSkill = context.ShopSkill.Where(s => s.ShopId == shopId).ToList();
#else
                    var shop = context.Shop.First(i => i.MapNpcId.Equals(mapNpcId));
                    IEnumerable<ShopItem> shopItem = context.ShopItem.Where(s => s.ShopId.Equals(shop.ShopId));
                    IEnumerable<ShopSkill> shopSkill = context.ShopSkill.Where(s => s.ShopId.Equals(shop.ShopId));
#endif

                    if (shop != null)
                    {
                        foreach (var item in shopItem)
                        {
                            context.ShopItem.Remove(item);
                        }

                        foreach (var skill in shopSkill)
                        {
                            context.ShopSkill.Remove(skill);
                        }

                        context.Shop.Remove(shop);
                        context.SaveChanges();
                    }

                    return DeleteResult.Deleted;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return DeleteResult.Error;
            }
        }

        public void Insert(List<ShopDTO> shops)
        {
            try
            {
                using (var context = CreateContext())
                {
#if NET11_0_OR_GREATER
                    if (shops == null) throw new ArgumentNullException(nameof(shops));
                    using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
                    var seen = new HashSet<int>();
                    foreach (var item in shops)
                    {
                        if (item == null) throw new ArgumentException("Null shop in batch.", nameof(shops));
                        var mapNpcId = item.MapNpcId;
                        if (!seen.Add(mapNpcId) || context.Shop.Any(c => c.MapNpcId == mapNpcId))
                            throw new InvalidOperationException("Shop already exists for this NPC.");
                        var entity = new Shop();
                        ShopMapper.ToShop(item, entity);
                        context.Shop.Add(entity);
                    }
                    context.SaveChanges();
                    transaction.Commit();
#else
                    context.Configuration.AutoDetectChangesEnabled = false;
                    foreach (var Item in shops)
                    {
                        var entity = new Shop();
                        ShopMapper.ToShop(Item, entity);
                        context.Shop.Add(entity);
                    }

                    context.Configuration.AutoDetectChangesEnabled = true;
                    context.SaveChanges();
#endif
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

        public ShopDTO Insert(ShopDTO shop)
        {
            try
            {
                using (var context = CreateContext())
                {
#if NET11_0_OR_GREATER
                    if (shop == null) return null;
                    using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
                    var mapNpcId = shop.MapNpcId;
                    if (!context.Shop.Any(c => c.MapNpcId == mapNpcId))
#else
                    if (context.Shop.FirstOrDefault(c => c.MapNpcId.Equals(shop.MapNpcId)) == null)
#endif
                    {
                        var entity = new Shop();
                        ShopMapper.ToShop(shop, entity);
                        context.Shop.Add(entity);
                        context.SaveChanges();
#if NET11_0_OR_GREATER
                        transaction.Commit();
#endif
                        if (ShopMapper.ToShopDTO(entity, shop))
                        {
                            return shop;
                        }

                        return null;
                    }

#if NET11_0_OR_GREATER
                    return null;
#else
                    return new ShopDTO();
#endif
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public IEnumerable<ShopDTO> LoadAll()
        {
            using (var context = CreateContext())
            {
                var result = new List<ShopDTO>();
                foreach (var entity in context.Shop)
                {
                    var dto = new ShopDTO();
                    ShopMapper.ToShopDTO(entity, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public ShopDTO LoadById(int shopId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var dto = new ShopDTO();
                    if (ShopMapper.ToShopDTO(context.Shop.FirstOrDefault(s => s.ShopId.Equals(shopId)), dto))
                    {
                        return dto;
                    }

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
#if NET11_0_OR_GREATER
                throw;
#else
                return null;
#endif
            }
        }

        public ShopDTO LoadByNpc(int mapNpcId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var dto = new ShopDTO();
#if NET11_0_OR_GREATER
                    if (ShopMapper.ToShopDTO(context.Shop.SingleOrDefault(s => s.MapNpcId == mapNpcId), dto))
#else
                    if (ShopMapper.ToShopDTO(context.Shop.FirstOrDefault(s => s.MapNpcId.Equals(mapNpcId)), dto))
#endif
                    {
                        return dto;
                    }

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
#if NET11_0_OR_GREATER
                throw;
#else
                return null;
#endif
            }
        }

        public SaveResult Update(ref ShopDTO shop)
        {
            try
            {
                using (var context = CreateContext())
                {
#if NET11_0_OR_GREATER
                    if (shop == null) return SaveResult.Error;
                    using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
                    var shopId = shop.ShopId;
                    var mapNpcId = shop.MapNpcId;
                    var entity = context.Shop.FirstOrDefault(c => c.ShopId == shopId);
                    if (entity == null || context.Shop.Any(c => c.MapNpcId == mapNpcId && c.ShopId != shopId))
                        return SaveResult.Error;
#else
                    var shopId = shop.ShopId;
                    var entity = context.Shop.FirstOrDefault(c => c.ShopId.Equals(shopId));
#endif

                    shop = update(entity, shop, context);
#if NET11_0_OR_GREATER
                    if (shop == null) return SaveResult.Error;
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
                Logger.Error(
                    string.Format(Language.Instance.GetMessageFromKey("UPDATE_SHOP_ERROR"), shop.ShopId, e.Message), e);
#endif
                return SaveResult.Error;
            }
        }

        private static ShopDTO insert(ShopDTO account, NosGmContext context)
        {
            var entity = new Shop();
            ShopMapper.ToShop(account, entity);
            context.Shop.Add(entity);
            context.SaveChanges();
            ShopMapper.ToShopDTO(entity, account);
            return account;
        }

        private static ShopDTO update(Shop entity, ShopDTO shop, NosGmContext context)
        {
            if (entity != null)
            {
                ShopMapper.ToShop(shop, entity);
                context.Entry(entity).State = EntityState.Modified;
                context.SaveChanges();
            }

            if (ShopMapper.ToShopDTO(entity, shop))
            {
                return shop;
            }

            return null;
        }

        #endregion
    }
}