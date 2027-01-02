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
        public const int MaximumFrameBytes = WorldFrameReader.Limit;
        private readonly IModernWorldIngress _owner;
        private readonly WorldCryptography _crypto = new();
        private readonly WorldFrameReader _frames = new();
        private int _lastPacketId;
        private int _sessionId;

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
                if (!_frames.Start(bytes.ToArray(), _crypto, out ushort initialId, out int sessionId))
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
                return;
            }

            for (int i = 0; i < bytes.Length; i++)
            {
                if (!connection.IsConnected || cancellationToken.IsCancellationRequested) return;
                if (!_frames.Append(bytes.Span[i], out byte[] frame))
                {
                    connection.RejectWorldPacket(true, MaximumFrameBytes);
                    return;
                }
                if (frame == null) continue;
                int frameLength = frame.Length;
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
            _frames.Clear();
            _sessionId = 0;
            _lastPacketId = 0;
            return _owner.OnClosedAsync(connection, reason);
        }
    }
}
