using System.Data.Entity;
using NosGm.Core;
using NosGm.Core.Networking.Modern;
using NosGm.DAL;
using NosGm.DAL.EF;
using NosGm.Domain;
using NosGm.World.Runtime;

// One per private Login connection. The runtime handles ordering, permit
// consumption, SQL admission, selection and release. Never accept a password.
internal sealed class LocalCharacterScreen(Func<NosGmContext> open)
{
    private readonly WorldCryptography codec = new();
    private string pendingName;
    private readonly HashSet<byte> listed = new();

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
        var rows = await db.Character.AsNoTracking()
            .Where(c => c.AccountId == accountId && c.State == (byte)CharacterState.Active)
            .OrderBy(c => c.Slot)
            .Select(c => new { c.Slot, c.Name, c.Gender, c.HairStyle, c.HairColor, c.Class,
                c.Level, c.HeroLevel, c.JobLevel }).Take(5).ToArrayAsync(token);

        // The private fixtures have no equipped items or mates.
        string equipment = string.Join(".", Enumerable.Repeat("-1", 8));
        string pets = string.Join(".", Enumerable.Repeat("-1", 26));
        var packets = new List<string> { "clist_start 0" };
        foreach (var c in rows)
        {
            if (c.Slot > 3 || !listed.Add(c.Slot) || string.IsNullOrEmpty(c.Name) ||
                c.Name.Any(ch => ch < '!' || ch > '~'))
            {
                connection.Disconnect();
                return;
            }
            packets.Add($"clist {c.Slot} {c.Name} 0 {(byte)c.Gender} {(byte)c.HairStyle} {(byte)c.HairColor} 0 " +
                $"{c.Class} {c.Level} {c.HeroLevel} {equipment} {c.JobLevel}  1 1 {pets} 0 0");
        }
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
        return listed.Contains(slot) ? slot : null;
    }

    public async ValueTask ConfirmAsync(ModernTcpConnection connection, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!await connection.SendCriticalAsync(codec.Encrypt("OK"))) connection.Disconnect();
    }
}
