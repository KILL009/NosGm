using System;
using System.Threading;
using System.Threading.Tasks;
using NosGM.PacketInspector;

namespace NosGm.Core.Networking.Modern
{
    /// <summary>
    /// Trusted application boundary for complete, ordered World input. A parsed
    /// custom parameter is NOT authentication. The owner must implement the
    /// actual entry exchange, ticket verification, handler authorization,
    /// per-handler guards, audit, and cleanup before executing gameplay.
    /// No default handler, permissive authorization or live endpoint is supplied.
    /// </summary>
    public interface IModernWorldIngress
    {
        ValueTask<bool> OnParameterAsync(ModernTcpConnection connection, int sessionId,
            ushort initialPacketId, CancellationToken cancellationToken);
        ValueTask OnPacketAsync(ModernTcpConnection connection, string packet, CancellationToken cancellationToken);
        ValueTask OnClosedAsync(ModernTcpConnection connection, TcpCloseReason reason);
    }

    /// <summary>
    /// Opt-in World ingress adapter for a World-mode ModernTcpServer only.
    /// It uses the real shared crypto and sequence rule, never a raw TCP read
    /// as the packet boundary. The trusted owner retains application policy.
    /// A fresh adapter and owner are required for each admitted connection.
    /// </summary>
    public sealed class ModernWorldIngressSession : IModernTcpSession
    {
        // Existing WireProtocol maximum raw message length; includes delimiter.
        public const int MaximumFrameBytes = 4096;
        private readonly IModernWorldIngress _owner;
        private readonly WorldCryptography _crypto = new();
        private readonly byte[] _pending = new byte[MaximumFrameBytes];
        private int _pendingCount;
        private int _lastPacketId;
        private int _sessionId;
        private byte _terminator;

        public ModernWorldIngressSession(IModernWorldIngress owner)
        {
            _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        }

        public ValueTask OnConnectedAsync(ModernTcpConnection connection, CancellationToken cancellationToken)
        {
            if (!connection.ExpectsWorldParameter)
                throw new InvalidOperationException("World ingress requires a World-mode connection.");
            return ValueTask.CompletedTask;
        }

        public async ValueTask OnBytesAsync(ModernTcpConnection connection, ReadOnlyMemory<byte> bytes,
            CancellationToken cancellationToken)
        {
            if (_sessionId == 0)
            {
                // The server has already bounded and split the initial parameter.
                string[] parts = _crypto.DecryptCustomParameter(bytes.ToArray()).Split(' ');
                if (parts.Length < 2 || !ushort.TryParse(parts[0], out ushort initialId) ||
                    !int.TryParse(parts[1].Split('\\')[0], out int sessionId) || sessionId <= 0)
                {
                    connection.RejectWorldPacket(false, bytes.Length);
                    return;
                }
                // This callback only admits the parameter into the entry exchange,
                // not an account or character into the authenticated game.
                if (!await _owner.OnParameterAsync(connection, sessionId, initialId, cancellationToken)
                    .ConfigureAwait(false))
                {
                    connection.Disconnect();
                    return;
                }
                if (!connection.IsConnected || cancellationToken.IsCancellationRequested) return;
                connection.SetNegotiatedWorldSessionId(sessionId);
                connection.Trace?.Received(connection.Id, PacketKind.Parameter, bytes.Length);
                _sessionId = sessionId;
                _lastPacketId = initialId;
                _terminator = WorldCryptography.GetInboundFrameTerminator(sessionId);
                return;
            }

            for (int i = 0; i < bytes.Length; i++)
            {
                if (!connection.IsConnected || cancellationToken.IsCancellationRequested) return;
                byte next = bytes.Span[i];
                _pending[_pendingCount++] = next;
                if (next != _terminator)
                {
                    // A full buffer without a delimiter cannot become a legal frame.
                    if (_pendingCount == MaximumFrameBytes)
                    {
                        connection.RejectWorldPacket(true, _pendingCount);
                        return;
                    }
                    continue;
                }

                int frameLength = _pendingCount;
                byte[] frame = _pending.AsSpan(0, frameLength).ToArray();
                _pendingCount = 0;
                string packet = _crypto.Decrypt(frame, _sessionId).Replace('^', ' ');
                int separator = packet.IndexOf(' ');
                if (separator <= 0 || separator == packet.Length - 1 ||
                    packet.IndexOf((char)0xFF) >= 0 ||
                    string.IsNullOrWhiteSpace(packet.Substring(separator + 1)) ||
                    !WorldPacketSequence.TryAdvance(ref _lastPacketId, packet.Substring(0, separator),
                        out _, out _))
                {
                    connection.RejectWorldPacket(false, frameLength);
                    return;
                }
                connection.Trace?.Received(connection.Id, Kind(packet.AsSpan(separator + 1)), frameLength);
                // Every complete packet is awaited in wire order. No packet or
                // credential content goes into transport error logs/metric keys.
                await _owner.OnPacketAsync(connection, packet, cancellationToken).ConfigureAwait(false);
            }
        }

        private static PacketKind Kind(ReadOnlySpan<char> fields)
        {
            int space = fields.IndexOf(' ');
            return (space < 0 ? fields : fields[..space]) switch
            {
                "enter" => PacketKind.Enter,
                "select" => PacketKind.Select,
                "walk" => PacketKind.Walk,
                _ => PacketKind.Other
            };
        }

        public ValueTask OnClosedAsync(ModernTcpConnection connection, TcpCloseReason reason)
        {
            Array.Clear(_pending);
            _pendingCount = 0;
            _sessionId = 0;
            _lastPacketId = 0;
            _terminator = 0;
            return _owner.OnClosedAsync(connection, reason);
        }
    }
}
