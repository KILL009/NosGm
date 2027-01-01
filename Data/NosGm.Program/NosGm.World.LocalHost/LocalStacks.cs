using System.Data;
using System.Data.Entity;
using NosGm.DAL.EF;
using NosGm.Domain;
using NosGm.World.Runtime;

// Only the run-owned LocalDB catalog has this ledger and fixture item.
internal sealed class LocalStacks(Func<NosGmContext> open, WorldMapEntityRuntime actors)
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

    public async Task<string[]> SnapshotAsync(long owner, CancellationToken token)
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
        return rows.GroupBy(i => i.Type).Select(g => $"ivn {(byte)g.Key} " +
            string.Join(" ", g.Select(i => $"{i.Slot}.{i.ItemVNum}.{i.Amount}.0"))).Append($"lab_rev {revision}").ToArray();
    }
}
