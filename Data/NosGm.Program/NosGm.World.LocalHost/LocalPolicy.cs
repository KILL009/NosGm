using System.Net;
using System.Text;
using NosGm.Core.Networking.Modern;
using NosGm.DAL;
using NosGm.World.Runtime;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;

// Private lab protocol. The account name is a lookup hint only. The runtime
// resolves SQL ownership and atomically consumes the live World permit.
internal sealed class LocalPolicy(IReadOnlyDictionary<string, long> accounts,
    Func<int, string, bool> allow = null, Action<WorldCharacterBootstrap> verify = null)
    : IModernWorldAdmissionPolicy, IModernWorldMovementPolicy
{
    public byte MovementSpeed => 10;
    private long revision;

    public ValueTask<bool> AcceptParameterAsync(ModernTcpConnection connection, int sessionId,
        ushort initialPacketId, CancellationToken token) =>
        ValueTask.FromResult(sessionId > 0 && connection.NegotiatedWorldSessionId == 0 &&
            IPAddress.IsLoopback(connection.RemoteEndPoint.Address));

    public ValueTask<WorldEntryDecision> ReadEntryAsync(ModernTcpConnection connection, string frame,
        CancellationToken token) => ValueTask.FromResult(
            frame.StartsWith("0 enter ", StringComparison.Ordinal) && accounts.ContainsKey(frame[8..]) &&
            (allow == null || allow(connection.NegotiatedWorldSessionId, frame[8..]))
                ? new WorldEntryDecision(WorldEntryAction.Admit, frame[8..])
                : new WorldEntryDecision(WorldEntryAction.Reject));

    public ValueTask<byte?> ReadCharacterSlotAsync(ModernTcpConnection connection, string frame,
        CancellationToken token) => ValueTask.FromResult<byte?>(frame == "1 select 0" ? (byte)0 : null);

    public ValueTask AccountReadyAsync(ModernTcpConnection connection, long accountId, CancellationToken token)
        => ValueTask.CompletedTask;
    public ValueTask CharacterPreparedAsync(ModernTcpConnection connection, WorldCharacterBootstrap bootstrap,
        CancellationToken token)
    {
        verify?.Invoke(bootstrap);
        return ValueTask.CompletedTask;
    }
    public ValueTask ClosedAsync(ModernTcpConnection connection, TcpCloseReason reason, Result releaseResult)
        => ValueTask.CompletedTask;

    public ReadOnlyMemory<byte> EncodeMapUpdate(WorldMapUpdate update)
    {
        var map = update.Map;
        if (map.Revision <= revision || map.MapId != 20001) throw new InvalidOperationException();
        revision = map.Revision;
        var rows = map.Occupants.Select(p => $"{p.CharacterId},{p.X},{p.Y}");
        return Encoding.ASCII.GetBytes($"{update.Change}|{string.Join(";", rows)}\n");
    }
}
