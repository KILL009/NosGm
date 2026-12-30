using System.Data.Entity;
using NosGm.Core;
using NosGm.Core.Networking.Modern;
using NosGm.DAL;
using NosGm.DAL.EF;
using NosGm.Domain;
using NosGm.World.Runtime;

// One per private Login connection. The runtime handles ordering, permit
// consumption, SQL admission, selection and release. Never accept a password.
internal sealed class LocalCharacterScreen(Func<NosGmContext> open, LocalMapPackets mapPackets) : IModernWorldGameStart
{
    private readonly WorldCryptography codec = new();
    public LocalMapPackets MapPackets { get; } = mapPackets;
    private readonly Dictionary<byte, LocalPlayerView> views = new();
    private string pendingName;
    private readonly Dictionary<byte, (long Id, string Name, string Appearance, short Compliment)> listed = new();

    public WorldEntryDecision ReadEntry(string frame, IReadOnlyDictionary<string, long> accounts)
    {
        if (pendingName == null)
        {
            if (!frame.StartsWith("1 ", StringComparison.Ordinal) || !accounts.ContainsKey(frame[2..]))
                return new(WorldEntryAction.Reject);
            pendingName = frame[2..];
            return new(WorldEntryAction.NeedMore);
        }
        string name = pendingName;
        pendingName = null;
        return frame == "2 0 0 thisisgfmode"
            ? new(WorldEntryAction.Admit, name)
            : new(WorldEntryAction.Reject);
    }

    public async ValueTask ShowAsync(ModernTcpConnection connection, long accountId, CancellationToken token)
    {
        // Account id comes exclusively from the completed World admission.
        using var db = open();
        using var transaction = db.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
        var rows = await db.Character.AsNoTracking()
            .Where(c => c.AccountId == accountId && c.State == (byte)CharacterState.Active)
            .OrderBy(c => c.Slot)
            .Select(c => new { c.CharacterId, c.Slot, c.Name, c.Compliment, c.Gender, c.HairStyle, c.HairColor, c.Class,
                c.Level, c.HeroLevel, c.JobLevel }).Take(5).ToArrayAsync(token);

        var packets = new List<string> { "clist_start 0" };
        foreach (var c in rows)
        {
            string appearance = $"{(byte)c.Gender} {(byte)c.HairStyle} {(byte)c.HairColor}";
            if (c.Slot > 3 || !listed.TryAdd(c.Slot, (c.CharacterId, c.Name, appearance, c.Compliment)) ||
                string.IsNullOrEmpty(c.Name) || c.Name.Any(ch => ch < '!' || ch > '~'))
            {
                connection.Disconnect();
                return;
            }

            // At most four owned characters. Never include bag or warehouse items.
            var worn = await db.ItemInstance.AsNoTracking()
                .Where(i => i.CharacterId == c.CharacterId && i.Type == InventoryType.Wear)
                .Select(i => new { i.ItemVNum, i.Item.EquipmentSlot, i.Item.IsColored, i.Design, i.Upgrade, i.Rare })
                .Take(19).ToArrayAsync(token);
            if (worn.Length > 18 || worn.Select(i => i.EquipmentSlot).Distinct().Count() != worn.Length)
            {
                connection.Disconnect();
                return;
            }
            var gear = worn.ToDictionary(i => i.EquipmentSlot);
            int ItemAt(EquipmentType slot) => gear.TryGetValue(slot, out var item) ? item.ItemVNum : -1;
            int skin = ItemAt(EquipmentType.WeaponSkin);
            string equipment = string.Join(".", new[] { ItemAt(EquipmentType.Hat), ItemAt(EquipmentType.Armor),
                skin >= 0 ? skin : ItemAt(EquipmentType.MainWeapon), ItemAt(EquipmentType.SecondaryWeapon),
                ItemAt(EquipmentType.Mask), ItemAt(EquipmentType.Fairy), ItemAt(EquipmentType.CostumeSuit),
                ItemAt(EquipmentType.CostumeHat) });
            int dye = gear.TryGetValue(EquipmentType.Hat, out var hat) && hat.IsColored ? hat.Design : 0;
            // Unlike clist, in carries both the actual weapon and its skin.
            string wornSlots = string.Join(".", new[] { ItemAt(EquipmentType.Hat), ItemAt(EquipmentType.Armor),
                ItemAt(EquipmentType.MainWeapon), ItemAt(EquipmentType.SecondaryWeapon), ItemAt(EquipmentType.Mask),
                ItemAt(EquipmentType.Fairy), ItemAt(EquipmentType.CostumeSuit), ItemAt(EquipmentType.CostumeHat),
                skin, ItemAt(EquipmentType.Wings), ItemAt(EquipmentType.Orb) });
            string Upgrade(EquipmentType slot) => gear.TryGetValue(slot, out var item)
                ? $"{item.Upgrade}{item.Rare}" : "00";
            int color = hat?.IsColored == true ? dye : (byte)c.HairColor;
            views.Add(c.Slot, new LocalPlayerView(c.Name, $"{(byte)c.Gender} {(byte)c.HairStyle} {color} {c.Class}",
                wornSlots, $"{Upgrade(EquipmentType.MainWeapon)} {Upgrade(EquipmentType.Armor)}",
                c.Level, c.HeroLevel, c.Compliment));
            var mates = await db.Mate.AsNoTracking().Where(m => m.CharacterId == c.CharacterId)
                .OrderBy(m => m.MateId).Select(m => new { m.Skin, m.NpcMonsterVNum }).Take(26).ToArrayAsync(token);
            string pets = string.Join(".", mates.Select(m => $"{m.Skin}.{m.NpcMonsterVNum}")
                .Concat(Enumerable.Repeat("-1", 26 - mates.Length)));
            packets.Add($"clist {c.Slot} {c.Name} 0 {appearance} 0 " +
                $"{c.Class} {c.Level} {c.HeroLevel} {equipment} {c.JobLevel}  1 1 {pets} {dye} 0");
        }
        transaction.Commit();
        packets.Add("clist_end");
        token.ThrowIfCancellationRequested();
        if (!await connection.SendCriticalAsync(packets.SelectMany(p => codec.Encrypt(p)).ToArray()))
            connection.Disconnect();
    }

