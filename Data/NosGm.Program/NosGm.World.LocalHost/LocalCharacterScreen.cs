using System.Data.Entity;
using NosGm.Core;
using NosGm.Core.Networking.Modern;
using NosGm.DAL;
using NosGm.DAL.EF;
using NosGm.Domain;
using NosGm.World.Runtime;

// One per private Login connection. The runtime handles ordering, permit
// consumption, SQL admission, selection and release. Never accept a password.
internal sealed class LocalCharacterScreen(Func<NosGmContext> open) : IModernWorldGameStart
{
    private readonly WorldCryptography codec = new();
    public ReadOnlyMemory<byte> EncodePositions(string positions) => codec.Encrypt(positions);
    private string pendingName;
    private readonly Dictionary<byte, (long Id, string Name)> listed = new();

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
            .Select(c => new { c.CharacterId, c.Slot, c.Name }).Take(5).ToArrayAsync(token);
        foreach (var c in rows)
        {
            if (c.Slot > 3 || !listed.TryAdd(c.Slot, (c.CharacterId, c.Name)) ||
                string.IsNullOrEmpty(c.Name) || c.Name.Any(ch => ch < '!' || ch > '~' || ch == ';' || ch == ','))
            {
                connection.Disconnect();
                return;
            }
        }
        string slots = string.Join(";", rows.Select(c => $"{c.Slot},{c.Name}"));
        token.ThrowIfCancellationRequested();
        if (!await connection.SendCriticalAsync(codec.Encrypt($"Slots|{slots}")))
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

    public ValueTask InitializeAsync(ModernTcpConnection connection, WorldCharacterBootstrap character,
        CancellationToken token) => ReplyAsync(connection, character,
            $"Position|{character.CharacterId},{character.MapId},{character.MapX},{character.MapY}", token);

    public ValueTask ConfirmAsync(ModernTcpConnection connection, WorldCharacterBootstrap character,
        CancellationToken token) => ReplyAsync(connection, character, "OK", token);

    private async ValueTask ReplyAsync(ModernTcpConnection connection, WorldCharacterBootstrap character,
        string reply, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!listed.TryGetValue(character.Slot, out var row) || row.Id != character.CharacterId ||
            row.Name != character.Name || !await connection.SendCriticalAsync(codec.Encrypt(reply)))
            connection.Disconnect();
    }
}
