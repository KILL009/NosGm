using NosGm.Core;
using NosGm.DAL.EF;
#if !NET11_0_OR_GREATER
using NosGm.DAL.EF.Helpers;
#endif
using NosGm.DAL.Interface;
using NosGm.Data;
using NosGm.Data.Enums;
using NosGm.Mapper.Mappers;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NosGm.DAL.DAO
{
    public class CharacterTimespaceLogDAO : ICharacterTimespaceLogDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public CharacterTimespaceLogDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();

        private static CharacterTimespaceLogDTO MapLog(CharacterTimespaceLog entity)
        {
            var dto = new CharacterTimespaceLogDTO();
            return CharacterTimespaceLogMapper.ToTimespaceLogDTO(entity, dto) ? dto : null;
        }

        public CharacterTimespaceLogDTO GetHighestScoreByScriptedInstanceId(long scriptedInstanceId)
        {
            using var context = CreateContext();
            return MapLog(context.CharacterTimespaceLog.Where(x => x.ScriptedInstanceId == scriptedInstanceId)
                .OrderByDescending(x => x.Score).ThenBy(x => x.LogId).FirstOrDefault());
        }

        public List<CharacterTimespaceLogDTO> LoadAll()
        {
            using var context = CreateContext();
            return context.CharacterTimespaceLog.ToList().Select(MapLog).ToList();
        }

        public IEnumerable<CharacterTimespaceLogDTO> LoadByCharactedId(long characterId)
        {
            using var context = CreateContext();
            return context.CharacterTimespaceLog.Where(x => x.CharacterId == characterId).ToList().Select(MapLog).ToList();
        }

        public bool IdAlreadySet(long id)
        {
            using var context = CreateContext();
            return context.CharacterTimespaceLog.Any(x => x.LogId == id);
        }

        // Preserve the existing append API. Database identity is not a character identity.
        public CharacterTimespaceLogDTO Insert(CharacterTimespaceLogDTO timespaceLog)
        {
            if (timespaceLog == null || timespaceLog.LogId != 0) return null;
            try
            {
                using var context = CreateContext();
                var entity = new CharacterTimespaceLog();
                if (!CharacterTimespaceLogMapper.ToTimespaceLog(timespaceLog, entity)) return null;
                context.CharacterTimespaceLog.Add(entity);
                context.SaveChanges();
                CharacterTimespaceLogMapper.ToTimespaceLogDTO(entity, timespaceLog);
                return timespaceLog;
            }
            catch (Exception e) { Logger.Error(e); return null; }
        }

        // The legacy upsert compared date/character/score but omitted the scripted instance.
        // Include the existing instance field so two TimeSpaces cannot overwrite each other's log.
        private static CharacterTimespaceLog StageLog(NosGmContext context, CharacterTimespaceLogDTO dto)
        {
            var entity = context.CharacterTimespaceLog.SingleOrDefault(x =>
                x.CharacterId == dto.CharacterId && x.ScriptedInstanceId == dto.ScriptedInstanceId &&
                x.Date == dto.Date && x.Score == dto.Score);
            if (dto.LogId != 0 && (entity == null || entity.LogId != dto.LogId))
                throw new InvalidOperationException("TimeSpace log identity does not match its historical key.");
            if (entity == null)
            {
                entity = new CharacterTimespaceLog();
                if (!CharacterTimespaceLogMapper.ToTimespaceLog(dto, entity))
                    throw new ArgumentException("Unable to map TimeSpace log.", nameof(dto));
                context.CharacterTimespaceLog.Add(entity);
            }
            else
            {
                // Historical key is already matched. Never rewrite a tracked primary key.
                entity.IsFailed = dto.IsFailed;
            }
            return entity;
        }

        public SaveResult InsertOrUpdate(CharacterTimespaceLogDTO card)
        {
            if (card == null) return SaveResult.Error;
            try
            {
                using var context = CreateContext();
                using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
                var entity = StageLog(context, card);
                bool inserting = entity.LogId == 0;
                context.SaveChanges();
                transaction.Commit();
                CharacterTimespaceLogMapper.ToTimespaceLogDTO(entity, card);
                return inserting ? SaveResult.Inserted : SaveResult.Updated;
            }
            catch (Exception e) { Logger.Error(e); return SaveResult.Error; }
        }

        public SaveResult InsertOrUpdateFromList(IEnumerable<CharacterTimespaceLogDTO> logs)
        {
            if (logs == null) return SaveResult.Error;
            try
            {
                using var context = CreateContext();
                using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
                var pending = new List<KeyValuePair<CharacterTimespaceLogDTO, CharacterTimespaceLog>>();
                var seen = new HashSet<(long Character, short Instance, DateTime Date, long Score)>();
                foreach (var dto in logs)
                {
                    if (dto == null || !seen.Add((dto.CharacterId, dto.ScriptedInstanceId, dto.Date, dto.Score)))
                        return SaveResult.Error;
                    pending.Add(new KeyValuePair<CharacterTimespaceLogDTO, CharacterTimespaceLog>(
                        dto, StageLog(context, dto)));
                }
                context.SaveChanges();
                transaction.Commit();
                foreach (var pair in pending) CharacterTimespaceLogMapper.ToTimespaceLogDTO(pair.Value, pair.Key);
                return SaveResult.Inserted;
            }
            catch (Exception e) { Logger.Error(e); return SaveResult.Error; }
        }
#else
        public CharacterTimespaceLogDTO GetHighestScoreByScriptedInstanceId(long scriptedInstanceId)
        {
            var context = DataAccessHelper.CreateContext();
            var entity = context.CharacterTimespaceLog.Where(s => s.ScriptedInstanceId == scriptedInstanceId).OrderByDescending(s => s.Score).FirstOrDefault();
            var dto = new CharacterTimespaceLogDTO();
            CharacterTimespaceLogMapper.ToTimespaceLogDTO(entity, dto);
            return dto;
        }

        public List<CharacterTimespaceLogDTO> LoadAll()
        {
            var context = DataAccessHelper.CreateContext();
            var result = new List<CharacterTimespaceLogDTO>();
            foreach (var battlePassItem in context.CharacterTimespaceLog)
            {
                var dto = new CharacterTimespaceLogDTO();
                CharacterTimespaceLogMapper.ToTimespaceLogDTO(battlePassItem, dto);
                result.Add(dto);
            }
            return result;
        }

        public SaveResult InsertOrUpdateFromList(IEnumerable<CharacterTimespaceLogDTO> logs)
        {
            try
            {
                var context = DataAccessHelper.CreateContext();
                context.Configuration.AutoDetectChangesEnabled = false;
                foreach (var card in logs)
                {
                    InsertOrUpdate(card);
                }
                context.Configuration.AutoDetectChangesEnabled = true;
                context.SaveChanges();
                return SaveResult.Inserted;
            }
            catch (Exception e)
            {
                Logger.Log.Error("InsertOrUpdateFromList", e);
                return SaveResult.Error;
            }
        }

        public SaveResult InsertOrUpdate(CharacterTimespaceLogDTO card)
        {
            try
            {
                var context = DataAccessHelper.CreateContext();
                long logId = card.ScriptedInstanceId;
                var entity = context.CharacterTimespaceLog.FirstOrDefault(c => c.Date == card.Date && c.CharacterId == card.CharacterId && c.Score == card.Score);

                if (entity == null)
                {
                    card = insert(card, context);
                    return SaveResult.Inserted;
                }

                var r = new CharacterTimespaceLog();
                CharacterTimespaceLogMapper.ToTimespaceLog(card, r);
                var z = new CharacterTimespaceLogDTO();
                CharacterTimespaceLogMapper.ToTimespaceLogDTO(entity, z);
                update(r, z, context);
                return SaveResult.Updated;
            }
            catch (Exception e)
            {
                Logger.Log.Error(string.Format(Language.Instance.GetMessageFromKey("UPDATE_CARD_ERROR"), card.LogId, e.Message), e);
                return SaveResult.Error;
            }
        }

        public IEnumerable<CharacterTimespaceLogDTO> LoadByCharactedId(long characterId)
        {
            var context = DataAccessHelper.CreateContext();
            var result = new List<CharacterTimespaceLogDTO>();
            foreach (var entity in context.CharacterTimespaceLog.Where(s => s.CharacterId == characterId))
            {
                var dto = new CharacterTimespaceLogDTO();
                CharacterTimespaceLogMapper.ToTimespaceLogDTO(entity, dto);
                result.Add(dto);
            }
            return result;
        }

        public bool IdAlreadySet(long id)
        {
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                {
                    return context.CharacterTimespaceLog.Any(gl => gl.LogId == id);
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return false;
            }
        }

        public CharacterTimespaceLogDTO Insert(CharacterTimespaceLogDTO timespaceLog)
        {
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                {
                    var entity = new CharacterTimespaceLog();
                    CharacterTimespaceLogMapper.ToTimespaceLog(timespaceLog, entity);
                    context.CharacterTimespaceLog.Add(entity);
                    context.SaveChanges();
                    if (CharacterTimespaceLogMapper.ToTimespaceLogDTO(entity, timespaceLog)) return timespaceLog;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        private static CharacterTimespaceLogDTO insert(CharacterTimespaceLogDTO card, NosGmContext context)
        {
            var entity = new CharacterTimespaceLog();
            CharacterTimespaceLogMapper.ToTimespaceLog(card, entity);
            context.CharacterTimespaceLog.Add(entity);
            context.SaveChanges();
            if (CharacterTimespaceLogMapper.ToTimespaceLogDTO(entity, card))
            {
                return card;
            }

            return null;
        }

        
        private static void update(CharacterTimespaceLog entity, CharacterTimespaceLogDTO card, NosGmContext context)
        {
            context.CharacterTimespaceLog.AddOrUpdateExtension(entity);
            context.SaveChanges();
        }
#endif
    }
}
