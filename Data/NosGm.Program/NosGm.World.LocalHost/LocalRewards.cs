using System.Data;
using System.Data.Entity;
using NosGm.DAL.EF;
using NosGm.Domain;
using NosGm.World.Runtime;

internal sealed record LocalDrop(long Id, long Owner, int X, int Y, byte Level, long Xp);

// Only the run-owned LocalDB catalog has this ledger and fixture item.
internal sealed class LocalRewards(Func<NosGmContext> open, WorldMapEntityRuntime actors)
{
    public const short ItemNumber = 701;
    public static void Create(NosGmContext db)
    {
        db.Item.Add(new Item { VNum = ItemNumber, Name = "LabReward" });
        db.Database.ExecuteSqlCommand(@"CREATE TABLE dbo.LocalReward (
            Id bigint IDENTITY(3000001,1) PRIMARY KEY, Generation uniqueidentifier NOT NULL UNIQUE,
            OwnerId bigint NOT NULL, X int NOT NULL, Y int NOT NULL, Claimed bit NOT NULL DEFAULT 0)");
    }

    public async Task<LocalDrop> AwardAsync(WorldDefeat kill, CancellationToken token)
    {
        using var db = open();
        using var tx = db.Database.BeginTransaction(IsolationLevel.Serializable);
        Guid generation = kill.Monster.Generation;
        long owner = kill.Player.Key.Id;
        if (await db.Database.SqlQuery<int>(
            "SELECT COUNT(*) FROM dbo.LocalReward WITH (UPDLOCK,HOLDLOCK) WHERE Generation=@p0",
            generation).SingleAsync(token) != 0) return null;
        var row = await db.Character.SingleAsync(c => c.CharacterId == owner &&
            c.MapId == actors.MapId && c.State == (byte)CharacterState.Active, token);
        if (row.Level >= 99 || row.LevelXp is < 0 or >= 100) throw new InvalidOperationException();
        long total = row.LevelXp + 125;
        row.Level = (byte)Math.Min(99, row.Level + total / 100);
        row.LevelXp = total % 100;
        long id = await db.Database.SqlQuery<long>(
            @"INSERT dbo.LocalReward (Generation, OwnerId, X, Y)
              OUTPUT INSERTED.Id VALUES (@p0,@p1,@p2,@p3)", generation, owner, kill.X, kill.Y).SingleAsync(token);
        await db.SaveChangesAsync(token);
        tx.Commit();
        return new(id, owner, kill.X, kill.Y, row.Level, row.LevelXp);
    }

    public async Task<int?> PickupAsync(WorldCombatHandle player, long id, CancellationToken token)
    {
        long owner = player.Key.Id;
        using var db = open();
        using var tx = db.Database.BeginTransaction(IsolationLevel.Serializable);
        var drop = await db.Database.SqlQuery<DropPosition>(
            @"SELECT X,Y FROM dbo.LocalReward WITH (UPDLOCK,HOLDLOCK)
              WHERE Id=@p0 AND OwnerId=@p1 AND Claimed=0", id, owner).SingleOrDefaultAsync(token);
        if (drop == null || !actors.InPickupRange(player, drop.X, drop.Y)) return null;
        var occupied = await db.ItemInstance.Where(i => i.CharacterId == owner && i.Type == InventoryType.Main)
            .Select(i => i.Slot).ToArrayAsync(token);
        int slot = Enumerable.Range(0, 48).FirstOrDefault(n => !occupied.Contains((short)n), -1);
        if (slot < 0) return null;
        db.ItemInstance.Add(new ItemInstance { Id = Guid.NewGuid(), CharacterId = owner, Type = InventoryType.Main,
            Slot = (short)slot, Amount = 1, ItemVNum = ItemNumber });
        await db.SaveChangesAsync(token);
        if (await db.Database.ExecuteSqlCommandAsync(
            "UPDATE dbo.LocalReward SET Claimed=1 WHERE Id=@p0 AND OwnerId=@p1 AND Claimed=0",
            token, id, owner) != 1 || !actors.InPickupRange(player, drop.X, drop.Y)) return null;
        tx.Commit();
        return slot;
    }

    public sealed class DropPosition
    {
        public int X { get; set; }
        public int Y { get; set; }
    }
}
