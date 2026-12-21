#if NET11_0_OR_GREATER
using System;
using System.IO;
using System.Linq;
using NosGm.DAL;
using NosGm.DAL.DAO;
using NosGm.Data;
using NosGm.Domain;

internal static partial class TradeSqlIntegration
{
    private static readonly DateTime StaffFixtureTime = new DateTime(2026, 5, 2, 12, 0, 0);
    private static Guid StaffCaseCorrelation => Id(3410);
    private static Guid StaffSanctionOp => Id(3411);
    private static Guid StaffRevokeOp => Id(3412);
    private static Guid StaffTraceOp => Id(3413);
    private static Guid StaffAuditCorrelation => Id(3414);

    private static GmCaseDTO StaffCase(Guid correlation) => new GmCaseDTO
    {
        CorrelationId = correlation, CreatedAtUtc = StaffFixtureTime,
        Status = GmCaseStatus.Open, Priority = GmCasePriority.Normal,
        SubjectType = GmCaseSubjectType.Character,
        SubjectAccountId = MarketCharacter(MarketSeller).AccountId,
        SubjectCharacterId = MarketCharacter(MarketSeller).CharacterId,
        SubjectName = MarketSeller, Title = "Synthetic moderation case",
        CreatedByAccountId = MarketCharacter(MarketBuyer).AccountId,
        CreatedByCharacterId = MarketCharacter(MarketBuyer).CharacterId,
        CreatedByName = MarketBuyer
    };

    private static GmCaseNoteDTO StaffNote(GmCaseNoteType type, int minute) => new GmCaseNoteDTO
    {
        NoteType = type, OccurredAtUtc = StaffFixtureTime.AddMinutes(minute),
        AuthorAccountId = MarketCharacter(MarketBuyer).AccountId,
        AuthorCharacterId = MarketCharacter(MarketBuyer).CharacterId,
        AuthorName = MarketBuyer, Text = "Synthetic case audit note"
    };

    private static GmSanctionRequestDTO StaffSanction(long caseId, bool revoke = false) => new GmSanctionRequestDTO
    {
        OperationId = revoke ? StaffRevokeOp : StaffSanctionOp, CaseId = caseId,
        ActionType = revoke ? GmSanctionActionType.Unmute : GmSanctionActionType.Mute,
        SubjectAccountId = MarketCharacter(MarketSeller).AccountId,
        SubjectCharacterId = MarketCharacter(MarketSeller).CharacterId,
        SubjectName = MarketSeller, ActorAccountId = MarketCharacter(MarketBuyer).AccountId,
        ActorCharacterId = MarketCharacter(MarketBuyer).CharacterId, ActorName = MarketBuyer,
        OccurredAtUtc = StaffFixtureTime.AddMinutes(revoke ? 6 : 3),
        PenaltyStart = StaffFixtureTime.AddMinutes(revoke ? 6 : 3),
        PenaltyEnd = revoke ? null : StaffFixtureTime.AddHours(1),
        DurationValue = revoke ? 0 : 57, Reason = "Synthetic SQL sanction"
    };

    private static ItemTraceDTO StaffTrace() => new ItemTraceDTO
    {
        OperationId = StaffTraceOp, Sequence = 0, OccurredAtUtc = StaffFixtureTime,
        Action = ItemTraceAction.Transferred, Source = ItemTraceSource.Bazaar,
        ItemInstanceId = MarketSource, EquipmentSerialId = Id(3391), ItemVNum = MarketFixtureVnum,
        AmountBefore = 10, AmountAfter = 6,
        OwnerCharacterIdBefore = MarketCharacter(MarketSeller).CharacterId,
        OwnerCharacterIdAfter = MarketCharacter(MarketSeller).CharacterId,
        InventoryTypeBefore = InventoryType.Bazaar, InventoryTypeAfter = InventoryType.Main,
        SlotBefore = 0, SlotAfter = 0,
        ActorAccountId = MarketCharacter(MarketBuyer).AccountId,
        ActorCharacterId = MarketCharacter(MarketBuyer).CharacterId,
        ActorName = MarketBuyer, Reason = "Synthetic trace", Metadata = "fixture", IsSuspicious = true
    };

