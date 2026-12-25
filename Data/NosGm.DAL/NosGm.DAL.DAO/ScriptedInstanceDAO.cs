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
    public class ScriptedInstanceDAO : IScriptedInstanceDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public ScriptedInstanceDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public void Insert(List<ScriptedInstanceDTO> scriptedInstances)
        {
#if NET11_0_OR_GREATER
            ArgumentNullException.ThrowIfNull(scriptedInstances);
            using var context = CreateContext();
            foreach (var dto in scriptedInstances)
            {
                var entity = new ScriptedInstance();
                if (!ScriptedInstanceMapper.ToScriptedInstance(dto, entity))
                    throw new ArgumentException("Null definition in batch.", nameof(scriptedInstances));
                context.ScriptedInstance.Add(entity);
            }
            // One SaveChanges transaction, including all FK checks. Errors reach the importer.
            context.SaveChanges();
#else
            try
            {
                using (var context = CreateContext())
                {
                    context.Configuration.AutoDetectChangesEnabled = false;
                    foreach (var scriptedInstance in scriptedInstances)
                    {
                        var entity = new ScriptedInstance();
                        ScriptedInstanceMapper.ToScriptedInstance(scriptedInstance, entity);
                        context.ScriptedInstance.Add(entity);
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

        public ScriptedInstanceDTO Insert(ScriptedInstanceDTO scriptedInstance)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var entity = new ScriptedInstance();
#if NET11_0_OR_GREATER
                    if (!ScriptedInstanceMapper.ToScriptedInstance(scriptedInstance, entity)) return null;
#else
                    ScriptedInstanceMapper.ToScriptedInstance(scriptedInstance, entity);
#endif
                    context.ScriptedInstance.Add(entity);
                    context.SaveChanges();
                    if (ScriptedInstanceMapper.ToScriptedInstanceDTO(entity, scriptedInstance)) return scriptedInstance;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public IEnumerable<ScriptedInstanceDTO> LoadByMap(short mapId)
        {
            using (var context = CreateContext())
            {
                var result = new List<ScriptedInstanceDTO>();
                foreach (var timespaceObject in context.ScriptedInstance.Where(c => c.MapId.Equals(mapId)))
                {
                    var dto = new ScriptedInstanceDTO();
                    ScriptedInstanceMapper.ToScriptedInstanceDTO(timespaceObject, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        #endregion
    }
}