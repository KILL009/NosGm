using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using NosGm.Core;
using NosGm.Core.Diagnostics;
using NosGM.PacketInspector;
using NosGm.Core.Networking.Modern;
using static SyntheticWorldFrames;

internal static class Foundation18Scenarios
{
    public static async Task RunAsync()
    {
        int last = 65534;
        Check(WorldPacketSequence.TryAdvance(ref last, "65535", out _, out _) && last == 65535,
            "legacy/shared sequence reaches maximum");
        Check(WorldPacketSequence.TryAdvance(ref last, "0", out _, out _) && last == 0,
            "sequence wraps at ushort maximum");
        foreach (string bad in new[] { "0", "2", "-1", "65536", "", "invalid" })
            Check(!WorldPacketSequence.TryAdvance(ref last, bad, out _, out int expected) &&
                last == 0 && expected == 1, "bad sequence never mutates state");
        Check(WorldPacketSequence.TryAdvance(ref last, "1", out _, out _) && last == 1,
            "expected packet advances after rejected attempts");

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        Check(typeof(ModernWorldIngressSession).Assembly == typeof(WorldCryptography).Assembly &&
            typeof(WorldPacketSequence).Assembly == typeof(WorldCryptography).Assembly,
            "production Core assembly");

        // No real accounts, tickets, gameplay handler or credentials. Exercise
        // the existing decoder with synthetic ASCII and all four transform modes.
        foreach (int sessionId in new[] { 1, 65, 129, 193 })
            await OrderedFramesAsync(sessionId, token);
        await RejectedFramesAsync(token);
        await RejectedParameterAsync(token);
        await WrongModeAsync(token);
        Console.WriteLine("[PASS] Foundation 18.0 production World crypto, bounded framed socket ingress, shared sequence, rejection and cleanup.");
    }

    private static async Task OrderedFramesAsync(int sessionId, CancellationToken token)
    {
        var owner = new Probe();
        var trace = new PacketTrace();
        await using var server = NewServer(owner, trace);
        using var client = await ConnectAsync(server, token);
        var stream = client.GetStream();
        byte[] parameter = ParameterFrame($"65535 {sessionId}");
        byte[] first = PacketFrame("0 synthetic-one", sessionId);
        byte[] second = PacketFrame("1 synthetic-two", sessionId);
        byte[] third = PacketFrame("2 synthetic-three", sessionId);
        await stream.WriteAsync(parameter.AsMemory(0, 1), token);
        await stream.WriteAsync(parameter[1..].Concat(first[..2]).ToArray(), token);
        Check(await owner.Parameter.Task.WaitAsync(token) == (sessionId, (ushort)65535), "decoded parameter");
        await stream.WriteAsync(first[2..].Concat(second).Concat(third[..1]).ToArray(), token);
        Check(await owner.Packets.Reader.ReadAsync(token) == "0 synthetic-one", "fragmented first frame");
        Check(await owner.Packets.Reader.ReadAsync(token) == "1 synthetic-two", "coalesced next frame");
        Check(!owner.Packets.Reader.TryRead(out _), "no partial frame delivered");
        await stream.WriteAsync(third[1..], token);
        Check(await owner.Packets.Reader.ReadAsync(token) == "2 synthetic-three", "tail completes next frame");

        // Exact existing 4096 byte boundary, including the encrypted delimiter.
        string maximum = "3 " + new string('x', 4059);
        byte[] maxFrame = PacketFrame(maximum, sessionId);
        Check(maxFrame.Length == ModernWorldIngressSession.MaximumFrameBytes, "exact-size fixture");
        await stream.WriteAsync(maxFrame.AsMemory(0, 1024), token);
        await stream.WriteAsync(maxFrame.AsMemory(1024), token);
        Check(await owner.Packets.Reader.ReadAsync(token) == maximum, "exact capacity frame accepted");
        Check(!owner.Packets.Reader.TryRead(out _), "no duplicate delivery");
        client.Close();
        Check(await owner.Closed.Task.WaitAsync(token) == TcpCloseReason.PeerClosed &&
            owner.CloseCount == 1, "one cleanup on peer EOF");
        var sample = trace.Capture();
        Check(sample.Frames == 5 && sample.BytesIn == parameter.Length + first.Length + second.Length +
            third.Length + maxFrame.Length && sample.Events[0].Kind == "Parameter" &&
            sample.Events.Skip(1).All(e => e.Kind == "Other"), "framed counts, no untrusted opcode");
    }