    private static GmCommandAuditDTO StaffAudit() => new GmCommandAuditDTO
    {
        CorrelationId = StaffAuditCorrelation, OccurredAtUtc = StaffFixtureTime,
        AccountId = MarketCharacter(MarketBuyer).AccountId,
        CharacterId = MarketCharacter(MarketBuyer).CharacterId, CharacterName = MarketBuyer,
        Authority = AuthorityType.GM, RequiredAuthority = AuthorityType.ADMIN,
        CommandHeader = "$gmaudit", CommandText = "synthetic redacted command",
        Outcome = GmCommandAuditOutcome.Denied, ChannelId = 1
    };

    private static void CheckStaffUnavailable(StaffDaoScope scope, long accountId)
    {
        Check(!scope.Cases.IsAvailable() && !scope.Sanctions.IsAvailable() &&
            !scope.CommandAudit.IsAvailable() && !scope.Permissions.IsAvailable(), "staff schema unavailable");
        bool unavailable = false;
        try { scope.Permissions.LoadByAccountId(accountId); }
        catch (InvalidOperationException) { unavailable = true; }
        Check(unavailable, "missing permission store distinguished from absent profile");
    }

    private static void RunFoundation14StaffScenarios()
    {
        using var runtime = new RuntimePersistenceScope(CreateSecondaryDefinitionContext);
        using var staff = new StaffDaoScope(CreateSecondaryDefinitionContext);
        using var primary = new StaffDaoScope(CreateContext);
        var seller = MarketCharacter(MarketSeller);
        var buyer = MarketCharacter(MarketBuyer);
        CheckStaffUnavailable(staff, buyer.AccountId);
        CheckStaffUnavailable(primary, buyer.AccountId);
        Check(staff.ItemTrace.InsertIfMissing(StaffTrace()) == null, "missing ledger rejects trace");
        Check(!staff.Sanctions.Execute(StaffSanction(1)).Success, "missing sanction schema fails closed");
        var missingCase = StaffCase(Id(3415));
        Check(staff.Cases.Create(missingCase, StaffNote(GmCaseNoteType.Opened, 0)) == null, "missing case schema");
        Equal(0L, missingCase.CaseId, "missing case ID unpublished");

        foreach (var migration in new[] { "GmCase", "GmSanctionAction", "ItemTrace",
            "ItemTraceInventoryTypeWidth", "GmCommandAudit", "StaffPermissionProfile" })
        {
            string sql = File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, migration + ".sql"));
            MarketSql(sql);
            MarketSql(sql);
        }
        Check(staff.Cases.IsAvailable() && staff.Sanctions.IsAvailable() &&
            staff.CommandAudit.IsAvailable() && staff.Permissions.IsAvailable(), "all staff schemas present");
        CheckStaffUnavailable(primary, buyer.AccountId);
        Check(staff.Permissions.LoadByAccountId(buyer.AccountId) == null, "available store with no profile");

        var invalidCase = StaffCase(Id(3416));
        var invalidNote = StaffNote((GmCaseNoteType)255, 0);
        Check(staff.Cases.Create(invalidCase, invalidNote) == null, "SQL check rejects initial note");
        Equal(0L, invalidCase.CaseId, "case rolled back without publishing ID");
        Equal(0L, invalidNote.NoteId, "initial note identity not published");
        Check(!staff.Cases.LoadRecent().Any(), "failed case transaction did not persist");

        var initial = StaffNote(GmCaseNoteType.Opened, 0);
        var created = staff.Cases.Create(StaffCase(StaffCaseCorrelation), initial);
        Check(created != null && created.CaseId > 0 && initial.NoteId > 0 && created.NoteCount == 1, "case with atomic initial note");
        long caseId = created.CaseId;
        var assign = staff.Cases.Assign(caseId, buyer.AccountId, buyer.CharacterId, MarketBuyer, StaffNote(GmCaseNoteType.Assignment, 1));
        Check(assign != null && assign.AssignedAccountId == buyer.AccountId, "assigned case");
        var priority = staff.Cases.UpdatePriority(caseId, GmCasePriority.High, StaffNote(GmCaseNoteType.PriorityChange, 2));
        Check(priority != null && priority.Priority == GmCasePriority.High, "case priority");
        var badStatusNote = StaffNote((GmCaseNoteType)255, 3);
        Check(staff.Cases.UpdateStatus(caseId, GmCaseStatus.Dismissed, badStatusNote) == null, "status and note rollback");
        Equal(0L, badStatusNote.NoteId, "failed status note unpublished");
        Equal(GmCaseStatus.Open, staff.Cases.LoadById(caseId).Status, "status rollback");
        Equal(1, staff.Cases.LoadByAssignedAccount(buyer.AccountId).Count(), "assigned active case filter");
        Equal(1, staff.Cases.LoadBySubject(seller.AccountId, seller.CharacterId).Count(), "subject filter");
        Pass("Foundation 14 real GM case identity, audit notes, ownership filters and SQL rollback");

        var wrong = StaffSanction(caseId);
        wrong.SubjectAccountId = buyer.AccountId;
        var wrongResult = staff.Sanctions.Execute(wrong);
        Check(!wrongResult.Success && wrongResult.Error == "The case subject does not match the target account.",
            "mismatched sanction target: " + wrongResult.Error);
        var invalidAction = StaffSanction(caseId);
        invalidAction.ActionType = (GmSanctionActionType)255;
        Check(!staff.Sanctions.Execute(invalidAction).Success, "invalid action never defaults to warning");

        // Fail specifically at the audit note, after penalty and action writes.
        // A distinctive test-only SQL code prevents an earlier failure passing as a rollback test.
        MarketSql("CREATE TRIGGER dbo.TR_TestKitFoundation14Note ON dbo.GmCaseNote AFTER INSERT AS " +
            "BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM inserted WHERE NoteType = 7) " +
            "THROW 51014, 'Synthetic TestKit note collision', 1; END;");
        try
        {
            var failure = runtime.Sanctions.Execute(StaffSanction(caseId));
            Check(!failure.Success && (failure.Error ?? string.Empty).Contains("SQL 51014"),
                "sanction note trigger must be reached: " + (failure.Error ?? "no error"));
        }
        finally { MarketSql("DROP TRIGGER dbo.TR_TestKitFoundation14Note;"); }
        using (var ctx = CreateSecondaryDefinitionContext())
            Check(!ctx.PenaltyLog.Any(x => x.AccountId == seller.AccountId), "failed sanction did not leave penalty");
        Check(!staff.Sanctions.LoadByCase(caseId).Any(), "failed sanction did not leave ledger");
        Equal(GmCaseStatus.Open, staff.Cases.LoadById(caseId).Status, "failed sanction did not touch case");

        var applied = Race(() => runtime.Sanctions.Execute(StaffSanction(caseId)),
            () => runtime.Sanctions.Execute(StaffSanction(caseId)));
        Check(applied.All(x => x.Success && x.Action != null) && applied.Count(x => !x.AlreadyCompleted) == 1 &&
            applied.Select(x => x.Action.ActionId).Distinct().Count() == 1,
            "one durable concurrent sanction: " + string.Join(" | ", applied.Select(x =>
                $"success={x.Success}, replay={x.AlreadyCompleted}, error={x.Error ?? "none"}")));
        using (var ctx = CreateSecondaryDefinitionContext())
        {
            Equal(1, ctx.PenaltyLog.Count(x => x.AccountId == seller.AccountId), "one persisted concurrent penalty");
            Equal(PenaltyType.Muted, ctx.PenaltyLog.Single(x => x.AccountId == seller.AccountId).Penalty,
                "zero-valued muted penalty persisted before reversal");
        }
        Equal(1, staff.Sanctions.LoadByCase(caseId).Count(), "one persisted concurrent sanction action");
        Equal(GmCaseStatus.Investigating, staff.Cases.LoadById(caseId).Status, "sanction case progression");
        var conflict = StaffSanction(caseId);
        conflict.Reason = "Conflicting request";
        Check(!staff.Sanctions.Execute(conflict).Success, "sanction replay payload mismatch rejected");
        var conflictingActor = StaffSanction(caseId);
        conflictingActor.ActorAccountId = seller.AccountId;
        Check(!staff.Sanctions.Execute(conflictingActor).Success, "sanction replay actor mismatch rejected");
        var active = StaffSanction(caseId);
        active.OperationId = Id(3417);
        var activeResult = staff.Sanctions.Execute(active);
        Check(!activeResult.Success && activeResult.Error == "An active sanction of the same family already exists for this account.",
            "duplicate active sanction rejected: " + activeResult.Error);
        Check(staff.Cases.UpdateStatus(caseId, GmCaseStatus.Resolved, StaffNote(GmCaseNoteType.StatusChange, 5)) != null,
            "close case");
        var closedResult = staff.Sanctions.Execute(active);
        Check(!closedResult.Success && closedResult.Error == "The case must be open, investigating or waiting before applying a sanction.",
            "closed case cannot apply sanction: " + closedResult.Error);
        var reversed = Race(() => runtime.Sanctions.Execute(StaffSanction(caseId, true)),
            () => runtime.Sanctions.Execute(StaffSanction(caseId, true)));
        Check(reversed.All(x => x.Success && x.Action != null && x.Action.AffectedPenaltyCount == 1) &&
            reversed.Count(x => !x.AlreadyCompleted) == 1 &&
            reversed.Select(x => x.Action.ActionId).Distinct().Count() == 1,
            "one concurrent reversal on resolved case: " + string.Join(" | ", reversed.Select(x =>
                $"success={x.Success}, replay={x.AlreadyCompleted}, error={x.Error ?? "none"}")));
        Check(staff.Sanctions.Execute(StaffSanction(caseId, true)).AlreadyCompleted, "reversal replay");
        var mismatchedReversal = StaffSanction(caseId, true);
        mismatchedReversal.ActionType = GmSanctionActionType.Unban;
        Check(!staff.Sanctions.Execute(mismatchedReversal).Success, "reversal action mismatch");
        Pass("Foundation 14 actual sanction transaction, rollback, concurrent replay, target validation and reversal");

        var traces = Race(() => staff.ItemTrace.InsertIfMissing(StaffTrace()), () => staff.ItemTrace.InsertIfMissing(StaffTrace()));
        Check(traces.All(x => x != null) && traces.Select(x => x.Id).Distinct().Count() == 1, "one immutable trace row");
        var altered = StaffTrace();
        altered.AmountAfter = 7;
        Check(staff.ItemTrace.InsertIfMissing(altered) == null, "trace conflicting quantity rejected");
        var wrongSerial = StaffTrace();
        wrongSerial.EquipmentSerialId = Id(3490);
        Check(staff.ItemTrace.InsertIfMissing(wrongSerial) == null, "trace conflicting serial rejected");
        var unrelated = StaffTrace();
        unrelated.Id = traces[0].Id;
        unrelated.OperationId = Id(3418);
        Check(staff.ItemTrace.InsertIfMissing(unrelated) == null, "unrelated SQL primary key conflict rejected");
        Check(!staff.ItemTrace.LoadByOperationId(unrelated.OperationId).Any(), "no unrelated trace");
        var invalidAudit = StaffAudit();
        Check(staff.CommandAudit.Insert(invalidAudit) != null && invalidAudit.AuditId > 0, "command audit append");
        var duplicateAudit = StaffAudit();
        Check(staff.CommandAudit.Insert(duplicateAudit) == null && duplicateAudit.AuditId == 0, "duplicate audit identity not published");
        Pass("Foundation 14 item trace immutable replay/mismatch, real unique failure and command audit append");

        long mask = (long)(StaffPermission.Investigation | StaffPermission.Moderation);
        var profile = staff.Permissions.Save(buyer.AccountId, mask, true, buyer.AccountId, buyer.CharacterId, "Synthetic scope");
        Check(profile != null && profile.IsEnabled && profile.PermissionMask == mask, "scoped profile insert");
        Check(staff.Permissions.Save(buyer.AccountId, (long)StaffPermission.All + 1, true,
            buyer.AccountId, buyer.CharacterId, "Invalid mask") == null, "unknown permission bit rejected");
        Equal(mask, staff.Permissions.LoadByAccountId(buyer.AccountId).PermissionMask, "invalid mask did not mutate");
        var disabled = staff.Permissions.Save(buyer.AccountId, mask, false, buyer.AccountId, buyer.CharacterId, "Synthetic disabled scope");
        Check(disabled != null && !disabled.IsEnabled && disabled.PermissionMask == mask, "disabled profile preserved");
        VerifyFoundation14StaffScenarios();
        VerifyFoundation13BazaarScenarios();
        var disposed = new StaffDaoScope(CreateSecondaryDefinitionContext);
        disposed.Dispose();
        disposed.Dispose();
        Check(!disposed.Cases.IsAvailable(), "disposed scope cannot acquire context");
        Pass("Foundation 14 permission mask, missing storage versus missing profile, catalog isolation and unchanged economy");
    }

    private static void VerifyFoundation14StaffScenarios()
    {
        using var staff = new StaffDaoScope(CreateSecondaryDefinitionContext);
        using var primary = new StaffDaoScope(CreateContext);
        var seller = MarketCharacter(MarketSeller);
        var buyer = MarketCharacter(MarketBuyer);
        var current = staff.Cases.LoadRecent().Single();
        Equal(StaffCaseCorrelation, current.CorrelationId, "durable case correlation");
        Equal(GmCaseStatus.Resolved, current.Status, "durable case status");
        Equal(GmCasePriority.High, current.Priority, "durable case priority");
        Equal(6, current.NoteCount, "durable case notes exactly once");
        Check(current.ClosedAtUtc.HasValue && current.AssignedAccountId == buyer.AccountId, "case assignment and close date");
        var notes = staff.Cases.LoadNotes(current.CaseId).ToArray();
        Equal(1, notes.Count(x => x.NoteType == GmCaseNoteType.SanctionApplied), "one applied note");
        Equal(1, notes.Count(x => x.NoteType == GmCaseNoteType.SanctionReversed), "one reversed note");
        var actions = staff.Sanctions.LoadByCase(current.CaseId).ToArray();
        Equal(2, actions.Length, "two durable sanction actions");
        Check(actions.Select(x => x.OperationId).ToHashSet().SetEquals(new[] { StaffSanctionOp, StaffRevokeOp }), "ledger identities");
        using (var ctx = CreateSecondaryDefinitionContext())
        {
            var penalty = ctx.PenaltyLog.Single(x => x.AccountId == seller.AccountId);
            Equal(PenaltyType.Muted, penalty.Penalty, "original penalty type");
            Equal(StaffFixtureTime.AddMinutes(6), penalty.DateEnd, "durable revocation timestamp");
            Check(actions.All(x => x.PenaltyLogId == penalty.PenaltyLogId), "linked penalty identity");
        }
        Check(staff.Sanctions.Execute(StaffSanction(current.CaseId)).AlreadyCompleted, "old applied sanction replay after reversal");
        Check(staff.Sanctions.Execute(StaffSanction(current.CaseId, true)).AlreadyCompleted, "old reversal replay after restart");
        var trace = staff.ItemTrace.LoadByOperationId(StaffTraceOp).Single();
        Equal((InventoryType?)InventoryType.Bazaar, trace.InventoryTypeBefore, "trace inventory width");
        Equal((InventoryType?)InventoryType.Main, trace.InventoryTypeAfter, "trace inventory destination");
        Equal((int?)6, trace.AmountAfter, "unchanged trace quantity");
        Equal(1, staff.ItemTrace.LoadByItemInstanceId(MarketSource).Count(), "item trace lookup");
        Equal(1, staff.ItemTrace.LoadByEquipmentSerialId(Id(3391)).Count(), "serial trace lookup");
        Equal(1, staff.ItemTrace.LoadSuspicious().Count(), "suspicious trace lookup");
        var live = staff.ItemTrace.LoadCurrentItemsByEquipmentSerialId(Id(3391)).Single();
        Equal(MarketSource, live.ItemInstanceId, "live serial lookup");
        Equal(1, live.InstanceCount, "one live serial instance");
        Check(!staff.ItemTrace.LoadDuplicateEquipmentSerialItems().Any(x => x.EquipmentSerialId == Id(3391)), "no duplicated fixture serial");
        Equal(trace.Id, staff.ItemTrace.InsertIfMissing(StaffTrace()).Id, "trace durable replay");
        var audit = staff.CommandAudit.LoadByCommand("gmaudit").Single();
        Equal(StaffAuditCorrelation, audit.CorrelationId, "durable command audit");
        Equal(GmCommandAuditOutcome.Denied, audit.Outcome, "denied command remains denied");
        Equal(1, staff.CommandAudit.LoadByAccountId(buyer.AccountId).Count(), "audit account filter");
        Equal(1, staff.CommandAudit.LoadByCharacterId(buyer.CharacterId).Count(), "audit character filter");
        Equal(1, staff.CommandAudit.LoadByOutcome(GmCommandAuditOutcome.Denied).Count(), "audit outcome filter");
        var profile = staff.Permissions.LoadByAccountId(buyer.AccountId);
        Check(profile != null && !profile.IsEnabled && profile.Permissions == (StaffPermission.Investigation | StaffPermission.Moderation),
            "durable disabled permission profile");
        CheckStaffUnavailable(primary, buyer.AccountId);
    }
}
#endif
