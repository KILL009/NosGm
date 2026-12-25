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
using System.Threading;

namespace NosGm.DAL.DAO
{
    public class NpcMonsterDAO : INpcMonsterDAO
#if NET11_0_OR_GREATER
        , IDisposable
#endif
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;
        private readonly DefinitionCacheLifetime<NpcMonsterDTO> _definitions;
        private ICacheService<short, NpcMonsterDTO> _cache => _definitions.Cache;
        private object _loadLock => _definitions.SyncRoot;
        private int _isFullyLoaded;

        public NpcMonsterDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
            _definitions = new DefinitionCacheLifetime<NpcMonsterDTO>(dto => dto.Clone());
        }

        private NosGmContext CreateContext() => _createContext();

        public void InvalidateCache()
        {
            using var operation = _definitions.Enter();
            Volatile.Write(ref _isFullyLoaded, 0);
            _cache.Clear();
        }

        public void Dispose() => _definitions.Dispose();
#else
        private static readonly ICacheService<short, NpcMonsterDTO> _cache = new NosGm.DAL.EF.Cache.MemoryCacheService<short, NpcMonsterDTO>(dto => dto.Clone());
        private static int _isFullyLoaded;
        private static readonly object _loadLock = new object();
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public IEnumerable<NpcMonsterDTO> FindByName(string name)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            using (var context = CreateContext())
            {
                var result = new List<NpcMonsterDTO>();
                foreach (var npcMonster in context.NpcMonster.Where(s =>
                    string.IsNullOrEmpty(name) ? s.Name.Equals("") : s.Name.Contains(name)))
                {
                    var dto = new NpcMonsterDTO();
                    NpcMonsterMapper.ToNpcMonsterDTO(npcMonster, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public void Insert(List<NpcMonsterDTO> npcMonsters)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            try
            {
                using (var context = CreateContext())
                {
                    context.Configuration.AutoDetectChangesEnabled = false;
                    foreach (var Item in npcMonsters)
                    {
                        var entity = new NpcMonster();
#if NET11_0_OR_GREATER
                        if (!NpcMonsterMapper.ToNpcMonster(Item, entity)) throw new ArgumentException("Null definition or relationship in batch.");
#else
                        NpcMonsterMapper.ToNpcMonster(Item, entity);
#endif
                        context.NpcMonster.Add(entity);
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

        public NpcMonsterDTO Insert(NpcMonsterDTO npc)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            try
            {
                using (var context = CreateContext())
                {
                    var entity = new NpcMonster();
#if NET11_0_OR_GREATER
                    if (!NpcMonsterMapper.ToNpcMonster(npc, entity)) return null;
#else
                    NpcMonsterMapper.ToNpcMonster(npc, entity);
#endif
                    context.NpcMonster.Add(entity);
                    context.SaveChanges();
                    if (NpcMonsterMapper.ToNpcMonsterDTO(entity, npc))
                    {
                        lock (_loadLock)
                        {
                            _cache.Set(npc.NpcMonsterVNum, npc);
                        }
                        return npc;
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

        public SaveResult InsertOrUpdate(ref NpcMonsterDTO npcMonster)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            try
            {
                using (var context = CreateContext())
                {
                    var npcMonsterVNum = npcMonster.NpcMonsterVNum;
                    var entity = context.NpcMonster.FirstOrDefault(c => c.NpcMonsterVNum.Equals(npcMonsterVNum));

                    if (entity == null)
                    {
                        npcMonster = insert(npcMonster, context);
#if NET11_0_OR_GREATER
                        if (npcMonster == null) return SaveResult.Error;
#endif
                        if (npcMonster != null)
                        {
                            lock (_loadLock)
                            {
                                _cache.Set(npcMonster.NpcMonsterVNum, npcMonster);
                            }
                        }
                        return SaveResult.Inserted;
                    }

                    npcMonster = update(entity, npcMonster, context);
#if NET11_0_OR_GREATER
                    if (npcMonster == null) return SaveResult.Error;
#endif
                    if (npcMonster != null)
                    {
                        lock (_loadLock)
                        {
                            _cache.Set(npcMonster.NpcMonsterVNum, npcMonster);
                        }
                    }
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
#if NET11_0_OR_GREATER
                Logger.Error($"NPC/monster definition save failed ({e.GetType().Name}).");
#else
                Logger.Error(
                    string.Format(Language.Instance.GetMessageFromKey("UPDATE_NPCMONSTER_ERROR"),
                        npcMonster.NpcMonsterVNum, e.Message), e);
#endif
                return SaveResult.Error;
            }
        }

        public IEnumerable<NpcMonsterDTO> LoadAll()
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
                    var result = new List<NpcMonsterDTO>();
                    var cacheItems = new List<KeyValuePair<short, NpcMonsterDTO>>();
                    foreach (var NpcMonster in context.NpcMonster.AsNoTracking())
                    {
                        var dto = new NpcMonsterDTO();
                        NpcMonsterMapper.ToNpcMonsterDTO(NpcMonster, dto);
                        cacheItems.Add(new KeyValuePair<short, NpcMonsterDTO>(dto.NpcMonsterVNum, dto));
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

        public NpcMonsterDTO LoadByVNum(short npcMonsterVNum)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            try
            {
                if (_cache.TryGetValue(npcMonsterVNum, out var cachedDto))
                {
                    return cachedDto;
                }

                lock (_loadLock)
                {
                    if (_cache.TryGetValue(npcMonsterVNum, out cachedDto))
                    {
                        return cachedDto;
                    }

                    using (var context = CreateContext())
                    {
                        var dto = new NpcMonsterDTO();
                        if (NpcMonsterMapper.ToNpcMonsterDTO(
                            context.NpcMonster.AsNoTracking().FirstOrDefault(i => i.NpcMonsterVNum.Equals(npcMonsterVNum)), dto))
                        {
                            _cache.Set(npcMonsterVNum, dto);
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

        private static NpcMonsterDTO insert(NpcMonsterDTO npcMonster, NosGmContext context)
        {
            var entity = new NpcMonster();
            NpcMonsterMapper.ToNpcMonster(npcMonster, entity);
            context.NpcMonster.Add(entity);
            context.SaveChanges();
            if (NpcMonsterMapper.ToNpcMonsterDTO(entity, npcMonster)) return npcMonster;

            return null;
        }

        private static NpcMonsterDTO update(NpcMonster entity, NpcMonsterDTO npcMonster, NosGmContext context)
        {
            if (entity != null)
            {
                NpcMonsterMapper.ToNpcMonster(npcMonster, entity);
                context.SaveChanges();
            }

            if (NpcMonsterMapper.ToNpcMonsterDTO(entity, npcMonster)) return npcMonster;

            return null;
        }

        #endregion
    }
}