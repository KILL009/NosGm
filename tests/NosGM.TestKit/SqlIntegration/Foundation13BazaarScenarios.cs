#if NET11_0_OR_GREATER
using System;
using System.IO;
using System.Linq;
using NosGm.DAL;
using NosGm.DAL.DAO;
using NosGm.DAL.EF;
using NosGm.Data;
using NosGm.Domain;
using NosGm.Mapper.Mappers;

internal static partial class TradeSqlIntegration
{
    // Private secondary catalog only. The original primary trade totals stay unchanged.
    private const short MarketFixtureVnum = 20013;
    private const string MarketSeller = "BazTestSeller";
    private const string MarketBuyer = "BazTestBuyer";
    private static Guid MarketSource => Id(3301);
    private static Guid MarketScratch => Id(3302);
    private static Guid MarketBought => Id(3303);
    private static Guid MarketListingOp => Id(3311);
    private static Guid MarketPriceOp => Id(3312);
    private static Guid MarketBuyOp => Id(3313);
    private static Guid MarketReturnOp => Id(3314);

    private static Character MarketCharacter(string name)
    {
        using var ctx = CreateSecondaryDefinitionContext();
        return ctx.Character.Single(x => x.Name == name);
    }

    private static ItemInstanceDTO MarketItem(Guid id, long owner, short amount, short slot, InventoryType type)
        => new ItemInstanceDTO { Id = id, EquipmentSerialId = id == MarketSource ? Id(3391) :
            id == MarketScratch ? Id(3392) : Id(3393), CharacterId = owner, ItemVNum = MarketFixtureVnum,
            Amount = amount, Type = type, Slot = slot };

    private static BazaarListingDTO MarketList(Character seller, bool scratch = false)
    {
        Guid item = scratch ? MarketScratch : MarketSource;
        short amount = scratch ? (short)3 : (short)10;
        short slot = scratch ? (short)1 : (short)0;
        return new BazaarListingDTO
        {
            OperationId = scratch ? Id(3315) : MarketListingOp,
            SellerAccountId = seller.AccountId, SellerCharacterId = seller.CharacterId, GoldBefore = 4000,
            MaximumGold = 1000000,
            SourceBefore = MarketItem(item, seller.CharacterId, amount, slot, InventoryType.Main),
            BazaarItemAfter = MarketItem(item, seller.CharacterId, amount, 0, InventoryType.Bazaar),
            Listing = new BazaarItemDTO { Price = 100, Duration = 24, IsPackage = false }
        };
    }

    private static BazaarPriceChangeDTO MarketPrice(Character seller, long listingId) => new BazaarPriceChangeDTO
    {
        OperationId = MarketPriceOp, BazaarItemId = listingId, SellerAccountId = seller.AccountId,
        SellerCharacterId = seller.CharacterId, BazaarItemInstanceId = MarketSource, ItemVNum = MarketFixtureVnum,
        Amount = 10, ExpectedPrice = 100, NewPrice = 120, MaximumGold = 1000000
    };

    private static BazaarPurchaseDTO MarketBuy(Character seller, Character buyer, long listingId)
    {
        var request = new BazaarPurchaseDTO
        {
            OperationId = MarketBuyOp, BazaarItemId = listingId, BuyerAccountId = buyer.AccountId,
            BuyerCharacterId = buyer.CharacterId, SellerCharacterId = seller.CharacterId,
            BazaarItemInstanceId = MarketSource, ItemVNum = MarketFixtureVnum,
            Amount = 4, UnitPrice = 120, BazaarAmountBefore = 10, BazaarAmountAfter = 6,
            BuyerGoldBefore = 5000, BuyerGoldBankBefore = 2000
        };
        request.BuyerItemsAfter.Add(MarketItem(MarketBought, buyer.CharacterId, 4, 0, InventoryType.Main));
        return request;
    }

    private static BazaarRecollectDTO MarketReturn(Character seller, long listingId)
    {
        var request = new BazaarRecollectDTO
        {
            OperationId = MarketReturnOp, BazaarItemId = listingId, SellerCharacterId = seller.CharacterId,
            BazaarItemInstanceId = MarketSource, ItemVNum = MarketFixtureVnum,
            ListingAmount = 10, RemainingAmount = 6, SoldAmount = 4, UnitPrice = 120,
            GoldBefore = 3500, GoldAfter = 3500
        };
        request.ItemsBefore.Add(MarketItem(MarketSource, seller.CharacterId, 6, 0, InventoryType.Bazaar));
        request.ItemsAfter.Add(MarketItem(MarketSource, seller.CharacterId, 6, 0, InventoryType.Main));
        return request;
    }

