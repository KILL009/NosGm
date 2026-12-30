using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NosGm.Core.Diagnostics;

namespace NosGm.Core.Networking.Modern
{
    // Framework adapter. The existing ClientSession still owns the entry exchange,
    // authorization, packet sequence, handler dispatch and teardown.
    public sealed class WorldNetworkClient : INetworkClient, IModernTcpSession
    {
        private readonly ModernTcpConnection _socket;
        private readonly Action<INetworkClient> _attach, _detach;
        private readonly WorldFrameReader _frames = new();
        private WorldCryptography _crypto;
        private bool _attached;

        public WorldNetworkClient(ModernTcpConnection socket, Action<INetworkClient> attach, Action<INetworkClient> detach)
        {
            if (!socket.ExpectsWorldParameter) throw new ArgumentException("Expected World transport.");
            _socket = socket;
            _attach = attach ?? throw new ArgumentNullException(nameof(attach));
            _detach = detach ?? throw new ArgumentNullException(nameof(detach));
        }

        public event EventHandler<NetworkFrameEventArgs> FrameReceived;
        public long ClientId
        {
            get => _socket.Id;
            set { if (value != _socket.Id) throw new InvalidOperationException("Transport owns the ID."); }
        }
        public string IpAddress => "tcp://" + _socket.RemoteEndPoint;
        public bool IsConnected => _socket.IsConnected;
        public bool IsDisposing { get; set; }
        public void Initialize(CryptographyBase crypto) =>
            _crypto = crypto as WorldCryptography ?? throw new ArgumentException("Expected World crypto.");
        public void SetClientSession(object session)
        {
            if (session == null) Disconnect();
        }

        public Task OnConnectedAsync(ModernTcpConnection socket, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            _attached = true;
            _attach(this);
            if (_crypto == null || FrameReceived == null) Disconnect();
            return Task.CompletedTask;
        }

        public Task OnBytesAsync(ModernTcpConnection socket, byte[] bytes, CancellationToken token)
        {
            if (socket.NegotiatedWorldSessionId == 0)
            {
                if (!_frames.Start(bytes, _crypto, out _, out int id)) socket.RejectWorldPacket(false, bytes.Length);
                else
                {
                    socket.SetNegotiatedWorldSessionId(id);
                    Deliver(bytes);
                }
                return Task.CompletedTask;
            }
            foreach (byte next in bytes)
            {
                if (token.IsCancellationRequested || !IsConnected) break;
                if (!_frames.Append(next, out byte[] frame))
                {
                    socket.RejectWorldPacket(true, WorldFrameReader.Limit);
                    break;
                }
                if (frame != null) Deliver(frame);
            }
            return Task.CompletedTask;
        }

        private void Deliver(byte[] frame)
        {
            ServerPerformanceMonitor.Instance.RecordReceived(frame.Length);
            FrameReceived?.Invoke(this, new NetworkFrameEventArgs(frame, DateTime.Now));
        }

        public Task OnClosedAsync(ModernTcpConnection socket, TcpCloseReason reason)
        {
            _frames.Clear();
            if (_attached)
            {
                _attached = false;
                _detach(this);
            }
            return Task.CompletedTask;
        }

        public Task ClearLowPriorityQueueAsync()
        {
            _socket.ClearLowPriorityQueue();
            return Task.CompletedTask;
        }
        public void Disconnect() => _socket.Disconnect();
        public void SendPacket(string packet, byte priority = 10)
        {
            if (IsDisposing || !IsConnected || string.IsNullOrEmpty(packet)) return;
            bool movement = packet.StartsWith("mv ", StringComparison.Ordinal);
            if (!movement) packet = OutboundPacketRules.NormalizeOfficialPacketLayout(packet);
            _socket.TryQueue(_crypto.Encrypt(packet), OutboundPacketRules.NormalizePacketPriority(movement, priority));
        }
        public void SendPacketFormat(string packet, params object[] args) => SendPacket(string.Format(packet, args));
        public void SendPackets(IEnumerable<string> packets, byte priority = 10)
        {
            foreach (string packet in packets) SendPacket(packet, priority);
        }
    }
}
