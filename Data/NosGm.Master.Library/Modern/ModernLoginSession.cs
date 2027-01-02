using System;
using System.Threading;
using System.Threading.Tasks;
using NosGm.Core;
using NosGm.Core.Networking.Modern;
using NosGm.Master.Library.Interface;
using NosGM.PacketInspector;

namespace NosGm.Master.Library.Client;

public enum LoginFrameStatus { Pending, Complete, Rejected }

/// <summary>One bounded NoS0576 or NoS0577 request. Neither a TCP read nor an idle gap ends a packet.</summary>
public sealed class ModernLoginFrame
{
    // Match the original raw transport limit, even though the text parser allows more.
    public const int Capacity = ModernTcpConnection.ReceiveBufferBytes;
    private readonly char[] text = new char[Capacity];
    private readonly LoginCryptography codec = new();
    private int count, spaces, digestStart;
    private bool done;

    public LoginFrameStatus Append(ReadOnlyMemory<byte> bytes, out GameforgeLoginPayload payload)
    {
        payload = null;
        if (done || bytes.Length > Capacity - count) return Finish(false);

        // LoginCryptography is byte-oriented. Decode each byte only once, then
        // let the existing parser validate all fields, including the embedded VT.
        string chunk = codec.Decrypt(bytes.ToArray());
        if (chunk.Length != bytes.Length) return Finish(false);
        foreach (char c in chunk)
        {
            if (digestStart != 0 && count - digestStart == 32)
            {
                // LoadTest sends no terminator. A single explicit final byte
                // is also accepted. Never dispatch a second request on this socket.
                if (c is not ('\0' or '\r' or '\n' or '\u00ff')) return Finish(false);
                text[count++] = c;
                continue;
            }
            if (digestStart != 0 && count - digestStart > 32) return Finish(false);
            if (c != '\v' && (c < ' ' || c > '~')) return Finish(false);
            // Both supported headers share the prefix and mandatory separator.
            if (count < 8 && c != "NoS0577 "[count] && !(count == 6 && c == '6'))
                return Finish(false);
            text[count++] = c;
            if (c == ' ')
            {
                if (++spaces > 7) return Finish(false);
                if (spaces == 7) digestStart = count;
            }
        }

        if (digestStart == 0 || count - digestStart < 32)
            return count < Capacity ? LoginFrameStatus.Pending : Finish(false);
        return Finish(GameforgeLoginPacketParser.TryParse(new string(text, 0, digestStart + 32),
            out payload, out _));
    }

    private LoginFrameStatus Finish(bool valid)
    {
        Clear();
        return valid ? LoginFrameStatus.Complete : LoginFrameStatus.Rejected;
    }

    public void Clear()
    {
        done = true;
        Array.Clear(text, 0, count);
        count = 0;
    }
}

/// <summary>One private Login exchange, with an absolute deadline including the reply.</summary>
public sealed class ModernLoginSession : IModernTcpSession
{
    private readonly ModernLoginFrame frame = new();
    private readonly Func<ModernTcpConnection, GameforgeLoginPayload, CancellationToken, ValueTask> accept;
    private readonly TimeSpan timeout;
    private Timer timer;
    private int received;
    private bool complete;
    private volatile bool expired;

    public ModernLoginSession(TimeSpan timeout,
        Func<ModernTcpConnection, GameforgeLoginPayload, CancellationToken, ValueTask> accept)
    {
        if (timeout < TimeSpan.FromMilliseconds(1) || timeout.TotalMilliseconds > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        this.timeout = timeout;
        this.accept = accept ?? throw new ArgumentNullException(nameof(accept));
    }

    public ValueTask OnConnectedAsync(ModernTcpConnection connection, CancellationToken token)
    {
        if (connection.ExpectsWorldParameter || timer != null)
            throw new InvalidOperationException("Expected a new Login connection.");
        timer = new Timer(_ =>
        {
            if (connection.IsConnected) expired = true;
            connection.Disconnect();
        }, null, timeout, Timeout.InfiniteTimeSpan);
        return ValueTask.CompletedTask;
    }

    public async ValueTask OnBytesAsync(ModernTcpConnection connection, ReadOnlyMemory<byte> bytes,
        CancellationToken token)
    {
        var result = frame.Append(bytes, out var payload);
        if (connection.Trace is { } trace)
        {
            received += bytes.Length;
            if (result == LoginFrameStatus.Rejected)
                trace.Warning(connection.Id, PacketWarning.MalformedLogin);
            if (result == LoginFrameStatus.Complete)
            {
                complete = true;
                trace.Received(connection.Id,
                    payload.Header == "NoS0576" ? PacketKind.NoS0576 : PacketKind.NoS0577, received);
            }
        }
        if (result == LoginFrameStatus.Pending) return;
        try
        {
            if (result == LoginFrameStatus.Complete && connection.IsConnected)
            {
                token.ThrowIfCancellationRequested();
                await accept(connection, payload, token).ConfigureAwait(false);
            }
        }
        finally { connection.Disconnect(); }
    }

    public ValueTask OnClosedAsync(ModernTcpConnection connection, TcpCloseReason reason)
    {
        timer?.Dispose();
        frame.Clear();
        if (expired) connection.Trace?.Warning(connection.Id, PacketWarning.Deadline);
        if (complete && !connection.HasCompletedWrite) connection.Trace?.LoginWithoutReply(connection.Id);
        return ValueTask.CompletedTask;
    }
}
