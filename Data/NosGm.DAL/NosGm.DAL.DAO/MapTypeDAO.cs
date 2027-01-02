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
    public class MapTypeDAO : IMapTypeDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        // Each operation owns a fresh context from this fixed-database factory.
        public MapTypeDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public void Insert(List<MapTypeDTO> mapType)
        {
            try
            {
                using (var context = CreateContext())
                {
                    context.Configuration.AutoDetectChangesEnabled = false;
                    foreach (var RespawnMapType in mapType)
                    {
                        var entity = new MapType();
#if NET11_0_OR_GREATER
                        if (!MapTypeMapper.ToMapType(RespawnMapType, entity)) throw new ArgumentException("Null definition or relationship in batch.");
#else
                        MapTypeMapper.ToMapType(RespawnMapType, entity);
#endif
                        context.MapType.Add(entity);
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

        public MapTypeDTO Insert(ref MapTypeDTO mapType)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var entity = new MapType();
#if NET11_0_OR_GREATER
                    if (!MapTypeMapper.ToMapType(mapType, entity)) return null;
#else
                    MapTypeMapper.ToMapType(mapType, entity);
#endif
                    context.MapType.Add(entity);
                    context.SaveChanges();
                    if (MapTypeMapper.ToMapTypeDTO(entity, mapType)) return mapType;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public IEnumerable<MapTypeDTO> LoadAll()
        {
            using (var context = CreateContext())
            {
                var result = new List<MapTypeDTO>();
                foreach (var MapType in context.MapType)
                {
                    var dto = new MapTypeDTO();
                    MapTypeMapper.ToMapTypeDTO(MapType, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public MapTypeDTO LoadById(short maptypeId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var dto = new MapTypeDTO();
                    if (MapTypeMapper.ToMapTypeDTO(context.MapType.FirstOrDefault(s => s.MapTypeId.Equals(maptypeId)),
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

        #endregion
    }
}