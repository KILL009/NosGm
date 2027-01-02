using NosGm.Core;
using NosGm.DAL.EF;
#if !NET11_0_OR_GREATER
using NosGm.DAL.EF.Helpers;
#endif
using NosGm.DAL.Interface;
using NosGm.Data;
using NosGm.Mapper.Mappers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace NosGm.DAL.DAO
{
    public class ItemDAO : IItemDAO
#if NET11_0_OR_GREATER
        , IDisposable
#endif
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;
        private readonly DefinitionCacheLifetime<ItemDTO> _definitions;
        private ICacheService<short, ItemDTO> _cache => _definitions.Cache;
        private object _loadLock => _definitions.SyncRoot;
        private int _isFullyLoaded;

        // A single scope owns this definition cache for one fixed database. Each
        // factory call must return a new owned context for that database.
        public ItemDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
            _definitions = new DefinitionCacheLifetime<ItemDTO>(dto => dto.Clone());
        }

        private NosGmContext CreateContext() => _createContext();

        // Required after changes made outside the owning DAO scope.
        public void InvalidateCache()
        {
            using var operation = _definitions.Enter();
            Volatile.Write(ref _isFullyLoaded, 0);
            _cache.Clear();
        }

        public void Dispose() => _definitions.Dispose();
#else
        private static readonly ICacheService<short, ItemDTO> _cache = new NosGm.DAL.EF.Cache.MemoryCacheService<short, ItemDTO>(dto => dto.Clone());
        private static int _isFullyLoaded;
        private static readonly object _loadLock = new object();
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public IEnumerable<ItemDTO> FindByName(string name)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            using (var context = CreateContext())
            {
                var result = new List<ItemDTO>();
                foreach (var item in context.Item.Where(s =>
                    string.IsNullOrEmpty(name) ? s.Name.Equals("") : s.Name.Contains(name)))
                {
                    var dto = new ItemDTO();
                    ItemMapper.ToItemDTO(item, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public void Insert(IEnumerable<ItemDTO> items)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            try
            {
                using (var context = CreateContext())
                {
                    foreach (var Item in items)
                    {
                        var entity = new Item();
                        ItemMapper.ToItem(Item, entity);
                        context.Item.Add(entity);
                    }

                    context.SaveChanges();
                }

                lock (_loadLock)
                {
                    Volatile.Write(ref _isFullyLoaded, 0);
                    _cache.Clear();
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

        public ItemDTO Insert(ItemDTO item)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            try
            {
                using (var context = CreateContext())
                {
                    var entity = new Item();
                    ItemMapper.ToItem(item, entity);
                    context.Item.Add(entity);
                    context.SaveChanges();
                    if (ItemMapper.ToItemDTO(entity, item))
                    {
                        lock (_loadLock)
                        {
                            _cache.Set(item.VNum, item);
                        }
                        return item;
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

        public IEnumerable<ItemDTO> LoadAll()
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            lock (_loadLock)
            {
                if (Volatile.Read(ref _isFullyLoaded) == 1)
                {
                    return _cache.GetAll().ToList();
                }

                using (var context = CreateContext())
                {
                    var result = new List<ItemDTO>();
                    var cacheItems = new List<KeyValuePair<short, ItemDTO>>();
                    foreach (var item in context.Item.AsNoTracking())
                    {
                        var dto = new ItemDTO();
                        ItemMapper.ToItemDTO(item, dto);
                        cacheItems.Add(new KeyValuePair<short, ItemDTO>(dto.VNum, dto));
                        result.Add(dto);
                    }

                    _cache.ReplaceAll(cacheItems);
                    Volatile.Write(ref _isFullyLoaded, 1);
                    return result;
                }
            }
        }

        public CacheStatisticsSnapshot GetCacheStatistics()
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            return _cache.GetStatistics();
        }

        public ItemDTO LoadById(short vNum)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            try
            {
                if (_cache.TryGetValue(vNum, out var cachedDto))
                {
                    return cachedDto;
                }

                lock (_loadLock)
                {
                    if (_cache.TryGetValue(vNum, out cachedDto))
                    {
                        return cachedDto;
                    }

                    using (var context = CreateContext())
                    {
                        var dto = new ItemDTO();
                        if (ItemMapper.ToItemDTO(context.Item.AsNoTracking().FirstOrDefault(i => i.VNum.Equals(vNum)), dto))
                        {
                            _cache.Set(vNum, dto);
                            return dto;
                        }

                        return null;
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        #endregion
    }
}