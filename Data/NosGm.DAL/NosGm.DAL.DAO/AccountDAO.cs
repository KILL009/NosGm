using NosGm.DAL.EF;
#if !NET11_0_OR_GREATER
using NosGm.DAL.EF.Helpers;
#endif
using NosGm.DAL.Interface;
using NosGm.Data;
using NosGm.Data.Enums;
using NosGm.Domain;
using NosGm.Mapper.Mappers;
#if NET11_0_OR_GREATER
using NosGm.Core;
using Microsoft.Data.SqlClient;
#else
using NosGm.LoggerService;
#endif
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace NosGm.DAL.DAO
{
    public class AccountDAO : IAccountDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        // The caller owns configuration; each operation takes ownership of a fresh context.
        public AccountDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public bool ContainsAccounts()
        {
            try
            {
                using (var context = CreateContext())
                {
                    return context.Account.AsNoTracking().Any();
                }
            }
            catch (Exception e)
            {
#if NET11_0_OR_GREATER
                Logger.Error($"Account DAO operation failed ({e.GetType().Name}).");
#else
                LoggerService.LogServer.Logger.LogAsync($"Message: {e.Message} | Source: {e.Source} | Data: {e.Data}", LogType.ERROR);
#endif
                throw;
            }
        }

        public void Insert(List<AccountDTO> account)
        {
            try
            {
                using (var context = CreateContext())
                {
                    context.Configuration.AutoDetectChangesEnabled = false;
                    foreach (var Account in account)
                    {
                        var entity = new Account();
                        AccountMapper.ToAccount(Account, entity);
                        context.Account.Add(entity);
                    }

                    context.Configuration.AutoDetectChangesEnabled = true;
                    context.SaveChanges();
                }
            }
            catch (Exception e)
            {
#if NET11_0_OR_GREATER
                Logger.Error($"Account DAO operation failed ({e.GetType().Name}).");
#else
                LoggerService.LogServer.Logger.LogAsync($"Message: {e.Message} | Source: {e.Source} | Data: {e.Data}", LogType.ERROR);
#endif
            }
        }

        public DeleteResult Delete(long accountId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var account = context.Account.FirstOrDefault(c => c.AccountId.Equals(accountId));

                    if (account != null)
                    {
                        context.Account.Remove(account);
                        context.SaveChanges();
                    }

                    return DeleteResult.Deleted;
                }
            }
            catch (Exception e)
            {
#if NET11_0_OR_GREATER
                Logger.Error($"Account DAO operation failed ({e.GetType().Name}).");
#else
                LoggerService.LogServer.Logger.LogAsync($"Message: {e.Message} | Source: {e.Source} | Data: {e.Data}", LogType.ERROR);
#endif
                return DeleteResult.Error;
            }
        }

        public SaveResult InsertOrUpdate(ref AccountDTO account)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var accountId = account.AccountId;
                    var entity = context.Account.FirstOrDefault(c => c.AccountId.Equals(accountId));

                    if (entity == null)
                    {
                        account = insert(account, context);
                        return SaveResult.Inserted;
                    }

                    account = update(entity, account, context);
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
#if NET11_0_OR_GREATER
                Logger.Error($"Account DAO operation failed ({e.GetType().Name}).");
#else
                LoggerService.LogServer.Logger.LogAsync($"Message: {e.Message} | Source: {e.Source} | Data: {e.Data}", LogType.ERROR);
