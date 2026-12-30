using System.Data;
using System.Data.Entity;
using NosGm.DAL.EF;
using NosGm.Domain;
using NosGm.World.Runtime;

internal sealed record LocalDrop(long Id, long Owner, int X, int Y, byte Level, long Xp);

// Only the run-owned LocalDB catalog has this ledger and fixture item.
internal sealed class LocalRewards(Func<NosGmContext> open, WorldMapEntityRuntime actors)
{
    public const short Material = 705;
    private const int StackLimit = 20;

    public static void SeedStacks(NosGmContext db, Character owner)
    {
        var definition = new Item { VNum = Material, Name = "LabMaterial" };
        db.Item.Add(definition);
        foreach (short slot in new short[] { 2, 3 })
            db.ItemInstance.Add(new ItemInstance { Id = Guid.NewGuid(), Character = owner,
                Item = definition, ItemVNum = Material, Type = InventoryType.Main, Slot = slot,
                Amount = (byte)(slot == 2 ? 15 : 10) });
        db.Database.ExecuteSqlCommand(@"CREATE TABLE dbo.LocalStackVersion
            (OwnerId bigint PRIMARY KEY, Revision int NOT NULL);
            INSERT dbo.LocalStackVersion VALUES (@p0,0)", owner.CharacterId);
    }

    // Contest the same revision from independent contexts before accepting players.
    public async Task CheckContentionAsync(long owner)
    {
        var start = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<string[]> Attempt()
        {
            await start.Task;
            return await ChangeStackAsync(owner, 0, 2, 3, 4, CancellationToken.None);
        }
        var attempts = new[] { Attempt(), Attempt() };
        start.SetResult(true);
        if ((await Task.WhenAll(attempts)).Count(result => result != null) != 1)
            throw new InvalidOperationException("Concurrent stack mutation");
    }

    public Task<string[]> StackAsync(WorldCombatHandle player, string[] fields, CancellationToken token)
    {
        static bool Number(string value, out int n) => int.TryParse(value, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out n);
        int? target = null;
        if (fields is [_, "lab_move", _, _, var to, _] && Number(to, out int slot)) target = slot;
        else if (fields is not [_, "lab_delete", _, _, _]) return Task.FromResult<string[]>(null);
        if (!Number(fields[2], out int revision) || !Number(fields[3], out int from) ||
            !Number(fields[^1], out int amount) || actors.ReadCombatant(player) is not { Health: > 0 })
            return Task.FromResult<string[]>(null);
        return ChangeStackAsync(player.Key.Id, revision, from, target, amount, token);
    }

    private async Task<string[]> ChangeStackAsync(long owner, int revision, int from, int? to,
        int amount, CancellationToken token)
    {
        if (revision is < 0 or int.MaxValue || from is < 0 or >= 48 || to is < 0 or >= 48 ||
            from == to || amount is < 1 or > StackLimit) return null;
        using var db = open();
        using var tx = db.Database.BeginTransaction(IsolationLevel.Serializable);
        // The conditional write serializes competing requests before reading either slot.
        // Disposing an uncommitted transaction rolls back the revision as well.
        if (await db.Database.ExecuteSqlCommandAsync(
            "UPDATE dbo.LocalStackVersion SET Revision=Revision+1 WHERE OwnerId=@p0 AND Revision=@p1",
            token, owner, revision) != 1) return null;
        int destination = to ?? -1;
        var slots = await db.ItemInstance.Where(i => i.CharacterId == owner && i.Type == InventoryType.Main &&
            (i.Slot == from || i.Slot == destination)).ToArrayAsync(token);
        var source = slots.SingleOrDefault(i => i.Slot == from);
        var target = to.HasValue ? slots.SingleOrDefault(i => i.Slot == destination) : null;
        if (source == null || source.ItemVNum != Material || source.Amount < amount || source.Amount > StackLimit ||
            (target != null && (target.ItemVNum != Material || target.Amount < 1 || target.Amount > StackLimit - amount)))
            return null;
        int left = source.Amount - amount;
        int total = (target?.Amount ?? 0) + amount;
        if (to.HasValue && target == null && left == 0)
            source.Slot = (short)destination;
        else
        {
            if (left == 0) db.ItemInstance.Remove(source);
            else source.Amount = (byte)left;
            if (target != null) target.Amount = (byte)total;
            else if (to.HasValue)
                db.ItemInstance.Add(new ItemInstance { Id = Guid.NewGuid(), CharacterId = owner,
                    ItemVNum = Material, Type = InventoryType.Main, Slot = (short)destination, Amount = (byte)amount });
        }
        await db.SaveChangesAsync(token);
        token.ThrowIfCancellationRequested();
        tx.Commit();
        string update = left == 0 ? $"{from}.-1.0.0" : $"{from}.{Material}.{left}.0";
        if (to.HasValue) update += $" {destination}.{Material}.{total}.0";
        return new[] { $"ivn 1 {update}", $"lab_rev {revision + 1}" };
    }

    public const short Ring = 704, Potion = 702;
    private const short Finger = (short)EquipmentType.Ring;
    private static int Power(bool worn) => worn ? 15 : 10;

    public async Task<(int Attack, string[] Packets)> SnapshotAsync(long owner, CancellationToken token)
    {
        using var db = open();
        using var tx = db.Database.BeginTransaction(IsolationLevel.Serializable);
        int revision = await db.Database.SqlQuery<int>(
            "SELECT Revision FROM dbo.LocalStackVersion WHERE OwnerId=@p0", owner).SingleOrDefaultAsync(token);
        var rows = await db.ItemInstance.AsNoTracking().Where(i => i.CharacterId == owner &&
            (i.Type == InventoryType.Main || i.Type == InventoryType.Equipment || i.Type == InventoryType.Wear))
            .OrderBy(i => i.Type).ThenBy(i => i.Slot)
            .Select(i => new { i.Type, i.Slot, i.ItemVNum, i.Amount }).ToArrayAsync(token);
        tx.Commit();
        int attack = Power(rows.Any(i => i.Type == InventoryType.Wear && i.Slot == Finger && i.ItemVNum == Ring));
        return (attack, rows.GroupBy(i => i.Type).Select(g => $"ivn {(byte)g.Key} " +
            string.Join(" ", g.Select(i => $"{i.Slot}.{i.ItemVNum}.{i.Amount}.0"))).Append($"lab_rev {revision}").Append($"lab_atk {attack}").ToArray());
    }

    // Only the private fixtures can move. The connection's ordered input loop
    // serializes use with pickup and the session lease excludes a second writer.
    public async Task<string[]> UseAsync(WorldCombatHandle player, string action, CancellationToken token)
    {
        long owner = player.Key.Id;
        bool drink = action == "use", equip = action == "wear";
        var source = drink ? InventoryType.Main : equip ? InventoryType.Equipment : InventoryType.Wear;
        short slot = drink ? (short)1 : equip ? (short)0 : Finger;
        short number = drink ? Potion : Ring;
        using var db = open();
        using var tx = db.Database.BeginTransaction(IsolationLevel.Serializable);
        var item = await db.ItemInstance.SingleOrDefaultAsync(i => i.CharacterId == owner &&
            i.Type == source && i.Slot == slot && i.ItemVNum == number && i.Amount == 1, token);
        if (item == null || actors.ReadCombatant(player) is not { Health: > 0 } view) return null;
        string clear = $"ivn {(byte)source} {slot}.-1.0.0";
        if (drink)
        {
            if (view.Mana >= view.MaxMana) return null;
            db.ItemInstance.Remove(item);
            await db.SaveChangesAsync(token);
            token.ThrowIfCancellationRequested();
            tx.Commit();
            // MP is session-local. Never credit a replacement session or an uncommitted item.
            if (!actors.TryRestorePlayerMana(player, 20)) throw new InvalidOperationException("Expired potion session");
            return new[] { clear };
        }
        var target = equip ? InventoryType.Wear : InventoryType.Equipment;
        short destination = equip ? Finger : (short)0;
        if (await db.ItemInstance.AnyAsync(i => i.CharacterId == owner &&
            i.Type == target && i.Slot == destination, token)) return null;
        item.Type = target;
        item.Slot = destination;
        await db.SaveChangesAsync(token);
        token.ThrowIfCancellationRequested();
        tx.Commit();
        int power = Power(equip);
        if (!actors.TryUpdateCombatStats(player, new(power, 0, 0, 0, WorldDamageKind.Physical, WorldCombatImmunity.None)) ||
            actors.ReadCombatant(player)?.Stats.AttackPower != power) throw new InvalidOperationException("Ring stats");
        return new[] { clear, $"ivn {(byte)target} {destination}.{Ring}.1.0", $"lab_atk {power}" };
    }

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
