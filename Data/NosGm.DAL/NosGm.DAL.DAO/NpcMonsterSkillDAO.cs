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
    public class NpcMonsterSkillDAO : INpcMonsterSkillDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        // Each operation owns a fresh context from this fixed-database factory.
        public NpcMonsterSkillDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public NpcMonsterSkillDTO Insert(ref NpcMonsterSkillDTO npcMonsterSkill)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var entity = new NpcMonsterSkill();
#if NET11_0_OR_GREATER
                    if (!NpcMonsterSkillMapper.ToNpcMonsterSkill(npcMonsterSkill, entity)) return null;
#else
                    NpcMonsterSkillMapper.ToNpcMonsterSkill(npcMonsterSkill, entity);
#endif
                    context.NpcMonsterSkill.Add(entity);
                    context.SaveChanges();
                    if (NpcMonsterSkillMapper.ToNpcMonsterSkillDTO(entity, npcMonsterSkill)) return npcMonsterSkill;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public void Insert(List<NpcMonsterSkillDTO> skills)
        {
            try
            {
                using (var context = CreateContext())
                {
                    context.Configuration.AutoDetectChangesEnabled = false;
                    foreach (var Skill in skills)
                    {
                        var entity = new NpcMonsterSkill();
#if NET11_0_OR_GREATER
                        if (!NpcMonsterSkillMapper.ToNpcMonsterSkill(Skill, entity)) throw new ArgumentException("Null definition or relationship in batch.");
#else
                        NpcMonsterSkillMapper.ToNpcMonsterSkill(Skill, entity);
#endif
                        context.NpcMonsterSkill.Add(entity);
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

        public List<NpcMonsterSkillDTO> LoadAll()
        {
            using (var context = CreateContext())
            {
                var result = new List<NpcMonsterSkillDTO>();
                foreach (var NpcMonsterSkillobject in context.NpcMonsterSkill)
                {
                    var dto = new NpcMonsterSkillDTO();
                    NpcMonsterSkillMapper.ToNpcMonsterSkillDTO(NpcMonsterSkillobject, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public IEnumerable<NpcMonsterSkillDTO> LoadByNpcMonster(short npcId)
        {
            using (var context = CreateContext())
            {
                var result = new List<NpcMonsterSkillDTO>();
                foreach (var NpcMonsterSkillobject in context.NpcMonsterSkill.Where(i => i.NpcMonsterVNum == npcId))
                {
                    var dto = new NpcMonsterSkillDTO();
                    NpcMonsterSkillMapper.ToNpcMonsterSkillDTO(NpcMonsterSkillobject, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        #endregion
    }
}