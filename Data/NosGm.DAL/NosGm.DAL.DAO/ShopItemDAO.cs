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
    public class ShopItemDAO : IShopItemDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public ShopItemDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public DeleteResult DeleteById(int itemId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var Item = context.ShopItem.FirstOrDefault(i => i.ShopItemId.Equals(itemId));

                    if (Item != null)
                    {
                        context.ShopItem.Remove(Item);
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
                Logger.Error(e);
                return DeleteResult.Error;
            }
        }

        public ShopItemDTO Insert(ShopItemDTO item)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var entity = new ShopItem();
#if NET11_0_OR_GREATER
                    if (!ShopItemMapper.ToShopItem(item, entity)) return null;
#else
                    ShopItemMapper.ToShopItem(item, entity);
#endif
                    context.ShopItem.Add(entity);
                    context.SaveChanges();
                    if (ShopItemMapper.ToShopItemDTO(entity, item)) return item;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public void Insert(List<ShopItemDTO> items)
        {
#if NET11_0_OR_GREATER
            if (items == null) throw new ArgumentNullException(nameof(items));
            using var context = CreateContext();
            // Map all entries first, then commit together. Publish generated IDs only on success.
            var pending = new List<KeyValuePair<ShopItemDTO, ShopItem>>();
            foreach (var item in items)
            {
                var entity = new ShopItem();
                if (!ShopItemMapper.ToShopItem(item, entity))
                    throw new ArgumentException("Null shop item in batch.", nameof(items));
                context.ShopItem.Add(entity);
                pending.Add(new KeyValuePair<ShopItemDTO, ShopItem>(item, entity));
            }
            context.SaveChanges();
            foreach (var pair in pending)
                ShopItemMapper.ToShopItemDTO(pair.Value, pair.Key);
#else
            foreach (var item in items) Insert(item);
#endif
        }

        public IEnumerable<ShopItemDTO> LoadAll()
        {
            using (var context = CreateContext())
            {
                var result = new List<ShopItemDTO>();
                foreach (var entity in context.ShopItem)
                {
                    var dto = new ShopItemDTO();
                    ShopItemMapper.ToShopItemDTO(entity, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public ShopItemDTO LoadById(int itemId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var dto = new ShopItemDTO();
                    if (ShopItemMapper.ToShopItemDTO(context.ShopItem.FirstOrDefault(i => i.ShopItemId.Equals(itemId)),
                        dto)) return dto;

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

        public IEnumerable<ShopItemDTO> LoadByShopId(int shopId)
        {
            using (var context = CreateContext())
            {
                var result = new List<ShopItemDTO>();
                foreach (var ShopItem in context.ShopItem.Where(i => i.ShopId.Equals(shopId)))
                {
                    var dto = new ShopItemDTO();
                    ShopItemMapper.ToShopItemDTO(ShopItem, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        #endregion
    }
}