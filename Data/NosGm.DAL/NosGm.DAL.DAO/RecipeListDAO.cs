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

namespace NosGm.DAL.DAO
{
    public class RecipeListDAO : IRecipeListDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public RecipeListDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public RecipeListDTO Insert(RecipeListDTO recipeList)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var entity = new RecipeList();
#if NET11_0_OR_GREATER
                    if (!RecipeListMapper.ToRecipeList(recipeList, entity)) return null;
#else
                    RecipeListMapper.ToRecipeList(recipeList, entity);
#endif
                    context.RecipeList.Add(entity);
                    context.SaveChanges();
                    if (RecipeListMapper.ToRecipeListDTO(entity, recipeList)) return recipeList;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public IEnumerable<RecipeListDTO> LoadAll()
        {
            using (var context = CreateContext())
            {
                var result = new List<RecipeListDTO>();
                foreach (var recipeList in context.RecipeList)
                {
                    var dto = new RecipeListDTO();
                    RecipeListMapper.ToRecipeListDTO(recipeList, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public RecipeListDTO LoadById(int recipeListId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var dto = new RecipeListDTO();
                    if (RecipeListMapper.ToRecipeListDTO(
                        context.RecipeList.SingleOrDefault(s => s.RecipeListId.Equals(recipeListId)), dto)) return dto;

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

        public IEnumerable<RecipeListDTO> LoadByItemVNum(short itemVNum)
        {
            using (var context = CreateContext())
            {
                var result = new List<RecipeListDTO>();
                foreach (var recipeList in context.RecipeList.Where(r => r.ItemVNum == itemVNum))
                {
                    var dto = new RecipeListDTO();
                    RecipeListMapper.ToRecipeListDTO(recipeList, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public IEnumerable<RecipeListDTO> LoadByMapNpcId(int mapNpcId)
        {
            using (var context = CreateContext())
            {
                var result = new List<RecipeListDTO>();
                foreach (var recipeList in context.RecipeList.Where(r => r.MapNpcId == mapNpcId))
                {
                    var dto = new RecipeListDTO();
                    RecipeListMapper.ToRecipeListDTO(recipeList, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public IEnumerable<RecipeListDTO> LoadByRecipeId(short recipeId)
        {
            using (var context = CreateContext())
            {
                var result = new List<RecipeListDTO>();
                foreach (var recipeList in context.RecipeList.Where(r => r.RecipeId.Equals(recipeId)))
                {
                    var dto = new RecipeListDTO();
                    RecipeListMapper.ToRecipeListDTO(recipeList, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public void Update(RecipeListDTO recipe)
        {
            try
            {
                using (var context = CreateContext())
                {
#if NET11_0_OR_GREATER
                    if (recipe == null) throw new ArgumentNullException(nameof(recipe));
                    var recipeListId = recipe.RecipeListId;
                    var result = context.RecipeList.Find(recipeListId);
                    if (result == null) throw new KeyNotFoundException("Recipe list entry not found.");
#else
                    var result = context.RecipeList.FirstOrDefault(r => r.RecipeListId.Equals(recipe.RecipeListId));
#endif
                    if (result != null)
                    {
                        RecipeListMapper.ToRecipeList(recipe, result);
                        context.SaveChanges();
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