using NosGm.Core;
#if NET11_0_OR_GREATER
using NosGm.DAL.EF;
#else
using NosGm.DAL.EF.Helpers;
#endif
using NosGm.DAL.Interface;
using NosGm.Domain;
using System;
#if NET11_0_OR_GREATER
using Microsoft.Data.SqlClient;
#else
using System.Data.SqlClient;
#endif
using System.Linq;
using System.Threading;

namespace NosGm.DAL.DAO
{
    public class AccountDailyActionDAO : IAccountDailyActionDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;
        private readonly object _retentionGate = new object();
        private bool _retentionChecked;

        public AccountDailyActionDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }
        private NosGmContext CreateContext() => _createContext();
#else
        private static int _retentionChecked;
        private static NosGm.DAL.EF.NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        public bool IsAvailable()
        {
            try
            {
                using (var context = CreateContext())
                {
                    return context.Database.SqlQuery<int>(
                        "SELECT CASE WHEN OBJECT_ID(N'dbo.AccountDailyAction', N'U') IS NULL THEN 0 ELSE 1 END")
                        .Single() == 1;
                }
            }
            catch (Exception exception)
            {
#if NET11_0_OR_GREATER
                Logger.Error("Unable to check AccountDailyAction availability. " + exception.GetType().Name);
#else
                Logger.Error("Unable to check AccountDailyAction availability.", exception);
#endif
                return false;
            }
        }

        public DailyActionClaimResult TryClaim(long accountId, long? characterId, string actionKey,
            DateTime actionDate)
        {
            DailyActionClaimResult result;
            if (accountId <= 0 || string.IsNullOrWhiteSpace(actionKey) || actionKey.Length > 64)
            {
                result = DailyActionClaimResult.Error;
                LogPipelineMonitor.RecordDailyAction(result);
                return result;
            }

            EnsureRetentionCleanup();

            try
            {
                using (var context = CreateContext())
                {
                    int affected = context.Database.ExecuteSqlCommand(
                        @"INSERT INTO dbo.AccountDailyAction
                          (AccountId, ActionKey, ActionDate, CharacterId, CompletedAtUtc)
                          VALUES (@p0, @p1, @p2, @p3, @p4)",
                        accountId,
                        actionKey.Trim(),
                        actionDate.Date,
                        (object)characterId ?? DBNull.Value,
                        DateTime.UtcNow);

                    result = affected == 1
                        ? DailyActionClaimResult.Claimed
                        : DailyActionClaimResult.Error;
                }
            }
            catch (SqlException exception) when (exception.Number == 2601 || exception.Number == 2627)
            {
                result = DailyActionClaimResult.AlreadyClaimed;
            }
            catch (SqlException exception) when (exception.Number == 208)
            {
#if NET11_0_OR_GREATER
                Logger.Error("AccountDailyAction is unavailable. Apply Database/Migrations/20260724_AccountDailyAction.sql.");
#else
                Logger.Error(
                    "AccountDailyAction is unavailable. Apply Database/Migrations/20260724_AccountDailyAction.sql.",
                    exception);
#endif
                result = DailyActionClaimResult.StorageUnavailable;
            }
            catch (Exception exception)
            {
                #if NET11_0_OR_GREATER
                Logger.Error("Unable to claim account daily action. " + exception.GetType().Name);
#else
                Logger.Error("Unable to claim account daily action.", exception);
#endif
                result = DailyActionClaimResult.Error;
            }

            LogPipelineMonitor.RecordDailyAction(result);
            return result;
        }

        public bool ReleaseClaim(long accountId, string actionKey, DateTime actionDate)
        {
            if (accountId <= 0 || string.IsNullOrWhiteSpace(actionKey))
            {
                return false;
            }

            try
            {
                using (var context = CreateContext())
                {
                    return context.Database.ExecuteSqlCommand(
                        @"DELETE FROM dbo.AccountDailyAction
                          WHERE AccountId = @p0 AND ActionKey = @p1 AND ActionDate = @p2",
                        accountId,
                        actionKey.Trim(),
                        actionDate.Date) == 1;
                }
            }
            catch (Exception exception)
            {
                #if NET11_0_OR_GREATER
                Logger.Error("Unable to release account daily action claim. " + exception.GetType().Name);
#else
                Logger.Error("Unable to release account daily action claim.", exception);
#endif
                return false;
            }
        }

#if NET11_0_OR_GREATER
        private void EnsureRetentionCleanup()
        {
            lock (_retentionGate)
            {
                if (_retentionChecked) return;
                try
                {
                    using var context = CreateContext();
                    context.Database.ExecuteSqlCommand(
                        @"DELETE FROM dbo.AccountDailyAction
                          WHERE ActionDate < DATEADD(DAY, -31, CONVERT(DATE, GETDATE()))");
                    _retentionChecked = true;
                }
                catch (SqlException exception) when (exception.Number == 208)
                {
                    // Missing schema is reported by TryClaim; retry cleanup after migration.
                }
                catch (Exception)
                {
                    Logger.Error("Unable to purge expired AccountDailyAction rows.");
                }
            }
        }
#else
        private static void EnsureRetentionCleanup()
        {
            if (Interlocked.CompareExchange(ref _retentionChecked, 1, 0) != 0)
            {
                return;
            }

            try
            {
                using (var context = CreateContext())
                {
                    context.Database.ExecuteSqlCommand(
                        @"DELETE FROM dbo.AccountDailyAction
                          WHERE ActionDate < DATEADD(DAY, -31, CONVERT(DATE, GETDATE()))");
                }
            }
            catch (SqlException exception) when (exception.Number == 208)
            {
                // TryClaim reports the missing migration with the appropriate result.
            }
            catch (Exception exception)
            {
                Logger.Error("Unable to purge expired AccountDailyAction rows.", exception);
            }
        }
#endif
    }
}
