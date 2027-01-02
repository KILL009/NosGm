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
    public class MapTypeMapDAO : IMapTypeMapDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        // Each operation owns a fresh context from this fixed-database factory.
        public MapTypeMapDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public void Insert(List<MapTypeMapDTO> mapTypeMaps)
        {
            try
            {
                using (var context = CreateContext())
                {
                    context.Configuration.AutoDetectChangesEnabled = false;
                    foreach (var mapTypeMap in mapTypeMaps)
                    {
                        var entity = new MapTypeMap();
#if NET11_0_OR_GREATER
                        if (!MapTypeMapMapper.ToMapTypeMap(mapTypeMap, entity)) throw new ArgumentException("Null definition or relationship in batch.");
#else
                        MapTypeMapMapper.ToMapTypeMap(mapTypeMap, entity);
#endif
                        context.MapTypeMap.Add(entity);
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

        public IEnumerable<MapTypeMapDTO> LoadAll()
        {
            using (var context = CreateContext())
            {
                var result = new List<MapTypeMapDTO>();
                foreach (var MapTypeMap in context.MapTypeMap)
                {
                    var dto = new MapTypeMapDTO();
                    MapTypeMapMapper.ToMapTypeMapDTO(MapTypeMap, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public MapTypeMapDTO LoadByMapAndMapType(short mapId, short maptypeId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var dto = new MapTypeMapDTO();
                    if (MapTypeMapMapper.ToMapTypeMapDTO(
                        context.MapTypeMap.FirstOrDefault(i => i.MapId.Equals(mapId) && i.MapTypeId.Equals(maptypeId)),
                        dto)) return dto;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public IEnumerable<MapTypeMapDTO> LoadByMapId(short mapId)
        {
            using (var context = CreateContext())
            {
                var result = new List<MapTypeMapDTO>();
                foreach (var MapTypeMap in context.MapTypeMap.Where(c => c.MapId.Equals(mapId)))
                {
                    var dto = new MapTypeMapDTO();
                    MapTypeMapMapper.ToMapTypeMapDTO(MapTypeMap, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public IEnumerable<MapTypeMapDTO> LoadByMapTypeId(short maptypeId)
        {
            using (var context = CreateContext())
            {
                var result = new List<MapTypeMapDTO>();
                foreach (var MapTypeMap in context.MapTypeMap.Where(c => c.MapTypeId.Equals(maptypeId)))
                {
                    var dto = new MapTypeMapDTO();
                    MapTypeMapMapper.ToMapTypeMapDTO(MapTypeMap, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        #endregion
    }
}