    private static async Task RejectedFramesAsync(CancellationToken token)
    {
        var before = PacketSecurityMonitor.Instance.Capture();
        var trace = new PacketTrace();
        foreach (string bad in new[] { "0 duplicate", "2 skip", "bad invalid", "1 " })
        {
            var owner = new Probe();
            await using var server = NewServer(owner, trace);
            using var client = await ConnectAsync(server, token);
            var stream = client.GetStream();
            await stream.WriteAsync(ParameterFrame("65535 1").Concat(PacketFrame("0 accepted", 1)).ToArray(), token);
            Check(await owner.Packets.Reader.ReadAsync(token) == "0 accepted", "valid packet before rejection");
            await stream.WriteAsync(PacketFrame(bad, 1).Concat(PacketFrame("1 never-delivered", 1)).ToArray(), token);
            Check(await owner.Closed.Task.WaitAsync(token) == TcpCloseReason.InvalidWorldPacket,
                "invalid packet closes connection");
            Check(!owner.Packets.Reader.TryRead(out _) && owner.CloseCount == 1,
                "rejected frame/tail never reaches owner");
        }
        {
            var owner = new Probe();
            await using var server = NewServer(owner, trace);
            using var client = await ConnectAsync(server, token);
            var stream = client.GetStream();
            await stream.WriteAsync(ParameterFrame("0 1"), token);
            await owner.Parameter.Task.WaitAsync(token);
            // Wire byte zero is not the separator in transform mode zero for session 1.
            var noDelimiter = new byte[ModernWorldIngressSession.MaximumFrameBytes];
            await stream.WriteAsync(noDelimiter, token);
            Check(await owner.Closed.Task.WaitAsync(token) == TcpCloseReason.OversizedWorldPacket &&
                !owner.Packets.Reader.TryRead(out _), "full unterminated frame fails closed");
        }
        var after = PacketSecurityMonitor.Instance.Capture();
        Check(trace.Capture().Alerts == 5 && trace.Capture().Frames == 9, "rejected frames only raise alerts");
        Check(after.TransportBlocked - before.TransportBlocked == 5 &&
            after.Disconnects - before.Disconnects == 5 &&
            after.OversizedMessages - before.OversizedMessages == 1,
            "actual rejection and size metrics");
    }

    private static async Task RejectedParameterAsync(CancellationToken token)
    {
        foreach (bool rejectByOwner in new[] { false, true })
        {
            var owner = new Probe(allowParameter: !rejectByOwner);
            await using var server = NewServer(owner);
            using var client = await ConnectAsync(server, token);
            await client.GetStream().WriteAsync(ParameterFrame(rejectByOwner ? "0 1" : "0 0")
                .Concat(PacketFrame("1 must-not-dispatch", 1)).ToArray(), token);
            Check(await owner.Closed.Task.WaitAsync(token) ==
                (rejectByOwner ? TcpCloseReason.Requested : TcpCloseReason.InvalidWorldPacket),
                "invalid or owner-denied parameter cannot reach later ingress");
            Check(owner.Parameter.Task.IsCompleted == rejectByOwner && !owner.Packets.Reader.TryRead(out _) &&
                owner.CloseCount == 1, "no packet dispatched on denied parameter");
        }
    }

    private static async Task WrongModeAsync(CancellationToken token)
    {
        var owner = new Probe();
        await using var server = new ModernTcpServer(new IPEndPoint(IPAddress.Loopback, 0), false,
            1, 8, 8192, TimeSpan.FromSeconds(10), _ => new ModernWorldIngressSession(owner));
        using var client = await ConnectAsync(server, token);
        Check(await owner.Closed.Task.WaitAsync(token) == TcpCloseReason.SessionFault &&
            !owner.Parameter.Task.IsCompleted && !owner.Packets.Reader.TryRead(out _),
            "World adapter rejects non-World listener");
    }

    private static ModernTcpServer NewServer(Probe owner, PacketTrace trace = null) =>
        new(new IPEndPoint(IPAddress.Loopback, 0), true, 1, 8, 8192,
            TimeSpan.FromSeconds(10), _ => new ModernWorldIngressSession(owner), trace);

    private static async Task<TcpClient> ConnectAsync(ModernTcpServer server, CancellationToken token)
    {
        var client = new TcpClient(AddressFamily.InterNetwork);
        try
        {
            await client.ConnectAsync(server.LocalEndPoint.Address, server.LocalEndPoint.Port, token);
            return client;
        }
        catch { client.Dispose(); throw; }
    }

    private sealed class Probe(bool allowParameter = true) : IModernWorldIngress
    {
        public TaskCompletionSource<(int, ushort)> Parameter { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Channel<string> Packets { get; } = Channel.CreateUnbounded<string>();
        public TaskCompletionSource<TcpCloseReason> Closed { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int CloseCount;

        public ValueTask<bool> OnParameterAsync(ModernTcpConnection connection, int sessionId,
            ushort initialPacketId, CancellationToken cancellationToken)
        {
            Check(connection.NegotiatedWorldSessionId == 0,
                "connection does not publish a session before owner accepts the parameter");
            var endpointCopy = connection.RemoteEndPoint;
            endpointCopy.Address = IPAddress.Any;
            Check(IPAddress.IsLoopback(connection.RemoteEndPoint.Address),
                "mutable endpoint copy cannot replace original socket peer");
            Parameter.TrySetResult((sessionId, initialPacketId));
            return ValueTask.FromResult(allowParameter);
        }

        public ValueTask OnPacketAsync(ModernTcpConnection connection, string packet, CancellationToken cancellationToken)
        {
            Check(Parameter.Task.IsCompletedSuccessfully &&
                connection.NegotiatedWorldSessionId == Parameter.Task.Result.Item1,
                "complete decoded packet belongs to the negotiated connection session");
            Packets.Writer.TryWrite(packet);
            return ValueTask.CompletedTask;
        }

        public ValueTask OnClosedAsync(ModernTcpConnection connection, TcpCloseReason reason)
        {
            if (!allowParameter || !Parameter.Task.IsCompleted)
                Check(connection.NegotiatedWorldSessionId == 0,
                    "rejected negotiation never publishes a session");
            Interlocked.Increment(ref CloseCount);
            Closed.TrySetResult(reason);
            return ValueTask.CompletedTask;
        }
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException("Foundation 18.0 regression: " + description);
    }
}
