using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using NosGm.Core;
using NosGm.Core.Diagnostics;
using NosGm.Core.Networking.Modern;

internal static class Foundation17Scenarios
{
    private static readonly TimeSpan NormalHandshakeTimeout = TimeSpan.FromSeconds(10);

    public static async Task RunAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        Check(typeof(ModernTcpConnection).Assembly == typeof(InitialWorldFrameBuffer).Assembly &&
            typeof(ModernTcpServer).Assembly == typeof(InitialWorldFrameBuffer).Assembly,
            "real production Core assembly");

        bool publicBindRejected = false;
        try
        {
            await using var forbidden = new ModernTcpServer(new IPEndPoint(IPAddress.Any, 0), false,
                1, 4, 32, NormalHandshakeTimeout, _ => new ProbeSession());
        }
        catch (ArgumentException ex) when (ex.ParamName == "endpoint") { publicBindRejected = true; }
        Check(publicBindRejected, "pilot cannot expose public listener");

        await CheckWorldAndAdmissionAsync(token);
        await CheckOutputAsync(token);
        await CheckHandshakeFailuresAsync(token);
        await CheckSessionFaultAsync(token);
        await CheckConcurrentClientsAsync(token);
        var before = PacketSecurityMonitor.Instance.Capture();
        Check(new ConnectionPacketRateGuard().CheckStreamRead(0).Disconnect,
            "stream guards report forced disconnect even for soft rejection");
        Check(PacketSecurityMonitor.Instance.Capture().Disconnects == before.Disconnects + 1,
            "stream disconnect telemetry");
        Console.WriteLine("[PASS] Foundation 17.0 real loopback sockets, admission, ordered ingress/egress, bounded queues, failure isolation and cleanup.");
    }

    private static async Task CheckWorldAndAdmissionAsync(CancellationToken token)
    {
        var sessions = Channel.CreateUnbounded<ProbeSession>();
        await using var server = NewServer(true, 1, connection =>
        {
            var session = new ProbeSession();
            sessions.Writer.TryWrite(session);
            return session;
        });
        using var client = await ConnectAsync(server, token);
        ProbeSession first = await sessions.Reader.ReadAsync(token);
        ModernTcpConnection connection = await first.Connected.Task.WaitAsync(token);
        var stream = client.GetStream();

        long acceptedBefore = PacketSecurityMonitor.Instance.Capture().TransportAccepted;
        await stream.WriteAsync(new byte[] { 0x41 }, token);
        await WaitUntilAsync(() => PacketSecurityMonitor.Instance.Capture().TransportAccepted > acceptedBefore, token);
        Check(!first.Received.Reader.TryRead(out _), "partial World parameter is not delivered");
        await stream.WriteAsync(new byte[] { 0x52, 0x0E, 0x90, 0x91, 0xFF }, token);
        byte[] initial = await first.Received.Reader.ReadAsync(token);
        Check(initial.SequenceEqual(new byte[] { 0x41, 0x52, 0x0E }), "World parameter delivered before tail");
        await ReadChunksAsync(first, new byte[] { 0x90, 0x91, 0xFF }, token);
        await stream.WriteAsync(new byte[] { 0x22, 0x0E, 0x33 }, token);
        await ReadChunksAsync(first, new byte[] { 0x22, 0x0E, 0x33 }, token);

        using (var excess = new TcpClient(AddressFamily.InterNetwork))
        {
            bool connected = false;
            try
            {
                await excess.ConnectAsync(server.LocalEndPoint.Address, server.LocalEndPoint.Port, token);
                connected = true;
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset ||
                ex.SocketErrorCode == SocketError.ConnectionAborted) { }
            await WaitUntilAsync(() => server.RejectedConnections == 1, token);
            Check(server.ActiveConnections == 1 && !sessions.Reader.TryRead(out _),
                "over-capacity socket rejected without session creation");
            if (connected) await CheckClosedSocketAsync(excess, token);
        }
        client.Close();
        Check(await first.Closed.Task.WaitAsync(token) == TcpCloseReason.PeerClosed, "EOF cleanup");
        await WaitUntilAsync(() => server.ActiveConnections == 0, token);

        using var other = await ConnectAsync(server, token);
        ProbeSession second = await sessions.Reader.ReadAsync(token);
        ModernTcpConnection next = await second.Connected.Task.WaitAsync(token);
        Check(next.Id > connection.Id, "stable monotonic connection ID across reconnect");
        await server.StopAsync().WaitAsync(token);
        Check(await second.Closed.Task.WaitAsync(token) == TcpCloseReason.ServerStopping &&
            first.CloseCount == 1 && second.CloseCount == 1 && server.ActiveConnections == 0,
            "stop closes admitted sessions once and awaits cleanup");
        await server.StopAsync().WaitAsync(token);
        Console.WriteLine("[PASS] Foundation 17 World initial fragment/tail order, reconnect identity, admission cap and stop.");
    }

    private static async Task CheckOutputAsync(CancellationToken token)
    {
        var sessions = Channel.CreateUnbounded<ProbeSession>();
        int created = 0;
        await using var server = new ModernTcpServer(new IPEndPoint(IPAddress.Loopback, 0), false,
            1, 4, 8, NormalHandshakeTimeout, _ =>
            {
                int ordinal = Interlocked.Increment(ref created);
                var session = new ProbeSession(connected: connection =>
                {
                    if (ordinal == 2)
                    {
                        Check(connection.TryQueue(new byte[9]) == TcpQueueResult.CriticalOverflow,
                            "critical overflow fails closed");
                        return;
                    }
                    Check(connection.TryQueue(new byte[9], 5) == TcpQueueResult.DroppedLowPriority, "low overflow is explicit");
                    Check(connection.TryQueue(new byte[] { 1, 2, 3 }, 5) == TcpQueueResult.Queued, "low enqueue");
                    Check(connection.TryQueue(new byte[] { 4, 5, 6 }, 5) == TcpQueueResult.Queued, "second low enqueue");
                    byte[] owned = [7, 8, 9];
                    Check(connection.TryQueue(owned) == TcpQueueResult.Queued, "critical enqueue evicts low queue");
                    Array.Fill(owned, (byte)0);
                    Check(connection.TryQueue(new byte[] { 44 }, 5) == TcpQueueResult.Queued, "low before clear");
                    connection.ClearLowPriorityQueue();
                    Check(connection.TryQueue(new byte[] { 10 }, 5) == TcpQueueResult.Queued, "new low");
                    Check(connection.TryQueue(new byte[] { 11 }) == TcpQueueResult.Queued, "second critical");
                    Check(connection.DroppedLowPriorityPackets == 4, "low drops counted exactly");
                });
                sessions.Writer.TryWrite(session);
                return session;
            });
        using (var client = await ConnectAsync(server, token))
        {
            var first = await sessions.Reader.ReadAsync(token);
            await first.Connected.Task.WaitAsync(token);
            var output = new byte[5];
            await client.GetStream().ReadExactlyAsync(output, token);
            Check(output.SequenceEqual(new byte[] { 7, 8, 9, 11, 10 }), "owned bytes and high/low FIFO order");
            client.Close();
            await first.Closed.Task.WaitAsync(token);
        }
        await WaitUntilAsync(() => server.ActiveConnections == 0, token);
        using (var client = await ConnectAsync(server, token))
        {
            var second = await sessions.Reader.ReadAsync(token);
            Check(await second.Closed.Task.WaitAsync(token) == TcpCloseReason.OutboundOverflow, "critical overflow disconnects");
            Check(second.CloseCount == 1, "overflow cleanup once");
            await CheckClosedSocketAsync(client, token);
        }
        Console.WriteLine("[PASS] Foundation 17 outbound bounded priority queues, owned bytes, low drops and critical overflow.");
    }

    private static async Task CheckHandshakeFailuresAsync(CancellationToken token)
    {
        var sessions = Channel.CreateUnbounded<ProbeSession>();
        await using var server = new ModernTcpServer(new IPEndPoint(IPAddress.Loopback, 0), true,
            1, 8, 16384, TimeSpan.FromSeconds(2), _ =>
            {
                var session = new ProbeSession();
                sessions.Writer.TryWrite(session);
                return session;
            });
        using (var stalled = await ConnectAsync(server, token))
        {
            var first = await sessions.Reader.ReadAsync(token);
            await first.Connected.Task.WaitAsync(token);
            Check(await first.Closed.Task.WaitAsync(token) == TcpCloseReason.HandshakeTimeout,
                "stalled initial parameter closes at deadline");
            Check(!first.Received.Reader.TryRead(out _), "timeout not dispatched");
        }
        await WaitUntilAsync(() => server.ActiveConnections == 0, token);
        using (var oversized = await ConnectAsync(server, token))
        {
            var second = await sessions.Reader.ReadAsync(token);
            await second.Connected.Task.WaitAsync(token);
            long prior = PacketSecurityMonitor.Instance.Capture().OversizedMessages;
            await oversized.GetStream().WriteAsync(new byte[InitialWorldFrameBuffer.MaximumInitialCustomParameterBytes + 1], token);
            Check(await second.Closed.Task.WaitAsync(token) == TcpCloseReason.OversizedHandshake, "oversized aggregate closes");
            Check(!second.Received.Reader.TryRead(out _) &&
                PacketSecurityMonitor.Instance.Capture().OversizedMessages == prior + 1, "oversized telemetry and no dispatch");
        }
        await WaitUntilAsync(() => server.ActiveConnections == 0, token);
        // A fresh valid handshake must still work after both rejections.
        using var valid = await ConnectAsync(server, token);
        var third = await sessions.Reader.ReadAsync(token);
        await third.Connected.Task.WaitAsync(token);
        await valid.GetStream().WriteAsync(new byte[] { 0x41, 0x0E }, token);
        Check((await third.Received.Reader.ReadAsync(token)).SequenceEqual(new byte[] { 0x41, 0x0E }),
            "independent handshake state after failures");
        Console.WriteLine("[PASS] Foundation 17 handshake timeout, oversized rejection and independent next connection.");
    }

    private static async Task CheckSessionFaultAsync(CancellationToken token)
    {
        var sessions = Channel.CreateUnbounded<ProbeSession>();
        int ordinal = 0;
        await using var server = NewServer(true, 1, _ =>
        {
            int number = Interlocked.Increment(ref ordinal);
            var session = new ProbeSession(received: number == 1
                ? (connection, bytes) => throw new InvalidOperationException("Synthetic session failure.")
                : null);
            sessions.Writer.TryWrite(session);
            return session;
        });
        using (var client = await ConnectAsync(server, token))
        {
            var first = await sessions.Reader.ReadAsync(token);
            await first.Connected.Task.WaitAsync(token);
            await client.GetStream().WriteAsync(new byte[] { 0x41, 0x0E, 0x42 }, token);
            Check(await first.Closed.Task.WaitAsync(token) == TcpCloseReason.SessionFault &&
                first.CloseCount == 1, "injected session failure closes only that connection");
        }
        await WaitUntilAsync(() => server.ActiveConnections == 0, token);
        using var next = await ConnectAsync(server, token);
        var second = await sessions.Reader.ReadAsync(token);
        await second.Connected.Task.WaitAsync(token);
        await next.GetStream().WriteAsync(new byte[] { 0x41, 0x0E }, token);
        Check((await second.Received.Reader.ReadAsync(token)).SequenceEqual(new byte[] { 0x41, 0x0E }),
            "listener remains usable after a failed session handler");
        Console.WriteLine("[PASS] Foundation 17 session callback fault isolation and recovery.");
    }

    private static async Task CheckConcurrentClientsAsync(CancellationToken token)
    {
        const int count = 16;
        var ids = new ConcurrentDictionary<long, byte>();
        int closed = 0;
        await using var server = NewServer(false, count, _ => new ProbeSession(
            connected: c => Check(ids.TryAdd(c.Id, 0), "unique concurrent ID"),
            received: (c, bytes) =>
            {
                Check(c.TryQueue(bytes) == TcpQueueResult.Queued, "echo queued");
            },
            closed: () => Interlocked.Increment(ref closed)));

        // Echo arbitrary wire bytes, not full authenticated game sessions.
        await Task.WhenAll(Enumerable.Range(0, count).Select(async index =>
        {
            using var client = await ConnectAsync(server, token);
            byte[] input = Enumerable.Range(0, 64).Select(i => (byte)(i + index)).ToArray();
            var stream = client.GetStream();
            await stream.WriteAsync(input, token);
            var output = new byte[input.Length];
            await stream.ReadExactlyAsync(output, token);
            Check(output.SequenceEqual(input), "no cross-socket bytes");
        }));
        await WaitUntilAsync(() => closed == count && server.ActiveConnections == 0, token);
        Check(ids.Count == count && server.RejectedConnections == 0, "all concurrent clients served");
        Console.WriteLine("[PASS] Foundation 17 sixteen concurrent synthetic TCP clients and exactly-once cleanup.");
    }

    private static ModernTcpServer NewServer(bool world, int capacity, Func<ModernTcpConnection, IModernTcpSession> factory) =>
        new(new IPEndPoint(IPAddress.Loopback, 0), world, capacity, 64, 256 * 1024, NormalHandshakeTimeout, factory);

    private static async Task<TcpClient> ConnectAsync(ModernTcpServer server, CancellationToken token)
    {
        var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        try
        {
            await client.ConnectAsync(server.LocalEndPoint.Address, server.LocalEndPoint.Port, token);
            return client;
        }
        catch { client.Dispose(); throw; }
    }

    private static async Task ReadChunksAsync(ProbeSession session, byte[] expected, CancellationToken token)
    {
        var collected = new List<byte>();
        while (collected.Count < expected.Length)
            collected.AddRange(await session.Received.Reader.ReadAsync(token));
        Check(collected.SequenceEqual(expected), "raw ordered bytes preserved regardless of socket chunk boundaries");
    }

    internal static async Task CheckClosedSocketAsync(TcpClient client, CancellationToken token)
    {
        try
        {
            int count = await client.GetStream().ReadAsync(new byte[1], token);
            Check(count == 0, "rejected socket has no readable data");
        }
        catch (IOException ex) when (ex.InnerException is SocketException socket &&
            (socket.SocketErrorCode == SocketError.ConnectionReset || socket.SocketErrorCode == SocketError.ConnectionAborted))
        {
            // OS may signal RST instead of EOF when the server rejects a client.
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken token)
    {
        while (!condition()) await Task.Delay(10, token);
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException("Foundation 17 regression: " + description);
    }

    private sealed class ProbeSession(
        Action<ModernTcpConnection> connected = null,
        Action<ModernTcpConnection, ReadOnlyMemory<byte>> received = null,
        Action closed = null) : IModernTcpSession
    {
        public TaskCompletionSource<ModernTcpConnection> Connected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<TcpCloseReason> Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Channel<byte[]> Received { get; } = Channel.CreateUnbounded<byte[]>();
        public int CloseCount;

        public ValueTask OnConnectedAsync(ModernTcpConnection connection, CancellationToken cancellationToken)
        {
            connected?.Invoke(connection);
            Connected.TrySetResult(connection);
            return ValueTask.CompletedTask;
        }

        public ValueTask OnBytesAsync(ModernTcpConnection connection, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
        {
            if (received != null) received(connection, bytes);
            else Received.Writer.TryWrite(bytes.ToArray());
            return ValueTask.CompletedTask;
        }

        public ValueTask OnClosedAsync(ModernTcpConnection connection, TcpCloseReason reason)
        {
            Interlocked.Increment(ref CloseCount);
            closed?.Invoke();
            Closed.TrySetResult(reason);
            return ValueTask.CompletedTask;
        }
    }
}
