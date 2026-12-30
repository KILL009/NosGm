using System.Data;
using System.Data.Entity;
using NosGm.DAL.EF;
using NosGm.Domain;
using NosGm.World.Runtime;

// One plain stack in the disposable SQL Login map. The client names a listing,
// never the character, unit price, resulting amount or balance.
internal sealed class LocalShop(Func<NosGmContext> open, WorldMapEntityRuntime actors)
{
    private const short Number = 707, Slot = 7;
    private const int Limit = 20;

    public static void Seed(NosGmContext db)
    {
        var item = new Item { VNum = Number, Name = "LabSupply", Price = 10, SellToNpcPrice = 4,
            Type = (byte)InventoryType.Main, ItemType = (byte)ItemType.Main };
        var shop = new Shop { Name = "LabShop", MapNpcId = 602 };
        db.Set<ShopItem>().Add(new ShopItem { Shop = shop, Item = item, ItemVNum = Number, Slot = 0 });
        db.Database.ExecuteSqlCommand(@"CREATE TABLE dbo.LocalShopReceipt (
            OwnerId bigint NOT NULL, Revision int NOT NULL, NpcId int NOT NULL, ItemNumber smallint NOT NULL,
            Units int NOT NULL, UnitPrice bigint NOT NULL, GoldBefore bigint NOT NULL, GoldAfter bigint NOT NULL,
            PRIMARY KEY (OwnerId, Revision))");
    }

    private static Task<int> Revision(NosGmContext db, long owner, CancellationToken token) =>
        db.Database.SqlQuery<int>(@"SELECT COALESCE(MAX(Revision),0) FROM dbo.LocalShopReceipt
            WITH (UPDLOCK,HOLDLOCK) WHERE OwnerId=@p0", owner).SingleAsync(token);

    public async Task<string[]> HandleAsync(WorldCombatHandle player, string[] fields, CancellationToken token)
    {
        static bool Parse(string value, out int n) => int.TryParse(value, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out n);
        if (fields is not [_, _, "open", "602"] &&
            fields is not [_, _, "buy" or "sell", "602", "707", _, _]) return null;
        long owner = player.Key.Id;
        using var db = open();
        using var tx = db.Database.BeginTransaction(IsolationLevel.Serializable);
        int revision = await Revision(db, owner, token);
        var listing = await db.Set<ShopItem>().Where(i => i.Shop.MapNpcId == 602 &&
            i.Shop.MapNpc.MapId == actors.MapId && !i.Shop.MapNpc.IsDisabled && !i.Shop.MapNpc.IsMoving &&
            i.ItemVNum == Number && i.Slot == 0)
            .Select(i => new { i.Shop.MapNpc.MapX, i.Shop.MapNpc.MapY, i.Item.Price, i.Item.SellToNpcPrice })
            .SingleOrDefaultAsync(token);
        if (listing == null || listing.Price <= 0 || listing.Price > long.MaxValue / Limit ||
            listing.SellToNpcPrice <= 0 || listing.SellToNpcPrice > listing.Price ||
            !actors.InPickupRange(player, listing.MapX, listing.MapY)) return null;
        var character = await db.Character.SingleOrDefaultAsync(c => c.CharacterId == owner &&
            c.MapId == actors.MapId && c.State == (byte)CharacterState.Active, token);
        if (character == null || character.Gold < 0) return null;
        if (fields[2] == "open")
            return new[] { $"shop 602 {Number} {listing.Price} {listing.SellToNpcPrice} {revision} {character.Gold}" };
        if (!Parse(fields[5], out int count) || count is < 1 or > Limit ||
            !Parse(fields[6], out int expected) || expected != revision || revision == int.MaxValue) return null;
        var stack = await db.ItemInstance.SingleOrDefaultAsync(i => i.CharacterId == owner &&
            i.Type == InventoryType.Main && i.Slot == Slot, token);
        if (stack != null && (stack.ItemVNum != Number || stack.Amount is < 1 or > Limit)) return null;
        bool buy = fields[2] == "buy";
        int units = buy ? count : -count;
        int remaining = (stack?.Amount ?? 0) + units;
        if (remaining is < 0 or > Limit) return null;
        long price = buy ? listing.Price : listing.SellToNpcPrice;
        long cost = price * count;
        long before = character.Gold;
        if (buy ? before < cost : before > long.MaxValue - cost) return null;
        character.Gold = buy ? before - cost : before + cost;
        if (stack == null)
            db.ItemInstance.Add(new ItemInstance { CharacterId = owner, Id = Guid.NewGuid(), ItemVNum = Number,
                Type = InventoryType.Main, Slot = Slot, Amount = (byte)remaining });
        else if (remaining == 0) db.ItemInstance.Remove(stack);
        else stack.Amount = (byte)remaining;
        await db.SaveChangesAsync(token);
        await db.Database.ExecuteSqlCommandAsync(@"INSERT dbo.LocalShopReceipt
            (OwnerId,Revision,NpcId,ItemNumber,Units,UnitPrice,GoldBefore,GoldAfter)
            VALUES (@p0,@p1,602,@p2,@p3,@p4,@p5,@p6)", token, owner, ++revision, Number, units, price, before, character.Gold);
        token.ThrowIfCancellationRequested();
        if (!actors.InPickupRange(player, listing.MapX, listing.MapY)) return null;
        tx.Commit();
        return new[] { $"shop_done {revision} {character.Gold}",
            remaining == 0 ? $"ivn 1 {Slot}.-1.0.0" : $"ivn 1 {Slot}.{Number}.{remaining}.0" };
    }

    public static void Verify(NosGmContext db)
    {
        var buyer = db.Character.Single(c => c.Name == "LabHero001");
        var stack = db.ItemInstance.Single(i => i.ItemVNum == Number);
        if (buyer.Gold != 48 || stack.CharacterId != buyer.CharacterId || stack.Amount != 1 ||
            stack.Type != InventoryType.Main || stack.Slot != Slot ||
            db.Database.SqlQuery<int>("SELECT COUNT(*) FROM dbo.LocalShopReceipt").Single() != 2 ||
            db.Database.SqlQuery<int>(@"SELECT COUNT(*) FROM dbo.LocalShopReceipt
                WHERE OwnerId=@p0 AND NpcId=602 AND ItemNumber=707 AND
                ((Revision=1 AND Units=3 AND UnitPrice=10 AND GoldBefore=70 AND GoldAfter=40) OR
                 (Revision=2 AND Units=-2 AND UnitPrice=4 AND GoldBefore=40 AND GoldAfter=48))",
                 buyer.CharacterId).Single() != 2) throw new InvalidOperationException("Shop receipt mismatch");
    }
}
