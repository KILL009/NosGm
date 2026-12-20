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
    public class ComboDAO : IComboDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public ComboDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public void Insert(List<ComboDTO> combos)
        {
#if NET11_0_OR_GREATER
            ArgumentNullException.ThrowIfNull(combos);
            using var context = CreateContext();
            foreach (var dto in combos)
            {
                var entity = new Combo();
                if (!ComboMapper.ToCombo(dto, entity))
                    throw new ArgumentException("Null definition in batch.", nameof(combos));
                context.Combo.Add(entity);
            }
            // One SaveChanges transaction, including all FK checks. Errors reach the importer.
            context.SaveChanges();
#else
            try
            {
                using (var context = CreateContext())
                {
                    context.Configuration.AutoDetectChangesEnabled = false;
                    foreach (var combo in combos)
                    {
                        var entity = new Combo();
                        ComboMapper.ToCombo(combo, entity);
                        context.Combo.Add(entity);
                    }

                    context.Configuration.AutoDetectChangesEnabled = true;
                    context.SaveChanges();
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
            }
#endif
        }

        public ComboDTO Insert(ComboDTO combo)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var entity = new Combo();
#if NET11_0_OR_GREATER
                    if (!ComboMapper.ToCombo(combo, entity)) return null;
#else
                    ComboMapper.ToCombo(combo, entity);
#endif
                    context.Combo.Add(entity);
                    context.SaveChanges();
                    if (ComboMapper.ToComboDTO(entity, combo))
                    {
                        return combo;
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

        public IEnumerable<ComboDTO> LoadAll()
        {
            using (var context = CreateContext())
            {
                var result = new List<ComboDTO>();
                foreach (var combo in context.Combo)
                {
                    var dto = new ComboDTO();
                    ComboMapper.ToComboDTO(combo, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public ComboDTO LoadById(short comboId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var dto = new ComboDTO();
                    if (ComboMapper.ToComboDTO(context.Combo.FirstOrDefault(s => s.SkillVNum.Equals(comboId)), dto))
                    {
                        return dto;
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

        public IEnumerable<ComboDTO> LoadBySkillVnum(short skillVNum)
        {
            using (var context = CreateContext())
            {
                var result = new List<ComboDTO>();
                foreach (var combo in context.Combo.Where(c => c.SkillVNum == skillVNum))
                {
                    var dto = new ComboDTO();
                    ComboMapper.ToComboDTO(combo, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public IEnumerable<ComboDTO> LoadByVNumHitAndEffect(short skillVNum, short hit, short effect)
        {
            using (var context = CreateContext())
            {
                var result = new List<ComboDTO>();
                foreach (var combo in context.Combo.Where(s =>
                    s.SkillVNum == skillVNum && s.Hit == hit && s.Effect == effect))
                {
                    var dto = new ComboDTO();
                    ComboMapper.ToComboDTO(combo, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        #endregion
    }
}