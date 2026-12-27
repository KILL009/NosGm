using System.Net;
using System.Text;
using NosGm.Core.Networking.Modern;
using NosGm.DAL;
using NosGm.World.Runtime;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;

// Private lab protocol. The account name is a lookup hint only. The runtime
// resolves SQL ownership and atomically consumes the live World permit.
internal sealed class LocalPolicy(IReadOnlyDictionary<string, long> accounts,
    Func<int, string, bool> allow = null, Action<WorldCharacterBootstrap> verify = null,
    SemaphoreSlim slots = null, bool sqlLogin = false)
    : IModernWorldAdmissionPolicy, IModernWorldMovementPolicy
{
    public byte MovementSpeed => 10;
    private long revision;

    public ValueTask<bool> AcceptParameterAsync(ModernTcpConnection connection, int sessionId,
        ushort initialPacketId, CancellationToken token) =>
        ValueTask.FromResult(sessionId > 0 && connection.NegotiatedWorldSessionId == 0 &&
            IPAddress.IsLoopback(connection.RemoteEndPoint.Address));

    // One policy per socket. Bound expensive admission work independently of
    // the listener cap and release on either successful selection or early EOF.
    private int slotState;
    private void FinishEntry()
    {
        if (slots != null && Interlocked.Exchange(ref slotState, 2) == 1) slots.Release();
    }

    public async ValueTask<WorldEntryDecision> ReadEntryAsync(ModernTcpConnection connection, string frame,
        CancellationToken token)
    {
        if (!frame.StartsWith("0 enter ", StringComparison.Ordinal) || !accounts.ContainsKey(frame[8..]) ||
            (allow != null && !allow(connection.NegotiatedWorldSessionId, frame[8..])))
            return new WorldEntryDecision(WorldEntryAction.Reject);
        if (slots != null)
        {
            if (!await slots.WaitAsync(TimeSpan.FromSeconds(10), token))
                return new WorldEntryDecision(WorldEntryAction.Reject);
            if (Interlocked.CompareExchange(ref slotState, 1, 0) != 0)
            {
                slots.Release();
                return new WorldEntryDecision(WorldEntryAction.Reject);
            }
        }
        return new WorldEntryDecision(WorldEntryAction.Admit, frame[8..]);
    }

    public ValueTask<byte?> ReadCharacterSlotAsync(ModernTcpConnection connection, string frame,
        CancellationToken token) => ValueTask.FromResult<byte?>(frame switch
        {
            "1 select 0" => (byte)0,
            "1 select 1" when sqlLogin => (byte)1,
            "1 select 2" when sqlLogin => (byte)2,
            "1 select 3" when sqlLogin => (byte)3,
            _ => null
        });

    public ValueTask AccountReadyAsync(ModernTcpConnection connection, long accountId, CancellationToken token)
        => ValueTask.CompletedTask;
    public ValueTask CharacterPreparedAsync(ModernTcpConnection connection, WorldCharacterBootstrap bootstrap,
        CancellationToken token)
    {
        FinishEntry();
        verify?.Invoke(bootstrap);
        return ValueTask.CompletedTask;
    }
    public ValueTask ClosedAsync(ModernTcpConnection connection, TcpCloseReason reason, Result releaseResult)
    {
        FinishEntry();
        return ValueTask.CompletedTask;
    }

    public ReadOnlyMemory<byte> EncodeMapUpdate(WorldMapUpdate update)
    {
        var map = update.Map;
        if (map.Revision <= revision || map.MapId != 20001) throw new InvalidOperationException();
        revision = map.Revision;
        var rows = map.Occupants.Select(p => $"{p.CharacterId},{p.X},{p.Y}");
        return Encoding.ASCII.GetBytes($"{update.Change}|{string.Join(";", rows)}\n");
    }
}
