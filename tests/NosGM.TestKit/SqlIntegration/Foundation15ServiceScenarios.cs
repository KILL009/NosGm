#if NET11_0_OR_GREATER
using System;
using System.Linq;
using System.Reflection;
using NosGm.DAL;
using NosGm.Data;
using NosGm.Domain;

internal static partial class TradeSqlIntegration
{
    private const string ServiceAuditHeader = "$password";
    private const string ServiceAuditFixture = "fixture-only-command-content";

    private static void RunFoundation15ServiceScenarios()
    {
        var assembly = typeof(RuntimePersistenceScope).Assembly;
        Equal("NosGm.DAL", assembly.GetName().Name, "actual DAL service assembly");
        Check(assembly.GetType("NosGm.DAL.DAOFactory") == null &&
            assembly.GetType("NosGm.DAL.StaffPermissionService") == null,
            "no global legacy factory or cached authorization implementation in modern service graph");
        foreach (var type in new[] { typeof(TradeCommitService), typeof(BazaarPurchaseService),
            typeof(BazaarPriceChangeService), typeof(BazaarRecollectService), typeof(BazaarAuditService),
            typeof(GmCaseService), typeof(GmSanctionService), typeof(ItemTraceService), typeof(GmCommandAuditService) })
        {
            Equal(assembly, type.Assembly, "production service assembly " + type.Name);
            Check(type.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static) == null,
                "no implicit global service " + type.Name);
        }

        int contextRequests = 0;
        var disposed = new RuntimePersistenceScope(() =>
        {
            contextRequests++;
            return CreateSecondaryDefinitionContext();
        });
        Equal(0, contextRequests, "composition neither opens SQL nor initializes schema");
        var retainedTrade = disposed.Trade;
        var retainedCases = disposed.Cases;
        disposed.Dispose();
        disposed.Dispose();
        Equal(TradeCommitResult.Error, retainedTrade.Commit(Second()), "retained trade cannot acquire SQL after disposal");
        Check(!retainedCases.IsAvailable(), "retained staff service fails closed after disposal");
        Equal(0, contextRequests, "disposed root never calls context factory");
        bool cacheDisposed = false;
        try { disposed.Definitions.InvalidateCaches(); }
        catch (ObjectDisposedException) { cacheDisposed = true; }
        Check(cacheDisposed, "definition lifetime owned by composition");

        using var runtime = new RuntimePersistenceScope(CreateSecondaryDefinitionContext);
        var seller = MarketCharacter(MarketSeller);
        var buyer = MarketCharacter(MarketBuyer);
        var current = runtime.Cases.GetRecent().Single();
        var missingId = StaffSanction(current.CaseId);
        missingId.OperationId = Guid.Empty;
        var invalid = runtime.Sanctions.Execute(missingId);
        Check(!invalid.Success && invalid.Error == "An operation ID is required." &&
            missingId.OperationId == Guid.Empty, "modern sanctions require stable caller operation identity");
        var missingTime = StaffSanction(current.CaseId);
        missingTime.PenaltyStart = default;
        Check(!runtime.Sanctions.Execute(missingTime).Success && missingTime.PenaltyStart == default,
            "modern sanctions require explicit stable timestamps");

