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
    public class ShopSkillDAO : IShopSkillDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public ShopSkillDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public ShopSkillDTO Insert(ShopSkillDTO shopSkill)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var entity = new ShopSkill();
#if NET11_0_OR_GREATER
                    if (!ShopSkillMapper.ToShopSkill(shopSkill, entity)) return null;
#else
                    ShopSkillMapper.ToShopSkill(shopSkill, entity);
#endif
                    context.ShopSkill.Add(entity);
                    context.SaveChanges();
                    if (ShopSkillMapper.ToShopSkillDTO(entity, shopSkill)) return shopSkill;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public void Insert(List<ShopSkillDTO> skills)
        {
            try
            {
                using (var context = CreateContext())
                {
                    context.Configuration.AutoDetectChangesEnabled = false;
                    foreach (var Skill in skills)
                    {
                        var entity = new ShopSkill();
#if NET11_0_OR_GREATER
                        if (!ShopSkillMapper.ToShopSkill(Skill, entity))
                            throw new ArgumentException("Null shop skill in batch.", nameof(skills));
#else
                        ShopSkillMapper.ToShopSkill(Skill, entity);
#endif
                        context.ShopSkill.Add(entity);
                    }

                    context.Configuration.AutoDetectChangesEnabled = true;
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

        public IEnumerable<ShopSkillDTO> LoadAll()
        {
            using (var context = CreateContext())
            {
                var result = new List<ShopSkillDTO>();
                foreach (var entity in context.ShopSkill)
                {
                    var dto = new ShopSkillDTO();
                    ShopSkillMapper.ToShopSkillDTO(entity, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public IEnumerable<ShopSkillDTO> LoadByShopId(int shopId)
        {
            using (var context = CreateContext())
            {
                var result = new List<ShopSkillDTO>();
                foreach (var ShopSkill in context.ShopSkill.Where(s => s.ShopId.Equals(shopId)))
                {
                    var dto = new ShopSkillDTO();
                    ShopSkillMapper.ToShopSkillDTO(ShopSkill, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        #endregion
    }
}