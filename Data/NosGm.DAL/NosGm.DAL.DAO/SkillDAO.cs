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
    public class SkillDAO : ISkillDAO
#if NET11_0_OR_GREATER
        , IDisposable
#endif
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;
        private readonly DefinitionCacheLifetime<SkillDTO> _definitions;
        private ICacheService<short, SkillDTO> _cache => _definitions.Cache;
        private object _loadLock => _definitions.SyncRoot;
        private int _isFullyLoaded;

        // A single scope owns this definition cache for one fixed database. Each
        // factory call must return a new owned context for that database.
        public SkillDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
            _definitions = new DefinitionCacheLifetime<SkillDTO>(dto => dto.Clone());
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
        private static readonly ICacheService<short, SkillDTO> _cache = new NosGm.DAL.EF.Cache.MemoryCacheService<short, SkillDTO>(dto => dto.Clone());
        private static int _isFullyLoaded;
        private static readonly object _loadLock = new object();
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public void Insert(List<SkillDTO> skills)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            try
            {
                using (var context = CreateContext())
                {
#if NET11_0_OR_GREATER
                    // One context and one SaveChanges transaction (no nested DAO writes).
                    foreach (var skill in skills)
                    {
                        if (skill == null) throw new ArgumentException("Null definition in batch.", nameof(skills));
                        var entity = context.Skill.Find(skill.SkillVNum);
                        if (entity == null)
                        {
                            entity = new Skill();
                            SkillMapper.ToSkill(skill, entity);
                            context.Skill.Add(entity);
                        }
                        else
                        {
                            SkillMapper.ToSkill(skill, entity);
                        }
                    }
                    context.SaveChanges();
#else
                    context.Configuration.AutoDetectChangesEnabled = false;
                    foreach (var skill in skills) InsertOrUpdate(skill);
                    context.Configuration.AutoDetectChangesEnabled = true;
                    context.SaveChanges();
#endif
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

        public SkillDTO Insert(SkillDTO skill)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            try
            {
                using (var context = CreateContext())
                {
                    var entity = new Skill();
                    SkillMapper.ToSkill(skill, entity);
                    context.Skill.Add(entity);
                    context.SaveChanges();
                    if (SkillMapper.ToSkillDTO(entity, skill))
                    {
                        lock (_loadLock)
                        {
                            _cache.Set(skill.SkillVNum, skill);
                        }
                        return skill;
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

        public SaveResult InsertOrUpdate(SkillDTO skill)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            try
            {
                using (var context = CreateContext())
                {
                    long SkillVNum = skill.SkillVNum;
                    var entity = context.Skill.FirstOrDefault(c => c.SkillVNum == SkillVNum);

                    if (entity == null)
                    {
                        skill = insert(skill, context);
                        if (skill != null)
                        {
                            lock (_loadLock)
                            {
                                _cache.Set(skill.SkillVNum, skill);
                            }
                        }
                        return SaveResult.Inserted;
                    }

                    skill = update(entity, skill, context);
                    if (skill != null)
                    {
                        lock (_loadLock)
                        {
                            _cache.Set(skill.SkillVNum, skill);
                        }
                    }
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
                Logger.Error(
                    string.Format(Language.Instance.GetMessageFromKey("UPDATE_SKILL_ERROR"), skill.SkillVNum,
                        e.Message), e);
                return SaveResult.Error;
            }
        }

        public IEnumerable<SkillDTO> LoadAll()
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
                    var result = new List<SkillDTO>();
                    var cacheItems = new List<KeyValuePair<short, SkillDTO>>();
                    foreach (var Skill in context.Skill.AsNoTracking())
                    {
                        var dto = new SkillDTO();
                        SkillMapper.ToSkillDTO(Skill, dto);
                        cacheItems.Add(new KeyValuePair<short, SkillDTO>(dto.SkillVNum, dto));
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

        public SkillDTO LoadById(short skillId)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            try
            {
                if (_cache.TryGetValue(skillId, out var cachedDto))
                {
                    return cachedDto;
                }

                lock (_loadLock)
                {
                    if (_cache.TryGetValue(skillId, out cachedDto))
                    {
                        return cachedDto;
                    }

                    using (var context = CreateContext())
                    {
                        var dto = new SkillDTO();
                        if (SkillMapper.ToSkillDTO(context.Skill.AsNoTracking().FirstOrDefault(s => s.SkillVNum.Equals(skillId)), dto))
                        {
                            _cache.Set(skillId, dto);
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

        private static SkillDTO insert(SkillDTO skill, NosGmContext context)
        {
            var entity = new Skill();
            SkillMapper.ToSkill(skill, entity);
            context.Skill.Add(entity);
            context.SaveChanges();
            if (SkillMapper.ToSkillDTO(entity, skill)) return skill;

            return null;
        }

        private static SkillDTO update(Skill entity, SkillDTO skill, NosGmContext context)
        {
            if (entity != null)
            {
                SkillMapper.ToSkill(skill, entity);
                context.SaveChanges();
            }

            if (SkillMapper.ToSkillDTO(entity, skill)) return skill;

            return null;
        }

        #endregion
    }
}