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
    public class MapDAO : IMapDAO
#if NET11_0_OR_GREATER
        , IDisposable
#endif
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;
        private readonly DefinitionCacheLifetime<MapDTO> _definitions;
        private ICacheService<short, MapDTO> _cache => _definitions.Cache;
        private object _loadLock => _definitions.SyncRoot;
        private int _isFullyLoaded;

        // A single scope owns this definition cache for one fixed database. Each
        // factory call must return a new owned context for that database.
        public MapDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
            _definitions = new DefinitionCacheLifetime<MapDTO>(dto => dto.Clone());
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
        private static readonly ICacheService<short, MapDTO> _cache = new NosGm.DAL.EF.Cache.MemoryCacheService<short, MapDTO>(dto => dto.Clone());
        private static int _isFullyLoaded;
        private static readonly object _loadLock = new object();
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public void Insert(List<MapDTO> maps)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            try
            {
                using (var context = CreateContext())
                {
                    context.Configuration.AutoDetectChangesEnabled = false;
                    foreach (var Item in maps)
                    {
                        var entity = new Map();
                        MapMapper.ToMap(Item, entity);
                        context.Map.Add(entity);
                    }

                    context.Configuration.AutoDetectChangesEnabled = true;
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

        public MapDTO Insert(MapDTO map)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            try
            {
                using (var context = CreateContext())
                {
                    if (context.Map.FirstOrDefault(c => c.MapId.Equals(map.MapId)) == null)
                    {
                        var entity = new Map();
                        MapMapper.ToMap(map, entity);
                        context.Map.Add(entity);
                        context.SaveChanges();
                        if (MapMapper.ToMapDTO(entity, map))
                        {
                            lock (_loadLock)
                            {
                                _cache.Set(map.MapId, map);
                            }
                            return map;
                        }

                        return null;
                    }

                    return new MapDTO();
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public IEnumerable<MapDTO> LoadAll()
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
                    var result = new List<MapDTO>();
                    var cacheItems = new List<KeyValuePair<short, MapDTO>>();
                    foreach (var Map in context.Map.AsNoTracking())
                    {
                        var dto = new MapDTO();
                        MapMapper.ToMapDTO(Map, dto);
                        cacheItems.Add(new KeyValuePair<short, MapDTO>(dto.MapId, dto));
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

        public MapDTO LoadById(short mapId)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            try
            {
                if (_cache.TryGetValue(mapId, out var cachedDto))
                {
                    return cachedDto;
                }

                lock (_loadLock)
                {
                    if (_cache.TryGetValue(mapId, out cachedDto))
                    {
                        return cachedDto;
                    }

                    using (var context = CreateContext())
                    {
                        var dto = new MapDTO();
                        if (MapMapper.ToMapDTO(context.Map.AsNoTracking().FirstOrDefault(c => c.MapId.Equals(mapId)), dto))
                        {
                            _cache.Set(mapId, dto);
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