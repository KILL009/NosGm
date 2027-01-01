using System.Net;
using System.Text;
using NosGm.Core.Networking.Modern;
using NosGm.DAL;
using NosGm.World.Runtime;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;

// Private lab protocol. The account name is a lookup hint only. The runtime
// resolves SQL ownership and atomically consumes the live World permit.
internal class LocalPolicy(IReadOnlyDictionary<string, long> accounts,
    Func<int, string, bool> allow = null, Action<WorldCharacterBootstrap> verify = null,
    SemaphoreSlim slots = null, LocalCharacterScreen screen = null)
    : IModernWorldAdmissionPolicy, IModernWorldMovementPolicy
{
    protected LocalMapPackets Packets => screen?.MapPackets;
    public IModernWorldGameStart GameStart => screen;
    public byte MovementSpeed => 10;
    private long revision;

    public ValueTask<bool> AcceptParameterAsync(ModernTcpConnection connection, int sessionId,
        ushort initialPacketId, CancellationToken token) =>
        ValueTask.FromResult(sessionId > 0 && (screen == null || initialPacketId == 0) &&
            connection.NegotiatedWorldSessionId == 0 &&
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
        if (screen != null) return screen.ReadEntry(frame, accounts);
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
        CancellationToken token) => ValueTask.FromResult<byte?>(screen != null
            ? screen.Select(frame) : frame == "1 select 0" ? (byte)0 : null);

    public ValueTask AccountReadyAsync(ModernTcpConnection connection, long accountId, CancellationToken token)
        => screen?.ShowAsync(connection, accountId, token) ?? ValueTask.CompletedTask;
    public ValueTask CharacterPreparedAsync(ModernTcpConnection connection, WorldCharacterBootstrap bootstrap,
        CancellationToken token)
    {
        FinishEntry();
        verify?.Invoke(bootstrap);
        return screen?.ConfirmAsync(connection, bootstrap, token) ?? ValueTask.CompletedTask;
    }
    public ValueTask ClosedAsync(ModernTcpConnection connection, TcpCloseReason reason, Result releaseResult)
    {
        FinishEntry();
        return screen == null ? ValueTask.CompletedTask : screen.MapPackets.LeaveAsync();
    }

    public ReadOnlyMemory<byte> EncodeMapUpdate(WorldMapUpdate update)
    {
        var map = update.Map;
        if (map.Revision <= revision || map.MapId != 20001) throw new InvalidOperationException();
        revision = map.Revision;
        if (screen != null) return screen.MapPackets.Encode(update, MovementSpeed);
        var rows = map.Occupants.Select(p => $"{p.CharacterId},{p.X},{p.Y}");
        return Encoding.ASCII.GetBytes($"{update.Change}|{string.Join(";", rows)}\n");
    }
}

// Opt in only for the private Login route. Other policies receive player updates alone.
internal sealed class LocalEntityPolicy(IReadOnlyDictionary<string, long> accounts,
    LocalCharacterScreen screen, WorldMapEntityRuntime actors)
    : LocalPolicy(accounts, screen: screen), IModernCombatInput, IModernInventoryInput, IModernChatInput
{
    public ValueTask<bool> InventoryAsync(ModernTcpConnection connection, string frame, CancellationToken token) =>
        Packets.InventoryAsync(connection, frame, token);
    public ValueTask<bool> ChatAsync(string frame, CancellationToken token) =>
        Packets.ChatAsync(frame, token);
    public bool TryAttack(string orderedFrame) => Packets.TryAttack(orderedFrame);
    public bool SuppressUnchangedEntities => true;
    public WorldMapEntityRuntime ResolveEntityRuntime(WorldMapDefinition map) =>
        actors.MapId == map.MapId ? actors : null;
}