    public byte? Select(string frame)
    {
        if (frame.Length != 10 || !frame.StartsWith("3 select ", StringComparison.Ordinal) ||
            frame[^1] is < '0' or > '3') return null;
        byte slot = (byte)(frame[^1] - '0');
        return listed.ContainsKey(slot) ? slot : null;
    }

    public bool AcceptStart(string packet) => packet == "4 game_start";

    public async ValueTask InitializeAsync(ModernTcpConnection connection, WorldCharacterBootstrap character,
        CancellationToken token)
    {
        if (!listed.TryGetValue(character.Slot, out var row) || row.Id != character.CharacterId ||
            row.Name != character.Name)
        {
            connection.Disconnect();
            return;
        }
        var inventory = await MapPackets.ActivateAsync(character, connection, token);
        // Ordinary base-map fixtures, with no family, transformation or friends.
        string[] packets =
        {
            $"c_info {character.Name} - -1 -1 - {character.CharacterId} 0 {row.Appearance} {character.Class} " +
                $"1 {row.Compliment} 0 0 0 0 0 0 -1",
            $"at {character.CharacterId} {character.Map.GridMapId} {character.MapX} {character.MapY} 0 0 {character.Map.Music} 2 -1",
            $"c_map 0 {character.MapId} 0"
        };
        token.ThrowIfCancellationRequested();
        if (!await connection.SendCriticalAsync(packets.Concat(inventory).SelectMany(p => codec.Encrypt(p)).ToArray()))
            connection.Disconnect();
        else if (!token.IsCancellationRequested)
            MapPackets.JoinChat(connection, character.MapId);
    }

    public async ValueTask ConfirmAsync(ModernTcpConnection connection, WorldCharacterBootstrap character,
        CancellationToken token)
    {
        if (!listed.TryGetValue(character.Slot, out var row) || row.Id != character.CharacterId ||
            row.Name != character.Name)
        {
            connection.Disconnect();
            return;
        }
        MapPackets.Prepare(character.CharacterId, views[character.Slot]);
        token.ThrowIfCancellationRequested();
        if (!await connection.SendCriticalAsync(codec.Encrypt("OK"))) connection.Disconnect();
    }
}
