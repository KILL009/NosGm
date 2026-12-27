using System.Net;
using System.Net.Sockets;
using NosGM.LoadTest;
using NosGM.PacketInspector;
using NosGm.Core;
using NosGm.Core.Networking.Modern;
using NosGm.Master.Library.Client;

internal static class LoginIngressScenarios
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException("Login frame: " + label);
    }

    internal static async Task RunAsync()
    {
        var installation = Guid.NewGuid();
        string code = Guid.NewGuid().ToString("D");
        string raw = $"NoS0577 {code}  {installation:D} 0123ABCD 5\v0.9.3.3256 0 {new string('A', 32)}";
        byte[] packet = NosTaleLoginCodec.EncodeClientPacket(raw);
        Check(typeof(ModernLoginFrame).Assembly == typeof(ModernWorldPermitAdmission).Assembly,
            "production assembly");
        foreach (string header in new[] { "NoS0576", "NoS0577" })
        {
            string request = raw.Replace("NoS0577", header);
            byte[] bytes = NosTaleLoginCodec.EncodeClientPacket(request);
            for (int i = 1; i < bytes.Length; i++)
            {
                var frame = new ModernLoginFrame();
                Check(frame.Append(bytes.AsMemory(0, i), out _) == LoginFrameStatus.Pending, "partial");
                Check(frame.Append(bytes.AsMemory(i), out var payload) == LoginFrameStatus.Complete &&
                    payload.InstallationId == installation && payload.AuthToken == code &&
                    payload.CountryId == 5 && payload.Header == header, "split");
                Check(frame.Append(bytes, out _) == LoginFrameStatus.Rejected, "second request");
            }
            foreach (string suffix in new[] { "\0", "\r", "\n" })
                Check(Parse(request + suffix) == LoginFrameStatus.Complete, "single terminator");
        }
        foreach (string bad in new[] { raw + raw, raw + "\0\0", raw + "X", raw[..^1] + "G",
            raw.Replace("NoS0577", "NoS0575"), raw.Replace("NoS0577", "NoS0578"),
            raw.Replace("NoS0577", "nos0576"), raw.Replace("5\v", "5\t"), raw.Replace("  ", "   ") })
            Check(Parse(bad) == LoginFrameStatus.Rejected, "invalid or ambiguous frame");
        // Keep the synthetic hex ticket even-length at the exact byte limit.
        string wide = raw.Replace("3256 0 ", "13256 0 ");
        string full = wide.Replace(code, new string('B', ModernLoginFrame.Capacity - wide.Length + code.Length));
        Check(Parse(full) == LoginFrameStatus.Complete && Parse(full + "0") == LoginFrameStatus.Rejected,
            "bounded size");
        Check(Parse("NoS0577 " + new string('A', ModernLoginFrame.Capacity - 8)) == LoginFrameStatus.Rejected,
            "missing tail at limit");

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        int calls = 0;
        var trace = new PacketTrace();
        var sent = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var overflow = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ModernTcpServer Serve(TimeSpan timeout, int capacity) =>
            new(new IPEndPoint(IPAddress.Loopback, 0), false, 4, 2, capacity, timeout,
                _ => new ModernLoginSession(timeout, async (connection, _, _) =>
                {
                    Interlocked.Increment(ref calls);
                    var reply = new LoginCryptography().Encrypt("NsTeST  5 test");
                    bool result = await connection.SendCriticalAsync(reply);
                    (capacity > 1 ? sent : overflow).TrySetResult(result);
                }), trace);
        await using (var server = Serve(TimeSpan.FromSeconds(8), 256))
        {
            using var peer = new TcpClient(AddressFamily.InterNetwork);
            await peer.ConnectAsync(server.LocalEndPoint.Address, server.LocalEndPoint.Port, ct);
            var stream = peer.GetStream();
            await stream.WriteAsync(packet.AsMemory(0, 9), ct);
            await stream.WriteAsync(packet.AsMemory(9), ct);
            var reply = new byte["NsTeST  5 test".Length + 1];
            await stream.ReadExactlyAsync(reply, ct);
            Check(await sent.Task.WaitAsync(ct) && NosTaleLoginCodec.DecodeServerPacket(reply) == "NsTeST  5 test",
                "critical reply");
        }
        await using (var server = Serve(TimeSpan.FromSeconds(8), 1))
        {
            using var peer = new TcpClient(AddressFamily.InterNetwork);
            await peer.ConnectAsync(server.LocalEndPoint.Address, server.LocalEndPoint.Port, ct);
            await peer.GetStream().WriteAsync(packet, ct);
            Check(!await overflow.Task.WaitAsync(ct), "overflow is not a successful send");
        }
        await using (var server = Serve(TimeSpan.FromMilliseconds(500), 256))
        {
            using var peer = new TcpClient(AddressFamily.InterNetwork);
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            await peer.ConnectAsync(server.LocalEndPoint.Address, server.LocalEndPoint.Port, ct);
            await peer.GetStream().WriteAsync(packet.AsMemory(0, 20), ct);
            // Windows may return WSAECONNRESET rather than EOF when the
            // absolute deadline closes a socket with a pending ReceiveAsync.
            await Foundation17Scenarios.CheckClosedSocketAsync(peer, ct);
            Check(elapsed.Elapsed >= TimeSpan.FromMilliseconds(300) &&
                elapsed.Elapsed < TimeSpan.FromSeconds(5) && calls == 2, "partial timeout without dispatch");
        }
        Console.WriteLine("[PASS] 41.2 NoS0576 and NoS0577 packet splits, single dispatch, size, timeout and critical write.");
        await using (var server = Serve(TimeSpan.FromSeconds(8), 256))
        {
            using var peer = new TcpClient(AddressFamily.InterNetwork);
            await peer.ConnectAsync(server.LocalEndPoint.Address, server.LocalEndPoint.Port, ct);
            await peer.GetStream().WriteAsync(NosTaleLoginCodec.EncodeClientPacket("bad"), ct);
            await Foundation17Scenarios.CheckClosedSocketAsync(peer, ct);
        }
        var sample = trace.Capture();
        Check(sample.Frames == 2 && sample.BytesIn == 2 * packet.Length && sample.NoReplies == 1 &&
            sample.Writes == 1 && sample.BytesOut == "NsTeST  5 test".Length + 1 && calls == 2,
            "frames, completed writes and unanswered requests");
        Check(sample.Events.Where(e => e.Alert).Select(e => e.Kind)
            .SequenceEqual(new[] { "OutboundOverflow", "Deadline", "MalformedLogin" }), "inspector warnings");
        string dump = System.Text.Json.JsonSerializer.Serialize(sample);
        Check(!dump.Contains(code) && !dump.Contains(installation.ToString("D")) && !dump.Contains("NsTeST") &&
            !dump.Contains("127.0.0.1"), "private Login fields excluded");
    }

    private static LoginFrameStatus Parse(string value) =>
        new ModernLoginFrame().Append(NosTaleLoginCodec.EncodeClientPacket(value), out _);
}
