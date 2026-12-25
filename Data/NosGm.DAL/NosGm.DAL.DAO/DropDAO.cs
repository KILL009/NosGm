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
    public class DropDAO : IDropDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        // Each operation owns a fresh context from this fixed-database factory.
        public DropDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public void Insert(List<DropDTO> drops)
        {
            try
            {
                using (var context = CreateContext())
                {
                    context.Configuration.AutoDetectChangesEnabled = false;
                    foreach (var Drop in drops)
                    {
                        var entity = new Drop();
#if NET11_0_OR_GREATER
                        if (!DropMapper.ToDrop(Drop, entity)) throw new ArgumentException("Null definition or relationship in batch.");
#else
                        DropMapper.ToDrop(Drop, entity);
#endif
                        context.Drop.Add(entity);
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

        public DropDTO Insert(DropDTO drop)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var entity = new Drop();
#if NET11_0_OR_GREATER
                    if (!DropMapper.ToDrop(drop, entity)) return null;
#endif
                    context.Drop.Add(entity);
                    context.SaveChanges();
                    if (DropMapper.ToDropDTO(entity, drop)) return drop;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public List<DropDTO> LoadAll()
        {
            using (var context = CreateContext())
            {
                var result = new List<DropDTO>();
                foreach (var entity in context.Drop)
                {
                    var dto = new DropDTO();
                    DropMapper.ToDropDTO(entity, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public IEnumerable<DropDTO> LoadByMapOrMonsters(short mapTypeId, List<short> monsterVNums)
        {
            using (NosGmContext context = CreateContext())
            {
                List<DropDTO> result = new List<DropDTO>();

#if NET11_0_OR_GREATER
                ArgumentNullException.ThrowIfNull(monsterVNums);
                foreach (Drop Drop in context.Drop.Where(s =>
                    (s.MonsterVNum.HasValue && monsterVNums.Contains(s.MonsterVNum.Value)) || s.MapTypeId == mapTypeId))
#else
                foreach (Drop Drop in context.Drop.Where(s => monsterVNums.Contains(s.MonsterVNum.Value) || s.MapTypeId == mapTypeId))
#endif
                {
                    DropDTO dto = new DropDTO();
                    Mapper.Mappers.DropMapper.ToDropDTO(Drop, dto);
                    result.Add(dto);
                }
                return result;
            }
        }

        public IEnumerable<DropDTO> LoadByMonster(short monsterVNum)
        {
            using (var context = CreateContext())
            {
                var result = new List<DropDTO>();

                foreach (var Drop in context.Drop.Where(s => s.MonsterVNum == monsterVNum || s.MonsterVNum == null))
                {
                    var dto = new DropDTO();
                    DropMapper.ToDropDTO(Drop, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        #endregion
    }
}