        // Real append through the original service. Synthetic text must not reach SQL,
        // even when it also occurs in an exception message.
        var audit = runtime.CommandAudit.Record(seller.AccountId, seller.CharacterId,
            MarketSeller, AuthorityType.GM, ServiceAuditHeader,
            ServiceAuditHeader + " " + ServiceAuditFixture, AuthorityType.ADMIN,
            GmCommandAuditOutcome.Failed, null, 1, null, null,
            new InvalidOperationException(ServiceAuditFixture));
        Check(audit != null && audit.AuditId > 0, "service audit committed");
        Pass("Foundation 15 production service assembly, explicit composition, invalid identity, disposed scope and audit redaction");
        VerifyFoundation15ServiceScenarios();
    }

    private static void VerifyFoundation15ServiceScenarios()
    {
        using var primary = new RuntimePersistenceScope(CreateContext);
        using var runtime = new RuntimePersistenceScope(CreateSecondaryDefinitionContext);
        var seller = MarketCharacter(MarketSeller);
        var buyer = MarketCharacter(MarketBuyer);

        // Login/Master read dependencies use the same isolated catalog as the World services.
        Equal(seller.AccountId, runtime.Accounts.LoadByName(MarketSeller).AccountId, "scoped account read");
        Equal(seller.CharacterId, runtime.Characters.LoadById(seller.CharacterId).CharacterId, "scoped character read");
        Check(primary.Accounts.LoadByName(MarketSeller) == null, "no cross-catalog account bleed");
        Check(!primary.BazaarAudit.GetStatus().IsComplete && !primary.Cases.IsAvailable() &&
            !primary.CommandAudit.IsAvailable(), "missing secondary ledgers do not fall back to another catalog");

        // The original Foundation 5-14 DAO scenarios remain mandatory. Repeat their
        // durable operations through the composed application services with no extra writes.
        Equal(TradeCommitResult.AlreadyCommitted, primary.Trade.Commit(Second()), "service trade replay");
        var events = runtime.BazaarAudit.GetRecent(10).ToArray();
        long listingId = events.Single(x => x.OperationId == MarketListingOp).BazaarItemId;
        Equal(4, runtime.BazaarAudit.GetByListing(listingId).Count(), "service audit lifecycle");
        Equal(BazaarPriceChangeResult.AlreadyCommitted,
            runtime.BazaarPriceChanges.Commit(MarketPrice(seller, listingId)), "service price replay");
        var buy = Race(() => runtime.BazaarPurchases.Commit(MarketBuy(seller, buyer, listingId)),
            () => runtime.BazaarPurchases.Commit(MarketBuy(seller, buyer, listingId)));
        Check(buy.All(x => x == BazaarPurchaseResult.AlreadyCommitted), "service concurrent purchase replay");
        var recollect = MarketReturn(seller, listingId);
        Equal(BazaarRecollectResult.AlreadyCommitted, runtime.BazaarRecollections.Commit(recollect), "service recollection replay");
        Equal(432L, recollect.Proceeds, "service recollection persisted proceeds");

        var current = runtime.Cases.GetRecent().Single();
        Equal(StaffCaseCorrelation, current.CorrelationId, "service case recovery");
        Equal(6, runtime.Cases.GetNotes(current.CaseId).Count(), "service case notes");
        Check(runtime.Sanctions.Execute(StaffSanction(current.CaseId)).AlreadyCompleted &&
            runtime.Sanctions.Execute(StaffSanction(current.CaseId, true)).AlreadyCompleted,
            "service sanction replay after reversal");
        Equal(2, runtime.Sanctions.GetByCase(current.CaseId).Count(), "service immutable sanction ledger");

        var trace = runtime.ItemTrace.GetOperation(StaffTraceOp).Single();
        var replay = runtime.ItemTrace.Record(StaffTraceOp, 0, ItemTraceAction.Transferred, ItemTraceSource.Bazaar,
            MarketItem(MarketSource, seller.CharacterId, 10, 0, InventoryType.Bazaar),
            MarketItem(MarketSource, seller.CharacterId, 6, 0, InventoryType.Main),
            buyer.AccountId, buyer.CharacterId, MarketBuyer, "Synthetic trace", "fixture", true);
        Check(replay != null && replay.Id == trace.Id, "service trace replays same evidence");
        var audit = runtime.CommandAudit.GetByCommand(ServiceAuditHeader).Single();
        Equal(ServiceAuditHeader + " <redacted>", audit.CommandText, "durable command redaction");
        Equal(nameof(InvalidOperationException), audit.Failure, "only exception category persisted");
        Equal(GmCommandAuditOutcome.Failed, audit.Outcome, "failed command stays failed");

        VerifyFoundation13BazaarScenarios();
        VerifyFoundation14StaffScenarios();
        FinalState();
        Pass("Foundation 15 actual scoped service replay, catalog isolation, redaction and unchanged economy");
    }
}
#endif
