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
    public class PortalDAO : IPortalDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        // Each operation owns a fresh context from this fixed-database factory.
        public PortalDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public void Insert(List<PortalDTO> portals)
        {
            try
            {
                using (var context = CreateContext())
                {
                    context.Configuration.AutoDetectChangesEnabled = false;
                    foreach (var Item in portals)
                    {
                        var entity = new Portal();
#if NET11_0_OR_GREATER
                        if (!PortalMapper.ToPortal(Item, entity)) throw new ArgumentException("Null definition or relationship in batch.");
#else
                        PortalMapper.ToPortal(Item, entity);
#endif
                        context.Portal.Add(entity);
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

        public PortalDTO Insert(PortalDTO portal)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var entity = new Portal();
#if NET11_0_OR_GREATER
                    if (!PortalMapper.ToPortal(portal, entity)) return null;
#else
                    PortalMapper.ToPortal(portal, entity);
#endif
                    context.Portal.Add(entity);
                    context.SaveChanges();
                    if (PortalMapper.ToPortalDTO(entity, portal)) return portal;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public IEnumerable<PortalDTO> LoadByMap(short mapId)
        {
            using (var context = CreateContext())
            {
                var result = new List<PortalDTO>();
                foreach (var Portalobject in context.Portal.Where(c => c.SourceMapId.Equals(mapId)))
                {
                    var dto = new PortalDTO();
                    PortalMapper.ToPortalDTO(Portalobject, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public IEnumerable<PortalDTO> LoadAll()
        {
            using (var context = CreateContext())
            {
                var result = new List<PortalDTO>();
                foreach (var Map in context.Portal)
                {
                    var dto = new PortalDTO();
                    PortalMapper.ToPortalDTO(Map, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        #endregion
    }
}