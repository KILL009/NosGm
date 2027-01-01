using NosGm.Core;
using NosGm.Core.Networking.Modern;
using NosGm.DAL;
using NosGm.DAL.EF;
using NosGm.Data;
using NosGm.Domain;
using NosGm.Mapper.Mappers;
using NosGm.World.Runtime;

// One pair on the private two-player map. Both confirmations bind the
// immutable offer to exact combat generations, never just character IDs.
internal sealed class LocalTrade(Func<NosGmContext> open, WorldMapEntityRuntime actors)
{
    private const short Number = 706, Slot = 6;
    private const int Price = 30;
    private sealed record Peer(WorldCombatHandle Handle, ModernTcpConnection Socket)
    {
        public long Id => Handle.Key.Id;
    }
    private sealed record Offer(Guid Id, Peer Seller, Peer Buyer, TradeCommitDTO Request)
    {
        public bool Accepted, SellerReady, BuyerReady;
        public string Key => Id.ToString("N");
    }
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<long, Peer> peers = new();
    private Offer pending;

    public static void Seed(NosGmContext db, Character seller, Character buyer)
    {
        using var script = new StreamReader(typeof(LocalTrade).Assembly.GetManifestResourceStream("TradeOperation.sql"));
        db.Database.ExecuteSqlCommand(System.Data.Entity.TransactionalBehavior.DoNotEnsureTransaction, script.ReadToEnd());
        seller.Gold = buyer.Gold = 100;
        db.Item.Add(new Item { VNum = Number, Name = "LabTrade", Type = (byte)InventoryType.Main,
            ItemType = (byte)ItemType.Main, IsTradable = true });
        var row = new ItemInstance();
        if (!ItemInstanceMapper.ToItemInstance(new ItemInstanceDTO { Id = Guid.NewGuid(),
            EquipmentSerialId = Guid.NewGuid(), CharacterId = seller.CharacterId, ItemVNum = Number,
            Slot = Slot, Type = InventoryType.Main, Amount = 1 }, row)) throw new InvalidOperationException();
        db.ItemInstance.Add(row);
    }