#endif
                return SaveResult.Error;
            }
        }

        public AccountDTO LoadById(long accountId)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var account = context.Account.AsNoTracking().FirstOrDefault(a => a.AccountId.Equals(accountId));
                    if (account != null)
                    {
                        var accountDTO = new AccountDTO();
                        if (AccountMapper.ToAccountDTO(account, accountDTO))
                        {
                            return accountDTO;
                        }
                    }
                }
            }
            catch (Exception e)
            {
#if NET11_0_OR_GREATER
                Logger.Error($"Account DAO operation failed ({e.GetType().Name}).");
#else
                LoggerService.LogServer.Logger.LogAsync($"Message: {e.Message} | Source: {e.Source} | Data: {e.Data}", LogType.ERROR);
#endif
            }

            return null;
        }

        public AccountDTO LoadByName(string name)
        {
            try
            {
                using (var context = CreateContext())
                {
                    var account = context.Account.AsNoTracking().FirstOrDefault(a => a.Name.Equals(name));
                    if (account != null)
                    {
                        var accountDTO = new AccountDTO();
                        if (AccountMapper.ToAccountDTO(account, accountDTO))
                        {
                            return accountDTO;
                        }
                    }
                }
            }
            catch (Exception e)
            {
#if NET11_0_OR_GREATER
                Logger.Error($"Account DAO operation failed ({e.GetType().Name}).");
#else
                LoggerService.LogServer.Logger.LogAsync($"Message: {e.Message} | Source: {e.Source} | Data: {e.Data}", LogType.ERROR);
#endif
            }

            return null;
        }

        public bool TryUpgradePassword(long accountId, string expectedPassword, string upgradedPassword)
        {
            if (accountId <= 0 || expectedPassword == null || string.IsNullOrWhiteSpace(upgradedPassword) ||
                upgradedPassword.Length > 255)
            {
                return false;
            }

            try
            {
                using (var context = CreateContext())
                {
#if NET11_0_OR_GREATER
                    // Lock the row before rechecking the exact hash; prevent two concurrent upgrades
                    // of the same credential from both succeeding. Never compare hashes using SQL collation.
                    using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
                    Account entity = context.Account.SqlQuery(
                        "SELECT * FROM dbo.[Account] WITH (UPDLOCK, HOLDLOCK) WHERE AccountId = @id",
                        new SqlParameter("@id", accountId)).SingleOrDefault();
#else
                    Account entity = context.Account.FirstOrDefault(a => a.AccountId.Equals(accountId));
#endif
                    if (entity == null ||
                        !string.Equals(entity.Password, expectedPassword, StringComparison.Ordinal))
                    {
                        return false;
                    }

                    entity.Password = upgradedPassword;
#if NET11_0_OR_GREATER
                    if (context.SaveChanges() != 1) return false;
                    transaction.Commit();
                    return true;
#else
                    return context.SaveChanges() == 1;
#endif
                }
            }
            catch (Exception e)
            {
#if NET11_0_OR_GREATER
                Logger.Error($"Account DAO operation failed ({e.GetType().Name}).");
#else
                LoggerService.LogServer.Logger.LogAsync(
                    $"Unable to upgrade password hash for AccountId={accountId}. Message: {e.Message} | Source: {e.Source}",
                    LogType.ERROR);
#endif
                return false;
            }
        }

        public bool TryUpdateLanguage(long accountId, string language)
        {
            if (accountId <= 0 || string.IsNullOrWhiteSpace(language) || language.Length > 10)
            {
                return false;
            }

            try
            {
                using (var context = CreateContext())
                {
                    Account entity = context.Account.FirstOrDefault(a => a.AccountId.Equals(accountId));
                    if (entity == null)
                    {
                        return false;
                    }

                    if (string.Equals(entity.Language, language, StringComparison.Ordinal))
                    {
                        return true;
                    }

                    entity.Language = language;
                    return context.SaveChanges() == 1;
                }
            }
            catch (Exception e)
            {
#if NET11_0_OR_GREATER
                Logger.Error($"Account DAO operation failed ({e.GetType().Name}).");
#else
                LoggerService.LogServer.Logger.LogAsync(
                    $"Unable to update account language for AccountId={accountId}. Message: {e.Message} | Source: {e.Source}",
                    LogType.ERROR);
#endif
                return false;
            }
        }

        public async Task WriteGeneralLog(long accountId, string ipAddress, long? characterId, GeneralLogType logType,
            string logData)
        {
            var dto = new GeneralLogDTO
            {
                AccountId = accountId,
                IpAddress = ipAddress,
                Timestamp = DateTime.Now,
                LogType = logType.ToString(),
                LogData = logData,
                CharacterId = characterId
            };

#if !NET11_0_OR_GREATER
            if (GeneralLogBatchWriter.TryEnqueue(dto))
            {
                return;
            }
#endif
            // Modern pilot writes immediately through its injected context; no shared legacy queue.

            var stopwatch = Stopwatch.StartNew();
            bool success = false;
            try
            {
                using (var context = CreateContext())
                {
                    var log = new GeneralLog
                    {
                        AccountId = dto.AccountId,
                        IpAddress = dto.IpAddress,
                        Timestamp = dto.Timestamp,
                        LogType = dto.LogType,
                        LogData = dto.LogData,
                        CharacterId = dto.CharacterId
                    };

                    context.GeneralLog.Add(log);
                    await context.SaveChangesAsync().ConfigureAwait(false);
                    success = true;
                }
            }
            catch (Exception e)
            {
#if NET11_0_OR_GREATER
                Logger.Error($"Account DAO operation failed ({e.GetType().Name}).");
#else
                await LoggerService.LogServer.Logger.LogAsync($"Message: {e.Message} | Source: {e.Source} | Data: {e.Data}", LogType.ERROR)
                    .ConfigureAwait(false);
#endif
            }
            finally
            {
                stopwatch.Stop();
                LogPipelineMonitor.RecordGeneralLogWrite(1, stopwatch.ElapsedTicks, success);
            }
        }

        private static AccountDTO insert(AccountDTO account, NosGmContext context)
        {
            var entity = new Account();
            AccountMapper.ToAccount(account, entity);
            context.Account.Add(entity);
            context.SaveChanges();
            AccountMapper.ToAccountDTO(entity, account);
            return account;
        }

        private static AccountDTO update(Account entity, AccountDTO account, NosGmContext context)
        {
            if (entity != null)
            {
                AccountMapper.ToAccount(account, entity);
                context.Entry(entity).State = EntityState.Modified;
                context.SaveChanges();
            }

            if (AccountMapper.ToAccountDTO(entity, account))
            {
                return account;
            }

            return null;
        }

        #endregion
    }
}