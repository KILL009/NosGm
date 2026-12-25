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
    public class PenaltyLogDAO : IPenaltyLogDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        // The caller owns configuration; each operation takes ownership of a fresh context.
        public PenaltyLogDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public DeleteResult Delete(int penaltyLogId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var PenaltyLog = context.PenaltyLog.FirstOrDefault(c => c.PenaltyLogId.Equals(penaltyLogId));

                    if (PenaltyLog != null)
                    {
                        context.PenaltyLog.Remove(PenaltyLog);
                        context.SaveChanges();
                    }

                    return DeleteResult.Deleted;
                }
            }
            catch (Exception e)
            {
                Logger.Error(
                    string.Format(Language.Instance.GetMessageFromKey("DELETE_PENALTYLOG_ERROR"), penaltyLogId,
                        e.Message), e);
                return DeleteResult.Error;
            }
        }

        public SaveResult InsertOrUpdate(ref PenaltyLogDTO log)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var id = log.PenaltyLogId;
                    var entity = context.PenaltyLog.FirstOrDefault(c => c.PenaltyLogId.Equals(id));

                    if (entity == null)
                    {
                        log = insert(log, context);
                        return SaveResult.Inserted;
                    }

                    log = update(entity, log, context);
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
                Logger.Error(
                    string.Format(Language.Instance.GetMessageFromKey("UPDATE_PENALTYLOG_ERROR"), log.PenaltyLogId,
                        e.Message), e);
                return SaveResult.Error;
            }
        }

        public IEnumerable<PenaltyLogDTO> LoadAll()
        {
            using (var context = CreateContext())
            {
                var result = new List<PenaltyLogDTO>();
                foreach (var entity in context.PenaltyLog)
                {
                    var dto = new PenaltyLogDTO();
                    PenaltyLogMapper.ToPenaltyLogDTO(entity, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public IEnumerable<PenaltyLogDTO> LoadByAccount(long accountId)
        {
            using (var context = CreateContext())
            {
                var result = new List<PenaltyLogDTO>();
                foreach (var PenaltyLog in context.PenaltyLog.Where(s => s.AccountId.Equals(accountId)))
                {
                    var dto = new PenaltyLogDTO();
                    PenaltyLogMapper.ToPenaltyLogDTO(PenaltyLog, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public PenaltyLogDTO LoadById(int penaltyLogId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var dto = new PenaltyLogDTO();
                    if (PenaltyLogMapper.ToPenaltyLogDTO(
                        context.PenaltyLog.FirstOrDefault(s => s.PenaltyLogId.Equals(penaltyLogId)), dto)) return dto;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public IEnumerable<PenaltyLogDTO> LoadByIp(string ip)
        {
            using (var context = CreateContext())
            {
                var cleanIp = ip.Replace("tcp://", "");
                cleanIp = cleanIp.Substring(0,
                    cleanIp.LastIndexOf(":") > 0 ? cleanIp.LastIndexOf(":") : cleanIp.Length);
                var result = new List<PenaltyLogDTO>();
                foreach (var PenaltyLog in context.PenaltyLog.Where(s => s.IP.Contains(cleanIp)))
                {
                    var dto = new PenaltyLogDTO();
                    PenaltyLogMapper.ToPenaltyLogDTO(PenaltyLog, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        private static PenaltyLogDTO insert(PenaltyLogDTO penaltylog, NosGmContext context)
        {
            var entity = new PenaltyLog();
            PenaltyLogMapper.ToPenaltyLog(penaltylog, entity);
            context.PenaltyLog.Add(entity);
            context.SaveChanges();
            if (PenaltyLogMapper.ToPenaltyLogDTO(entity, penaltylog)) return penaltylog;

            return null;
        }

        private static PenaltyLogDTO update(PenaltyLog entity, PenaltyLogDTO penaltylog, NosGmContext context)
        {
            if (entity != null)
            {
                PenaltyLogMapper.ToPenaltyLog(penaltylog, entity);
                context.SaveChanges();
            }

            if (PenaltyLogMapper.ToPenaltyLogDTO(entity, penaltylog)) return penaltylog;

            return null;
        }

        #endregion
    }
}