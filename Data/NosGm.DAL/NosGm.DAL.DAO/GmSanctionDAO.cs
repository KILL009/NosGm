using NosGm.Core;
using NosGm.DAL.EF;
#if !NET11_0_OR_GREATER
using NosGm.DAL.EF.Helpers;
#endif
using NosGm.DAL.Interface;
using NosGm.Data;
using NosGm.Domain;
using System;
using System.Collections.Generic;
using System.Data;
#if NET11_0_OR_GREATER
using Microsoft.Data.SqlClient;
#else
using System.Data.SqlClient;
#endif
using System.Linq;
using System.Threading;

namespace NosGm.DAL.DAO
{
    public sealed class GmSanctionDAO : IGmSanctionDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public GmSanctionDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        private const int MaximumTake = 100;
#if NET11_0_OR_GREATER
        private int _failureLogged;
#else
        private static int _failureLogged;
#endif

        private const string ActionProjection = @"
SELECT ActionId, OperationId, CaseId, OccurredAtUtc, ActionType, PenaltyLogId,
       AffectedPenaltyCount, SubjectAccountId, SubjectCharacterId, SubjectName,
       DurationValue, PenaltyEnd, Reason, ActorAccountId, ActorCharacterId, ActorName
FROM dbo.GmSanctionAction ";

