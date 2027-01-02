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
    public class RecipeItemDAO : IRecipeItemDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public RecipeItemDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public RecipeItemDTO Insert(RecipeItemDTO recipeItem)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var entity = new RecipeItem();
#if NET11_0_OR_GREATER
                    if (!RecipeItemMapper.ToRecipeItem(recipeItem, entity)) return null;
#else
                    RecipeItemMapper.ToRecipeItem(recipeItem, entity);
#endif
                    context.RecipeItem.Add(entity);
                    context.SaveChanges();
                    if (RecipeItemMapper.ToRecipeItemDTO(entity, recipeItem)) return recipeItem;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public IEnumerable<RecipeItemDTO> LoadAll()
        {
            using (var context = CreateContext())
            {
                var result = new List<RecipeItemDTO>();
                foreach (var recipeItem in context.RecipeItem)
                {
                    var dto = new RecipeItemDTO();
                    RecipeItemMapper.ToRecipeItemDTO(recipeItem, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public RecipeItemDTO LoadById(short recipeItemId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var dto = new RecipeItemDTO();
                    if (RecipeItemMapper.ToRecipeItemDTO(
                        context.RecipeItem.FirstOrDefault(s => s.RecipeItemId.Equals(recipeItemId)), dto)) return dto;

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

        public IEnumerable<RecipeItemDTO> LoadByRecipe(short recipeId)
        {
            using (var context = CreateContext())
            {
                var result = new List<RecipeItemDTO>();
                foreach (var recipeItem in context.RecipeItem.Where(s => s.RecipeId.Equals(recipeId)))
                {
                    var dto = new RecipeItemDTO();
                    RecipeItemMapper.ToRecipeItemDTO(recipeItem, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public IEnumerable<RecipeItemDTO> LoadByRecipeAndItem(short recipeId, short itemVNum)
        {
            using (var context = CreateContext())
            {
                var result = new List<RecipeItemDTO>();
                foreach (var recipeItem in context.RecipeItem.Where(s =>
                    s.ItemVNum.Equals(itemVNum) && s.RecipeId.Equals(recipeId)))
                {
                    var dto = new RecipeItemDTO();
                    RecipeItemMapper.ToRecipeItemDTO(recipeItem, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        #endregion
    }
}