    public static void Verify(NosGmContext db, long seller)
    {
        var buyer = db.Character.Single(c => c.Name == "LabHero001");
        var item = db.ItemInstance.Single(i => i.ItemVNum == Number);
        if (item.CharacterId != buyer.CharacterId || item.Type != InventoryType.Main || item.Slot != Slot ||
            item.Amount != 1 || buyer.Gold != 70 || db.Character.Single(c => c.CharacterId == seller).Gold != 130 ||
            db.Database.SqlQuery<int>("SELECT COUNT(*) FROM dbo.TradeOperation").Single() != 1 ||
            db.Database.SqlQuery<int>(@"SELECT COUNT(*) FROM dbo.TradeOperation WHERE FirstCharacterId=@p0
                AND SecondCharacterId=@p1 AND FirstGoldBefore=100 AND FirstGoldAfter=70
                AND SecondGoldBefore=100 AND SecondGoldAfter=130", buyer.CharacterId, seller).Single() != 1)
            throw new InvalidOperationException("Trade conservation");
    }

    private Offer Create(Peer seller, Peer buyer)
    {
        using var db = open();
        var a = db.Character.Single(c => c.CharacterId == seller.Id);
        var b = db.Character.Single(c => c.CharacterId == buyer.Id);
        var row = db.ItemInstance.SingleOrDefault(i => i.CharacterId == seller.Id &&
            i.Type == InventoryType.Main && i.Slot == Slot);
        if (row == null || row.ItemVNum != Number || row.Amount != 1 || b.Gold < Price ||
            db.ItemInstance.Any(i => i.CharacterId == buyer.Id && i.Type == InventoryType.Main && i.Slot == Slot))
            return null;
        var before = new ItemInstanceDTO();
        var after = new ItemInstanceDTO();
        if (!ItemInstanceMapper.ToItemInstanceDTO(row, before) || !ItemInstanceMapper.ToItemInstanceDTO(row, after))
            return null;
        after.CharacterId = buyer.Id;
        var request = new TradeCommitDTO { OperationId = Guid.NewGuid(),
            FirstCharacterId = buyer.Id, SecondCharacterId = seller.Id,
            FirstGoldBefore = b.Gold, FirstGoldAfter = b.Gold - Price,
            SecondGoldBefore = a.Gold, SecondGoldAfter = checked(a.Gold + Price),
            FirstGoldBankBefore = b.GoldBank, FirstGoldBankAfter = b.GoldBank,
            SecondGoldBankBefore = a.GoldBank, SecondGoldBankAfter = a.GoldBank };
        request.BeforeItems.Add(before);
        request.AfterItems.Add(after);
        return new(request.OperationId, seller, buyer, request);
    }

    private static async ValueTask<bool> Send(ModernTcpConnection socket, params string[] messages)
    {
        var codec = new WorldCryptography();
        return await socket.SendCriticalAsync(messages.SelectMany(m => codec.Encrypt(m)).ToArray());
    }

    public async Task JoinAsync(WorldCombatHandle player, ModernTcpConnection socket, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try { peers.Add(player.Key.Id, new(player, socket)); }
        finally { gate.Release(); }
    }

    public async ValueTask LeaveAsync(WorldCombatHandle player)
    {
        await gate.WaitAsync();
        try
        {
            if (!peers.TryGetValue(player.Key.Id, out var peer) || peer.Handle != player) return;
            peers.Remove(peer.Id);
            if (pending is not { } offer || (offer.Seller != peer && offer.Buyer != peer)) return;
            pending = null;
            await Send((offer.Seller == peer ? offer.Buyer : offer.Seller).Socket, $"trade_closed {offer.Key}");
        }
        finally { gate.Release(); }
    }

    private bool Live(Peer peer) => actors.ReadCombatant(peer.Handle) is { Health: > 0 };

    public async ValueTask<bool> HandleAsync(WorldCombatHandle player, ModernTcpConnection socket,
        string[] fields, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if (!peers.TryGetValue(player.Key.Id, out var me) || me.Handle != player || me.Socket != socket) return false;
            if (fields is [_, _, "invite", var target] && pending == null &&
                long.TryParse(target, out long id) && peers.TryGetValue(id, out var other) &&
                me != other && Live(me) && Live(other) && Create(me, other) is { } created)
            {
                pending = created;
                string offer = $"trade_offer {created.Key} {me.Id} {other.Id} {Number} 1 {Price}";
                if (!await Send(other.Socket, offer)) { pending = null; return await Send(socket, "cancel 2 0"); }
                return await Send(socket, offer);
            }
            if (pending is not { } deal || fields is not [_, _, var action, var key] || key != deal.Key ||
                (me != deal.Seller && me != deal.Buyer)) return await Send(socket, "cancel 2 0");
            var peer = me == deal.Seller ? deal.Buyer : deal.Seller;
            if (action == "cancel" || !Live(me) || !Live(peer))
            {
                pending = null;
                await Send(peer.Socket, $"trade_closed {key}");
                return await Send(socket, $"trade_closed {key}");
            }
            if (action == "accept" && me == deal.Buyer && !deal.Accepted)
            {
                deal.Accepted = true;
                await Send(peer.Socket, $"trade_accepted {key}");
                return await Send(socket, $"trade_accepted {key}");
            }
            if (action != "confirm" || !deal.Accepted || (me == deal.Seller ? deal.SellerReady : deal.BuyerReady))
                return await Send(socket, "cancel 2 0");
            if (me == deal.Seller) deal.SellerReady = true;
            else deal.BuyerReady = true;
            if (!deal.SellerReady || !deal.BuyerReady) return await Send(socket, $"trade_wait {key}");
            pending = null;
            token.ThrowIfCancellationRequested();
            using var scope = new RuntimePersistenceScope(open);
            if (scope.Trade.Commit(deal.Request) != TradeCommitResult.Success)
            {
                await Send(peer.Socket, $"trade_closed {key}");
                return await Send(socket, $"trade_closed {key}");
            }
            await Send(deal.Seller.Socket, $"trade_done {key} {deal.Request.SecondGoldAfter}", $"ivn 1 {Slot}.-1.0.0");
            await Send(deal.Buyer.Socket, $"trade_done {key} {deal.Request.FirstGoldAfter}", $"ivn 1 {Slot}.{Number}.1.0");
            return true;
        }
        finally { gate.Release(); }
    }
}