    private static void MarketSql(string sql)
    {
        using var ctx = CreateSecondaryDefinitionContext();
        ctx.Database.ExecuteSqlCommand(sql);
    }

    private static void RunFoundation13BazaarScenarios()
    {
        using var runtime = new RuntimePersistenceScope(CreateSecondaryDefinitionContext);
        using var market = new PlayerDaoScope(CreateSecondaryDefinitionContext);
        using var primary = new PlayerDaoScope(CreateContext);
        using (var ctx = CreateSecondaryDefinitionContext())
        {
            ctx.Item.Add(new Item { VNum = MarketFixtureVnum, Name = "synthetic market stack",
                Type = (byte)InventoryType.Main, ItemType = (byte)ItemType.Main, IsTradable = true, IsSoldable = true });
            foreach (var name in new[] { MarketSeller, MarketBuyer })
            {
                var account = new Account { Name = name, Language = "en" };
                ctx.Account.Add(account);
                ctx.Character.Add(new Character { Name = name, Account = account, MapId = DefinitionKey,
                    Level = 1, Hp = 100, Mp = 100, Gold = name == MarketSeller ? 4000 : 5000, GoldBank = 2000 });
            }
            ctx.SaveChanges();
            var sellerId = ctx.Character.Single(x => x.Name == MarketSeller).CharacterId;
            foreach (var dto in new[] { MarketItem(MarketSource, sellerId, 10, 0, InventoryType.Main),
                MarketItem(MarketScratch, sellerId, 3, 1, InventoryType.Main) })
            {
                var item = new ItemInstance();
                Check(ItemInstanceMapper.ToItemInstance(dto, item), "market seed mapping");
                ctx.ItemInstance.Add(item);
            }
            ctx.SaveChanges();
        }
        var seller = MarketCharacter(MarketSeller);
        var buyer = MarketCharacter(MarketBuyer);
        Check(market.BazaarAudit.IsAvailable() && !market.BazaarAudit.LoadStatus().IsComplete,
            "missing market ledgers reported");
        Equal(BazaarListingResult.MissingSchema, market.BazaarListings.Commit(MarketList(seller)),
            "listing fails closed without ledger");
        foreach (var migration in new[] { "Listing", "Purchase", "PriceChange", "Recollect" })
        {
            string sql = File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "Bazaar" + migration + "Operation.sql"));
            MarketSql(sql);
            MarketSql(sql);
        }
        Check(market.BazaarAudit.LoadStatus().IsComplete && !primary.BazaarAudit.LoadStatus().IsComplete,
            "market ledgers isolated to secondary catalog");

        // An unrelated UNIQUE collision must not be reported as an idempotent sale.
        MarketSql("CREATE TABLE dbo.TestKitMarketUnique (Id int NOT NULL PRIMARY KEY); INSERT dbo.TestKitMarketUnique VALUES (1);");
        MarketSql("CREATE TRIGGER dbo.TestKitFoundation13RejectListing ON dbo.BazaarListingOperation AFTER INSERT AS " +
            "BEGIN SET NOCOUNT ON; INSERT dbo.TestKitMarketUnique VALUES (1); END");
        var rejected = MarketList(seller, true);
        try
        {
            Equal(BazaarListingResult.StateChanged, market.BazaarListings.Commit(rejected), "unrelated unique violation rejected");
        }
        finally
        {
            MarketSql("DROP TRIGGER dbo.TestKitFoundation13RejectListing; DROP TABLE dbo.TestKitMarketUnique;");
        }
        Equal(0L, rejected.Listing.BazaarItemId, "failed listing never publishes generated identity");
        Equal(4000L, MarketCharacter(MarketSeller).Gold, "failed listing did not debit tax");
        using (var ctx = CreateSecondaryDefinitionContext())
            Equal(InventoryType.Main, ctx.ItemInstance.Find(MarketScratch).Type, "failed listing restored item");
        Equal(0L, market.BazaarAudit.LoadStatus().ListingOperationCount, "no failed ledger");

        var first = MarketList(seller);
        var second = MarketList(seller);
        var listings = Race(() => market.BazaarListings.Commit(first), () => market.BazaarListings.Commit(second));
        Equal(1, listings.Count(x => x == BazaarListingResult.Success), "one listing commit");
        Equal(1, listings.Count(x => x == BazaarListingResult.AlreadyCommitted), "verified concurrent listing replay");
        long listingId = first.Listing.BazaarItemId;
        Check(listingId > 0 && listingId == second.Listing.BazaarItemId, "same durable listing identity");
        Equal(3500L, MarketCharacter(MarketSeller).Gold, "one standard listing tax");
        var conflictingListing = MarketList(seller);
        conflictingListing.Listing.Price = 101;
        Equal(BazaarListingResult.StateChanged, market.BazaarListings.Commit(conflictingListing), "conflicting listing replay");
        Equal(0L, conflictingListing.Listing.BazaarItemId, "conflicting listing identity not leaked");
        var snapshot = market.BazaarAudit.LoadListing(listingId);
        Check(snapshot != null && snapshot.RemainingAmount == 10 && snapshot.HasListingOperation == 1, "audit listing projection");
        Pass("Foundation 13 actual bazaar listing, constraint rollback, concurrent replay and isolated ledger");

        var price = MarketPrice(seller, listingId);
        Equal(BazaarPriceChangeResult.Success, runtime.BazaarPriceChanges.Commit(price), "price change");
        Equal(BazaarPriceChangeResult.AlreadyCommitted, market.BazaarPriceChanges.Commit(MarketPrice(seller, listingId)), "price exact replay");
        var conflictingPrice = MarketPrice(seller, listingId);
        conflictingPrice.NewPrice = 121;
        Equal(BazaarPriceChangeResult.StateChanged, market.BazaarPriceChanges.Commit(conflictingPrice), "price conflicting replay");
        Equal(120L, market.BazaarAudit.LoadListing(listingId).UnitPrice, "price persisted");

        var duplicatedPlan = MarketBuy(seller, buyer, listingId);
        duplicatedPlan.BuyerItemsAfter.Add(duplicatedPlan.BuyerItemsAfter[0]);
        Equal(BazaarPurchaseResult.StateChanged, market.BazaarPurchases.Commit(duplicatedPlan), "duplicate purchase plan rejected");
        MarketSql("CREATE TRIGGER dbo.TestKitFoundation13RejectPurchase ON dbo.BazaarPurchaseOperation AFTER INSERT AS " +
            "BEGIN SET NOCOUNT ON; THROW 51013, 'TestKit purchase failure', 1; END");
        try
        {
            Equal(BazaarPurchaseResult.Error, runtime.BazaarPurchases.Commit(MarketBuy(seller, buyer, listingId)), "purchase SQL rollback");
        }
        finally { MarketSql("DROP TRIGGER dbo.TestKitFoundation13RejectPurchase"); }
        Equal(5000L, MarketCharacter(MarketBuyer).Gold, "failed purchase restores gold");
        Equal(10, market.BazaarAudit.LoadListing(listingId).RemainingAmount, "failed purchase restores remaining amount");
        using (var ctx = CreateSecondaryDefinitionContext())
            Check(ctx.ItemInstance.Find(MarketBought) == null, "failed purchase restores destination inventory");

        var purchases = Race(() => runtime.BazaarPurchases.Commit(MarketBuy(seller, buyer, listingId)),
            () => runtime.BazaarPurchases.Commit(MarketBuy(seller, buyer, listingId)));
        Equal(1, purchases.Count(x => x == BazaarPurchaseResult.Success), "one purchase commit");
        Equal(1, purchases.Count(x => x == BazaarPurchaseResult.AlreadyCommitted), "verified concurrent purchase replay");
        var conflictingPurchase = MarketBuy(seller, buyer, listingId);
        conflictingPurchase.UnitPrice = 121;
        Equal(BazaarPurchaseResult.StateChanged, market.BazaarPurchases.Commit(conflictingPurchase), "purchase conflicting replay");
        var sold = market.BazaarAudit.LoadListing(listingId);
        Check(sold != null && sold.RemainingAmount == 6 && sold.PurchasedAmount == 4 && sold.PurchaseCount == 1,
            "audit purchase projection");
        Equal(4520L, MarketCharacter(MarketBuyer).Gold, "one purchase debit");
        Pass("Foundation 13 real price update, purchase rollback, duplicate rejection and concurrent replay");

        var duplicates = MarketReturn(seller, listingId);
        duplicates.ItemsAfter.Add(duplicates.ItemsAfter[0]);
        Equal(BazaarRecollectResult.StateChanged, market.BazaarRecollections.Commit(duplicates), "duplicate recollection plan rejected");
        var recollect = MarketReturn(seller, listingId);
        Equal(BazaarRecollectResult.Success, runtime.BazaarRecollections.Commit(recollect), "recollect proceeds and remaining items");
        var replay = MarketReturn(seller, listingId);
        Equal(BazaarRecollectResult.AlreadyCommitted, market.BazaarRecollections.Commit(replay), "recollect replay");
        Equal(432L, replay.Proceeds, "durable replay proceeds");
        Equal(3932L, replay.GoldAfter, "durable replay gold");
        var conflict = MarketReturn(seller, listingId);
        conflict.SoldAmount = 3;
        Equal(BazaarRecollectResult.StateChanged, market.BazaarRecollections.Commit(conflict), "conflicting recollect replay");
        VerifyFoundation13BazaarScenarios();
        Pass("Foundation 13 recollection, immutable ledger replay and wallet/item conservation");
    }

    private static void VerifyFoundation13BazaarScenarios()
    {
        using var market = new PlayerDaoScope(CreateSecondaryDefinitionContext);
        var status = market.BazaarAudit.LoadStatus();
        Check(status.IsComplete, "all four market ledgers remain available");
        Equal(1L, status.ListingOperationCount, "one listing ledger");
        Equal(1L, status.PriceChangeOperationCount, "one price ledger");
        Equal(1L, status.PurchaseOperationCount, "one purchase ledger");
        Equal(1L, status.RecollectOperationCount, "one recollection ledger");
        Equal(0L, status.ActiveListingCount, "listing removed");
        Equal(0L, status.BazaarInventoryItemCount, "no remaining escrow");
        var events = market.BazaarAudit.LoadRecent(10).ToArray();
        Equal(4, events.Length, "four audited lifecycle operations");
        Check(events.Select(x => x.OperationId).ToHashSet().SetEquals(new[] {
            MarketListingOp, MarketPriceOp, MarketBuyOp, MarketReturnOp }), "all economic ledger identities projected");
        long listingId = events.Single(x => x.OperationId == MarketListingOp).BazaarItemId;
        Equal(4, market.BazaarAudit.LoadByListing(listingId).Count(), "audit listing history after deletion");
        Equal(4, market.BazaarAudit.LoadByItem(MarketSource).Count(), "audit item history");
        Equal(3932L, MarketCharacter(MarketSeller).Gold, "seller gold after both taxes and payout");
        Equal(4520L, MarketCharacter(MarketBuyer).Gold, "buyer gold after purchase");
        Equal(2000L, MarketCharacter(MarketBuyer).GoldBank, "bank unchanged");
        using (var ctx = CreateSecondaryDefinitionContext())
        {
            var rows = ctx.ItemInstance.Where(x => x.ItemVNum == MarketFixtureVnum).ToList();
            Equal(3, rows.Count, "no duplicated market rows");
            Equal(13, rows.Sum(x => x.Amount), "total item conservation");
            Equal(3, rows.Select(x => x.EquipmentSerialId).Distinct().Count(), "serial uniqueness");
            var source = rows.Single(x => x.Id == MarketSource);
            var bought = rows.Single(x => x.Id == MarketBought);
            Equal(6, source.Amount, "seller remaining stack");
            Equal(4, bought.Amount, "buyer acquired stack");
            Equal(MarketCharacter(MarketSeller).CharacterId, source.CharacterId, "returned owner");
            Equal(MarketCharacter(MarketBuyer).CharacterId, bought.CharacterId, "purchased owner");
        }
        Equal(BazaarPurchaseResult.AlreadyCommitted,
            market.BazaarPurchases.Commit(MarketBuy(MarketCharacter(MarketSeller), MarketCharacter(MarketBuyer), listingId)),
            "purchase replay after recollection");
        Equal(BazaarRecollectResult.AlreadyCommitted,
            market.BazaarRecollections.Commit(MarketReturn(MarketCharacter(MarketSeller), listingId)), "recollection replay after deletion");
        Equal(4520L, MarketCharacter(MarketBuyer).Gold, "replay did not debit buyer again");
        Equal(3932L, MarketCharacter(MarketSeller).Gold, "replay did not pay seller again");
    }
}
#endif
