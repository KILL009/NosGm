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
    public class RecipeDAO : IRecipeDAO
#if NET11_0_OR_GREATER
        , IDisposable
#endif
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;
        private readonly DefinitionCacheLifetime<RecipeDTO> _definitions;
        private ICacheService<short, RecipeDTO> _cache => _definitions.Cache;
        private object _loadLock => _definitions.SyncRoot;
        private int _isFullyLoaded;

        public RecipeDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
            _definitions = new DefinitionCacheLifetime<RecipeDTO>(dto => dto.Clone());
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
        private static readonly ICacheService<short, RecipeDTO> _cache = new NosGm.DAL.EF.Cache.MemoryCacheService<short, RecipeDTO>(dto => dto.Clone());
        private static int _isFullyLoaded;
        private static readonly object _loadLock = new object();
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public RecipeDTO Insert(RecipeDTO recipe)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            try
            {
                using (var context = CreateContext())
                {
                    var entity = new Recipe();
#if NET11_0_OR_GREATER
                    if (!RecipeMapper.ToRecipe(recipe, entity)) return null;
#else
                    RecipeMapper.ToRecipe(recipe, entity);
#endif
                    context.Recipe.Add(entity);
                    context.SaveChanges();
                    if (RecipeMapper.ToRecipeDTO(entity, recipe))
                    {
                        lock (_loadLock)
                        {
                            _cache.Set(recipe.RecipeId, recipe);
                        }
                        return recipe;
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

        public IEnumerable<RecipeDTO> LoadAll()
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
                    var result = new List<RecipeDTO>();
                    var cacheItems = new List<KeyValuePair<short, RecipeDTO>>();
                    foreach (var Recipe in context.Recipe.AsNoTracking())
                    {
                        var dto = new RecipeDTO();
                        RecipeMapper.ToRecipeDTO(Recipe, dto);
                        cacheItems.Add(new KeyValuePair<short, RecipeDTO>(dto.RecipeId, dto));
                        result.Add(dto);
                    }

                    _cache.ReplaceAll(cacheItems);
                    Volatile.Write(ref _isFullyLoaded, 1);
                    return result;
                }
            }
        }

#if NET11_0_OR_GREATER
        public CacheStatisticsSnapshot GetCacheStatistics()
        {
            using var operation = _definitions.Enter();
            return _cache.GetStatistics();
        }
#else
        public CacheStatisticsSnapshot GetCacheStatistics() => _cache.GetStatistics();
#endif

        public RecipeDTO LoadById(short recipeId)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            try
            {
                if (_cache.TryGetValue(recipeId, out var cachedDto))
                {
                    return cachedDto;
                }

                lock (_loadLock)
                {
                    if (_cache.TryGetValue(recipeId, out cachedDto))
                    {
                        return cachedDto;
                    }

                    using (var context = CreateContext())
                    {
                        var dto = new RecipeDTO();
                        if (RecipeMapper.ToRecipeDTO(context.Recipe.AsNoTracking().SingleOrDefault(s => s.RecipeId.Equals(recipeId)), dto))
                        {
                            _cache.Set(recipeId, dto);
                            return dto;
                        }

                        return null;
                    }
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

        public RecipeDTO LoadByItemVNum(short itemVNum)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            try
            {
                using (var context = CreateContext())
                {
                    var dto = new RecipeDTO();
                    if (RecipeMapper.ToRecipeDTO(context.Recipe.AsNoTracking().SingleOrDefault(s => s.ItemVNum.Equals(itemVNum)), dto))
                        return dto;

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

        public void Update(RecipeDTO recipe)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            try
            {
                using (var context = CreateContext())
                {
#if NET11_0_OR_GREATER
                    if (recipe == null) throw new ArgumentNullException(nameof(recipe));
                    var itemVNum = recipe.ItemVNum;
                    var result = context.Recipe.SingleOrDefault(c => c.ItemVNum == itemVNum);
                    if (result == null) throw new KeyNotFoundException("Recipe output item not found.");
#else
                    var result = context.Recipe.FirstOrDefault(c => c.ItemVNum == recipe.ItemVNum);
#endif
                    if (result != null)
                    {
                        recipe.RecipeId = result.RecipeId;
                        RecipeMapper.ToRecipe(recipe, result);
                        context.SaveChanges();
                        if (RecipeMapper.ToRecipeDTO(result, recipe))
                        {
                            lock (_loadLock)
                            {
                                _cache.Set(recipe.RecipeId, recipe);
                            }
                        }
                    }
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

        #endregion
    }
}