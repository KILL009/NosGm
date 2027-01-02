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
    public class RaidboxDAO : IRaidboxDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public RaidboxDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public RaidboxDTO Insert(RaidboxDTO item)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var entity = new Raidbox();
#if NET11_0_OR_GREATER
                    if (!RaidboxMapper.ToRaidbox(item, entity)) return null;
#else
                    RaidboxMapper.ToRaidbox(item, entity);
#endif
                    context.Raidbox.Add(entity);
                    context.SaveChanges();
                    if (RaidboxMapper.ToRaidboxDTO(entity, item)) return item;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public IEnumerable<RaidboxDTO> LoadAll()
        {
            using (var context = CreateContext())
            {
                var result = new List<RaidboxDTO>();
                foreach (var item in context.Raidbox)
                {
                    var dto = new RaidboxDTO();
                    RaidboxMapper.ToRaidboxDTO(item, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public RaidboxDTO LoadById(short id)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var dto = new RaidboxDTO();
                    if (RaidboxMapper.ToRaidboxDTO(
                        context.Raidbox.FirstOrDefault(i => i.RaidboxId.Equals(id)), dto))
                        return dto;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public IEnumerable<RaidboxDTO> LoadByItemVNum(short vnum)
        {
            using (var context = CreateContext())
            {
                var result = new List<RaidboxDTO>();
                foreach (var item in context.Raidbox.Where(s => s.OriginalItemVNum == vnum))
                {
                    var dto = new RaidboxDTO();
                    RaidboxMapper.ToRaidboxDTO(item, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public IEnumerable<RaidboxDTO> LoadByItemVNumAndDesign(short vnum, short design)
        {
            using (NosGmContext context = CreateContext())
            {
                List<RaidboxDTO> result = new List<RaidboxDTO>();
                foreach (Raidbox item in context.Raidbox.Where(s => s.OriginalItemVNum == vnum && s.OriginalItemDesign == design))
                {
                    RaidboxDTO dto = new RaidboxDTO();
                    Mapper.Mappers.RaidboxMapper.ToRaidboxDTO(item, dto);
                    result.Add(dto);
                }
                return result;
            }
        }

        #endregion
    }
}