        public bool IsAvailable()
        {
            try
            {
                using (var context = CreateContext())
                {
                    return context.Database.SqlQuery<int>(@"
SELECT CASE WHEN OBJECT_ID(N'dbo.GmSanctionAction', N'U') IS NOT NULL
                  AND OBJECT_ID(N'dbo.GmCase', N'U') IS NOT NULL
                  AND OBJECT_ID(N'dbo.GmCaseNote', N'U') IS NOT NULL
            THEN 1 ELSE 0 END;").FirstOrDefault() == 1;
                }
            }
            catch
            {
                return false;
            }
        }

        public GmSanctionResultDTO Execute(GmSanctionRequestDTO request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
#if NET11_0_OR_GREATER
            if (!Enum.IsDefined(request.ActionType) || request.CaseId <= 0 ||
                request.SubjectAccountId <= 0 || request.ActorAccountId <= 0 ||
                request.DurationValue < 0 || string.IsNullOrWhiteSpace(request.Reason))
                return Failed("Invalid case-linked sanction request.");
#endif
            if (request.OperationId == Guid.Empty) request.OperationId = Guid.NewGuid();
            if (request.OccurredAtUtc == default(DateTime)) request.OccurredAtUtc = DateTime.UtcNow;
            if (request.PenaltyStart == default(DateTime)) request.PenaltyStart = DateTime.Now;

#if NET11_0_OR_GREATER
            // A deadlock victim was rolled back by SQL Server. Retry only that specific failure
            // in a new owned context, retaining the same operation ID and replay verification.
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    return request.ActionType.IsReversal() ? Revoke(request) : Apply(request);
                }
                catch (Exception exception)
                {
                    var sql = FindSqlError(exception);
                    if (attempt < 2 && sql != null && sql.Number == 1205)
                    {
                        Thread.Sleep(25 * (attempt + 1));
                        continue;
                    }
                    LogFailureOnce("Unable to persist a case-linked sanction. Apply the sanction migration.", exception);
                    // Return only an error category/number, never raw SQL messages, values or connection details.
                    return Failed(sql != null
                        ? $"Sanction persistence failed ({string.Join("; ", sql.Errors.Cast<SqlError>().Select(error => "SQL " + error.Number).Distinct())}). Inspect the server log."
                        : $"Sanction persistence failed ({exception.GetType().Name}). Inspect the server log.");
                }
            }
#else
            try
            {
                return request.ActionType.IsReversal()
                    ? Revoke(request)
                    : Apply(request);
            }
            catch (Exception exception)
            {
                LogFailureOnce("Unable to persist a case-linked sanction. Apply the sanction migration.", exception);
                return Failed("Sanction persistence failed. Inspect the server log.");
            }
#endif
        }

        public IEnumerable<GmSanctionActionDTO> LoadByCase(long caseId, int take = 20)
        {
            if (caseId <= 0) return Enumerable.Empty<GmSanctionActionDTO>();

            try
            {
                using (var context = CreateContext())
                {
                    return context.Database.SqlQuery<GmSanctionActionDTO>(ActionProjection + @"
WHERE CaseId = @CaseId
ORDER BY OccurredAtUtc DESC, ActionId DESC
OFFSET 0 ROWS FETCH NEXT @Take ROWS ONLY;",
                            new SqlParameter("@CaseId", caseId),
                            new SqlParameter("@Take", ClampTake(take)))
                        .ToList();
                }
            }
            catch (Exception exception)
            {
                LogFailureOnce("Unable to read GM sanction history.", exception);
                return Enumerable.Empty<GmSanctionActionDTO>();
            }
        }

        private GmSanctionResultDTO Apply(GmSanctionRequestDTO request)
        {
            using (var context = CreateContext())
            using (var transaction = context.Database.BeginTransaction(IsolationLevel.Serializable))
            {
#if NET11_0_OR_GREATER
                // Same transaction-owned lock protocol as the persisted bazaar. Every modern
                // sanction uses operation then account order, including reversals and replays.
                // Hold the locks until commit or disposal; no lock is shared across catalogs.
                if (!AcquireSanctionLocks(context, request))
                    return Failed("Sanction transaction lock was not granted.");
#endif
                GmSanctionActionDTO existing = LoadOperation(context, request.OperationId);
                if (existing != null)
                {
#if NET11_0_OR_GREATER
                    if (!MatchesCommittedAction(existing, request))
                        return Failed("Operation ID already belongs to another sanction request.");
#endif
                    transaction.Commit();
                    return new GmSanctionResultDTO
                    {
                        Success = true,
                        AlreadyCompleted = true,
                        Action = existing
                    };
                }

                CaseSubjectRow caseFile = LoadAndLockCase(context, request.CaseId);
                string caseError = ValidateCase(caseFile, request);
                if (caseError != null) return Failed(caseError);

                PenaltyType penaltyType = request.ActionType.ToPenaltyType();
                if (request.ActionType != GmSanctionActionType.Warning &&
                    HasActivePenalty(context, request.SubjectAccountId, request.ActionType, request.PenaltyStart))
                {
                    return Failed("An active sanction of the same family already exists for this account.");
                }

                DateTime penaltyEnd = request.ActionType == GmSanctionActionType.Warning
                    ? request.PenaltyStart
                    : request.PenaltyEnd.GetValueOrDefault();
                if (request.ActionType != GmSanctionActionType.Warning && penaltyEnd <= request.PenaltyStart)
                    return Failed("The sanction end time must be after its start time.");

                const string insertPenaltySql = @"
INSERT INTO dbo.PenaltyLog
(AccountId, AdminName, DateEnd, DateStart, IP, Penalty, Reason)
VALUES
(@AccountId, @AdminName, @DateEnd, @DateStart, @IP, @Penalty, @Reason);
SELECT CAST(SCOPE_IDENTITY() AS int);";

                string reason = Limit(request.Reason, 255);
                int penaltyLogId = context.Database.SqlQuery<int>(insertPenaltySql,
                    new SqlParameter("@AccountId", request.SubjectAccountId),
                    new SqlParameter("@AdminName", Limit(request.ActorName, 64) ?? "SYSTEM"),
                    new SqlParameter("@DateEnd", penaltyEnd),
                    new SqlParameter("@DateStart", request.PenaltyStart),
                    Parameter("@IP", Limit(request.IpAddress, 64)),
                    new SqlParameter("@Penalty", SqlDbType.TinyInt) { Value = (byte)penaltyType },
                    new SqlParameter("@Reason", reason)).Single();

                var action = NewAction(request, penaltyLogId, 1, penaltyEnd);
                action.ActionId = InsertAction(context, action);
                AppendCaseNote(context, action, request, false);
                TouchCase(context, request.CaseId, request.OccurredAtUtc);
                transaction.Commit();

                return new GmSanctionResultDTO
                {
                    Success = true,
                    Action = action,
                    Penalty = new PenaltyLogDTO
                    {
                        PenaltyLogId = penaltyLogId,
                        AccountId = request.SubjectAccountId,
                        AdminName = Limit(request.ActorName, 64),
                        DateStart = request.PenaltyStart,
                        DateEnd = penaltyEnd,
                        IP = Limit(request.IpAddress, 64),
                        Penalty = penaltyType,
                        Reason = reason
                    }
                };
            }
        }

        private GmSanctionResultDTO Revoke(GmSanctionRequestDTO request)
        {
            using (var context = CreateContext())
            using (var transaction = context.Database.BeginTransaction(IsolationLevel.Serializable))
            {
#if NET11_0_OR_GREATER
                // Same transaction-owned lock protocol as the persisted bazaar. Every modern
                // sanction uses operation then account order, including reversals and replays.
                // Hold the locks until commit or disposal; no lock is shared across catalogs.
                if (!AcquireSanctionLocks(context, request))
                    return Failed("Sanction transaction lock was not granted.");
#endif
                GmSanctionActionDTO existing = LoadOperation(context, request.OperationId);
                if (existing != null)
                {
#if NET11_0_OR_GREATER
                    if (!MatchesCommittedAction(existing, request))
                        return Failed("Operation ID already belongs to another sanction request.");
#endif
                    transaction.Commit();
                    return new GmSanctionResultDTO
                    {
                        Success = true,
                        AlreadyCompleted = true,
                        Action = existing
                    };
                }

                CaseSubjectRow caseFile = LoadAndLockCase(context, request.CaseId);
                string caseError = ValidateCase(caseFile, request, allowClosed: true);
                if (caseError != null) return Failed(caseError);

                string activePredicate = request.ActionType == GmSanctionActionType.Unmute
                    ? "Penalty = @Muted"
                    : "Penalty IN (@Banned, @IpBanned)";

                string selectSql = $@"
SELECT PenaltyLogId
FROM dbo.PenaltyLog WITH (UPDLOCK, HOLDLOCK)
WHERE AccountId = @AccountId
  AND DateEnd > @Now
  AND {activePredicate};";

                var activeParameters = new[]
                {
                    new SqlParameter("@AccountId", request.SubjectAccountId),
                    new SqlParameter("@Now", request.PenaltyStart),
                    new SqlParameter("@Muted", SqlDbType.TinyInt) { Value = (byte)PenaltyType.Muted },
                    new SqlParameter("@Banned", SqlDbType.TinyInt) { Value = (byte)PenaltyType.Banned },
                    new SqlParameter("@IpBanned", SqlDbType.TinyInt) { Value = (byte)PenaltyType.IPBanned }
                };

                List<int> activeIds = context.Database.SqlQuery<int>(selectSql, activeParameters).ToList();
                if (activeIds.Count == 0) return Failed("No active sanction of that type exists for this account.");

                string updateSql = $@"
UPDATE dbo.PenaltyLog
SET DateEnd = @Now
WHERE AccountId = @AccountId
  AND DateEnd > @Now
  AND {activePredicate};";
                context.Database.ExecuteSqlCommand(updateSql,
                    new SqlParameter("@AccountId", request.SubjectAccountId),
                    new SqlParameter("@Now", request.PenaltyStart),
                    new SqlParameter("@Muted", SqlDbType.TinyInt) { Value = (byte)PenaltyType.Muted },
                    new SqlParameter("@Banned", SqlDbType.TinyInt) { Value = (byte)PenaltyType.Banned },
                    new SqlParameter("@IpBanned", SqlDbType.TinyInt) { Value = (byte)PenaltyType.IPBanned });

                var action = NewAction(request, activeIds[0], activeIds.Count, request.PenaltyStart);
                action.ActionId = InsertAction(context, action);
                AppendCaseNote(context, action, request, true);
                TouchCase(context, request.CaseId, request.OccurredAtUtc);
                transaction.Commit();

                return new GmSanctionResultDTO
                {
                    Success = true,
                    Action = action
                };
            }
        }

        private static bool HasActivePenalty(
            System.Data.Entity.DbContext context,
            long accountId,
            GmSanctionActionType actionType,
            DateTime now)
        {
            string predicate = actionType == GmSanctionActionType.Mute
                ? "Penalty = @Muted"
                : "Penalty IN (@Banned, @IpBanned)";
            string sql = $@"
SELECT COUNT(1)
FROM dbo.PenaltyLog WITH (UPDLOCK, HOLDLOCK)
WHERE AccountId = @AccountId
  AND DateEnd > @Now
  AND {predicate};";

            return context.Database.SqlQuery<int>(sql,
                new SqlParameter("@AccountId", accountId),
                new SqlParameter("@Now", now),
                new SqlParameter("@Muted", SqlDbType.TinyInt) { Value = (byte)PenaltyType.Muted },
                new SqlParameter("@Banned", SqlDbType.TinyInt) { Value = (byte)PenaltyType.Banned },
                new SqlParameter("@IpBanned", SqlDbType.TinyInt) { Value = (byte)PenaltyType.IPBanned }).Single() > 0;
        }

        private static CaseSubjectRow LoadAndLockCase(System.Data.Entity.DbContext context, long caseId) =>
            context.Database.SqlQuery<CaseSubjectRow>(@"
SELECT CaseId, SubjectAccountId, SubjectCharacterId, Status
FROM dbo.GmCase WITH (UPDLOCK, HOLDLOCK)
WHERE CaseId = @CaseId;", new SqlParameter("@CaseId", caseId)).FirstOrDefault();

        private static string ValidateCase(CaseSubjectRow caseFile, GmSanctionRequestDTO request, bool allowClosed = false)
        {
            if (caseFile == null) return "The GM case does not exist.";
            if (caseFile.SubjectAccountId != request.SubjectAccountId)
                return "The case subject does not match the target account.";
            if (caseFile.SubjectCharacterId.HasValue && request.SubjectCharacterId.HasValue &&
                caseFile.SubjectCharacterId.Value != request.SubjectCharacterId.Value)
                return "The case subject does not match the target character.";
            if (!allowClosed && caseFile.Status != (byte)GmCaseStatus.Open &&
                caseFile.Status != (byte)GmCaseStatus.Investigating &&
                caseFile.Status != (byte)GmCaseStatus.Waiting)
                return "The case must be open, investigating or waiting before applying a sanction.";
            if (caseFile.Status == (byte)GmCaseStatus.Dismissed)
                return "A dismissed case cannot be used for sanctions.";
            return null;
        }

        private static GmSanctionActionDTO LoadOperation(System.Data.Entity.DbContext context, Guid operationId) =>
            context.Database.SqlQuery<GmSanctionActionDTO>(ActionProjection + 
#if NET11_0_OR_GREATER
                "WITH (UPDLOCK, HOLDLOCK) " +
#endif
                "WHERE OperationId = @OperationId;", new SqlParameter("@OperationId", operationId)).FirstOrDefault();

#if NET11_0_OR_GREATER
        private static SqlException FindSqlError(Exception exception)
        {
            for (var current = exception; current != null; current = current.InnerException)
                if (current is SqlException sql) return sql;
            return null;
        }

        private static bool AcquireSanctionLocks(NosGmContext context, GmSanctionRequestDTO request)
        {
            return AcquireLock(context, "NosGM:GmSanction:Operation:" + request.OperationId.ToString("D")) >= 0 &&
                   AcquireLock(context, "NosGM:GmSanction:Account:" +
                       request.SubjectAccountId.ToString(System.Globalization.CultureInfo.InvariantCulture)) >= 0;
        }

        private static int AcquireLock(NosGmContext context, string resource)
        {
            const string sql = @"
DECLARE @Result int;
EXEC @Result = sys.sp_getapplock
    @Resource = @Resource,
    @LockMode = 'Exclusive',
    @LockOwner = 'Transaction',
    @LockTimeout = 10000;
SELECT @Result;";
            return context.Database.SqlQuery<int>(sql, new SqlParameter("@Resource", resource)).Single();
        }

        // The existing ledger does not retain every request field (e.g. original IP and start).
        // Compare all durable sanction semantics; never consider a different documented action a retry.
        private static bool MatchesCommittedAction(GmSanctionActionDTO existing, GmSanctionRequestDTO request)
        {
            DateTime? expectedEnd = request.ActionType.IsReversal() ||
                request.ActionType == GmSanctionActionType.Warning ? request.PenaltyStart : request.PenaltyEnd;
            return existing.CaseId == request.CaseId && existing.ActionType == request.ActionType &&
                existing.SubjectAccountId == request.SubjectAccountId &&
                existing.SubjectCharacterId == request.SubjectCharacterId &&
                existing.ActorAccountId == request.ActorAccountId &&
                existing.ActorCharacterId == request.ActorCharacterId &&
                existing.DurationValue == request.DurationValue &&
                existing.SubjectName == Limit(request.SubjectName, 64) &&
                existing.ActorName == Limit(request.ActorName, 64) &&
                existing.Reason == Limit(request.Reason, 255) &&
                existing.PenaltyEnd.HasValue && expectedEnd.HasValue &&
                Math.Abs((existing.PenaltyEnd.Value - expectedEnd.Value).Ticks) < TimeSpan.TicksPerMillisecond;
        }
#endif

        private static long InsertAction(System.Data.Entity.DbContext context, GmSanctionActionDTO action)
        {
            const string sql = @"
INSERT INTO dbo.GmSanctionAction
(OperationId, CaseId, OccurredAtUtc, ActionType, PenaltyLogId, AffectedPenaltyCount,
 SubjectAccountId, SubjectCharacterId, SubjectName, DurationValue, PenaltyEnd, Reason,
 ActorAccountId, ActorCharacterId, ActorName)
VALUES
(@OperationId, @CaseId, @OccurredAtUtc, @ActionType, @PenaltyLogId, @AffectedPenaltyCount,
 @SubjectAccountId, @SubjectCharacterId, @SubjectName, @DurationValue, @PenaltyEnd, @Reason,
 @ActorAccountId, @ActorCharacterId, @ActorName);
SELECT CAST(SCOPE_IDENTITY() AS bigint);";

            return context.Database.SqlQuery<long>(sql,
                new SqlParameter("@OperationId", action.OperationId),
                new SqlParameter("@CaseId", action.CaseId),
                new SqlParameter("@OccurredAtUtc", action.OccurredAtUtc),
                new SqlParameter("@ActionType", (byte)action.ActionType),
                Parameter("@PenaltyLogId", action.PenaltyLogId),
                new SqlParameter("@AffectedPenaltyCount", action.AffectedPenaltyCount),
                new SqlParameter("@SubjectAccountId", action.SubjectAccountId),
                Parameter("@SubjectCharacterId", action.SubjectCharacterId),
                Parameter("@SubjectName", Limit(action.SubjectName, 64)),
                new SqlParameter("@DurationValue", action.DurationValue),
#if NET11_0_OR_GREATER
                // SQL datetime2(3) ledger: avoid the implicit datetime provider's 3.33ms rounding.
                new SqlParameter("@PenaltyEnd", SqlDbType.DateTime2) { Scale = 3, Value = (object)action.PenaltyEnd ?? DBNull.Value },
#else
                Parameter("@PenaltyEnd", action.PenaltyEnd),
#endif
                new SqlParameter("@Reason", Limit(action.Reason, 255)),
                new SqlParameter("@ActorAccountId", action.ActorAccountId),
                Parameter("@ActorCharacterId", action.ActorCharacterId),
                Parameter("@ActorName", Limit(action.ActorName, 64))).Single();
        }

        private static void AppendCaseNote(
            System.Data.Entity.DbContext context,
            GmSanctionActionDTO action,
            GmSanctionRequestDTO request,
            bool reversal)
        {
            string duration = request.DurationValue > 0 ? $" duration={request.DurationValue}" : string.Empty;
            string text = $"Sanction {(reversal ? "reversed" : "applied")}: {request.ActionType}.{duration} " +
                          $"Target={Limit(request.SubjectName, 64) ?? request.SubjectAccountId.ToString()}. " +
                          $"Reason={Limit(request.Reason, 255)}";
            string reference = $"sanction:{action.ActionId}";
            string metadata = $"operation={action.OperationId};penaltyLog={action.PenaltyLogId};affected={action.AffectedPenaltyCount}";

            context.Database.ExecuteSqlCommand(@"
INSERT INTO dbo.GmCaseNote
(CaseId, OccurredAtUtc, NoteType, AuthorAccountId, AuthorCharacterId,
 AuthorName, [Text], [Reference], Metadata)
VALUES
(@CaseId, @OccurredAtUtc, @NoteType, @AuthorAccountId, @AuthorCharacterId,
 @AuthorName, @Text, @Reference, @Metadata);",
                new SqlParameter("@CaseId", request.CaseId),
                new SqlParameter("@OccurredAtUtc", request.OccurredAtUtc),
                new SqlParameter("@NoteType", (byte)(reversal ? GmCaseNoteType.SanctionReversed : GmCaseNoteType.SanctionApplied)),
                new SqlParameter("@AuthorAccountId", request.ActorAccountId),
                Parameter("@AuthorCharacterId", request.ActorCharacterId),
                Parameter("@AuthorName", Limit(request.ActorName, 64)),
                new SqlParameter("@Text", Limit(text, 2000)),
                new SqlParameter("@Reference", reference),
                new SqlParameter("@Metadata", Limit(metadata, 2000)));
        }

        private static void TouchCase(System.Data.Entity.DbContext context, long caseId, DateTime occurredAtUtc) =>
            context.Database.ExecuteSqlCommand(@"
UPDATE dbo.GmCase
SET UpdatedAtUtc = @OccurredAtUtc,
    Status = CASE WHEN Status = 1 THEN 2 ELSE Status END
WHERE CaseId = @CaseId;",
                new SqlParameter("@OccurredAtUtc", occurredAtUtc),
                new SqlParameter("@CaseId", caseId));

        private static GmSanctionActionDTO NewAction(
            GmSanctionRequestDTO request,
            int? penaltyLogId,
            int affectedPenaltyCount,
            DateTime? penaltyEnd) => new GmSanctionActionDTO
        {
            OperationId = request.OperationId,
            CaseId = request.CaseId,
            OccurredAtUtc = request.OccurredAtUtc,
            ActionType = request.ActionType,
            PenaltyLogId = penaltyLogId,
            AffectedPenaltyCount = affectedPenaltyCount,
            SubjectAccountId = request.SubjectAccountId,
            SubjectCharacterId = request.SubjectCharacterId,
            SubjectName = Limit(request.SubjectName, 64),
            DurationValue = request.DurationValue,
            PenaltyEnd = penaltyEnd,
            Reason = Limit(request.Reason, 255),
            ActorAccountId = request.ActorAccountId,
            ActorCharacterId = request.ActorCharacterId,
            ActorName = Limit(request.ActorName, 64)
        };

        private static GmSanctionResultDTO Failed(string error) => new GmSanctionResultDTO
        {
            Success = false,
            Error = error
        };

        private static SqlParameter Parameter(string name, object value) =>
            new SqlParameter(name, value ?? DBNull.Value);

        private static int ClampTake(int take) => Math.Max(1, Math.Min(MaximumTake, take));

        private static string Limit(string value, int maximumLength)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            string trimmed = value.Trim();
            return trimmed.Length <= maximumLength ? trimmed : trimmed.Substring(0, maximumLength);
        }

        private void LogFailureOnce(string message, Exception exception)
        {
            if (Interlocked.Exchange(ref _failureLogged, 1) == 0)
                Logger.Error(message, exception);
        }

        private sealed class CaseSubjectRow
        {
            public CaseSubjectRow() { }
            public long CaseId { get; set; }
            public long SubjectAccountId { get; set; }
            public long? SubjectCharacterId { get; set; }
            public byte Status { get; set; }
        }
    }
}
