using NosGm.Core.Diagnostics;
using NosGM.PacketInspector;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace NosGm.Core.Networking.Modern
{
    public enum TcpCloseReason
    {
        None, Requested, PeerClosed, ServerStopping, RateLimited,
        OversizedHandshake, HandshakeTimeout, OutboundOverflow, TransportFault, SessionFault,
        InvalidWorldPacket, OversizedWorldPacket
    }

    public enum TcpQueueResult
    {
        Queued, DroppedLowPriority, Closed, CriticalOverflow
    }

    /// <summary>
    /// Raw ordered transport callbacks. The session owns crypto, packet framing
    /// after the initial World parameter, authentication and handler authorization.
    /// Callbacks must cooperate with cancellation; close cleanup is invoked once.
    /// </summary>
    public interface IModernTcpSession
    {
        ValueTask OnConnectedAsync(ModernTcpConnection connection, CancellationToken cancellationToken);
        ValueTask OnBytesAsync(ModernTcpConnection connection, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken);
        ValueTask OnClosedAsync(ModernTcpConnection connection, TcpCloseReason reason);
    }

    public sealed class ModernTcpConnection
    {
        // Same raw receive size as the legacy TcpCommunicationChannel/WireProtocol.
        public const int ReceiveBufferBytes = 4096;
        private readonly Socket _socket;
        private readonly IPEndPoint _remoteEndPoint;
        private readonly CancellationTokenSource _lifetime;
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly InitialWorldFrameBuffer _worldFrame;
        private readonly TimeSpan _handshakeTimeout;
        private readonly ConnectionPacketRateGuard _rate = new();
        private readonly int _maxQueuedPackets;
        private readonly int _maxQueuedBytes;
        private readonly object _queueLock = new();
        private readonly Queue<(byte[] Data, long Queued, TaskCompletionSource<bool> Receipt)> _high = new();
        private readonly Queue<(byte[] Data, long Queued, TaskCompletionSource<bool> Receipt)> _low = new();
        // A coalescing wakeup, not an unbounded second queue of packet notifications.
        private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(1);
        private int _queuedPackets;
        private int _queuedBytes;
        private long _droppedLowPriority;
        private int _reason;
        private int _negotiatedWorldSessionId;

        internal ModernTcpConnection(long id, Socket socket, bool world, int maxQueuedPackets,
            int maxQueuedBytes, TimeSpan handshakeTimeout, CancellationToken serverToken, PacketTrace trace)
        {
            Id = id;
            Trace = trace;
            _socket = socket;
            _socket.NoDelay = true;
            _remoteEndPoint = (IPEndPoint)socket.RemoteEndPoint;
            _worldFrame = world ? new InitialWorldFrameBuffer() : null;
            _maxQueuedPackets = maxQueuedPackets;
            _maxQueuedBytes = maxQueuedBytes;
            _handshakeTimeout = handshakeTimeout;
            _lifetime = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
        }

        public long Id { get; }
        public PacketTrace Trace { get; }
        // Read by Login during close, after the only writer has drained.
        public bool HasCompletedWrite { get; private set; }
        public bool ExpectsWorldParameter => _worldFrame != null;
        // Return a defensive copy: IPEndPoint (and IPv6 scope) are mutable.
        // The admission bridge must always use the original socket peer.
        public IPEndPoint RemoteEndPoint
        {
            get
            {
                IPAddress address = _remoteEndPoint.Address;
                IPAddress copy = address.AddressFamily == AddressFamily.InterNetworkV6
                    ? new IPAddress(address.GetAddressBytes(), address.ScopeId)
                    : new IPAddress(address.GetAddressBytes());
                return new IPEndPoint(copy, _remoteEndPoint.Port);
            }
        }
        /// <summary>Transport negotiation only; this never means authenticated.</summary>
        public int NegotiatedWorldSessionId => Volatile.Read(ref _negotiatedWorldSessionId);

        internal void SetNegotiatedWorldSessionId(int sessionId)
        {
            if (!ExpectsWorldParameter || sessionId <= 0 ||
                Interlocked.CompareExchange(ref _negotiatedWorldSessionId, sessionId, 0) != 0)
                throw new InvalidOperationException("Invalid or repeated World parameter negotiation.");
        }
        public TcpCloseReason CloseReason => (TcpCloseReason)Volatile.Read(ref _reason);
        public bool IsConnected => CloseReason == TcpCloseReason.None;
        public long DroppedLowPriorityPackets => Interlocked.Read(ref _droppedLowPriority);

        /// <summary>
        /// Queue an owned copy of already-encrypted wire bytes. The limits include
        /// the in-flight send. Priority > 5 is critical as in the legacy channel.
        /// Low-priority data may be evicted; a critical overflow closes the stream
        /// instead of silently losing essential state. No send promise is implied
        /// by Queued: the peer may disconnect before delivery.
        /// </summary>
        public TcpQueueResult TryQueue(ReadOnlyMemory<byte> bytes, byte priority = 10) =>
            Enqueue(bytes, priority, null);

        // Critical one-shot replies (Login) need to distinguish enqueue from a
        // completed socket write. This does not promise application-level receipt.
        public Task<bool> SendCriticalAsync(ReadOnlyMemory<byte> bytes)
        {
            var written = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            return Enqueue(bytes, 10, written) == TcpQueueResult.Queued ? written.Task : Task.FromResult(false);
        }

        private TcpQueueResult Enqueue(ReadOnlyMemory<byte> bytes, byte priority, TaskCompletionSource<bool> receipt)
        {
            if (bytes.IsEmpty) throw new ArgumentException("Cannot queue empty bytes.", nameof(bytes));
            bool critical = priority > 5;
            lock (_queueLock)
            {
                if (!IsConnected) return TcpQueueResult.Closed;
                if (critical && !HasCapacity(bytes.Length))
                    ClearLowLocked();
                if (HasCapacity(bytes.Length))
                {
                    (critical ? _high : _low).Enqueue((bytes.ToArray(), WorldTiming.Now(), receipt));
                    _queuedPackets++;
                    _queuedBytes += bytes.Length;
                    _wake.Writer.TryWrite(true);
                    return TcpQueueResult.Queued;
                }
                if (!critical)
                {
                    Interlocked.Increment(ref _droppedLowPriority);
                    return TcpQueueResult.DroppedLowPriority;
                }
            }
            Close(TcpCloseReason.OutboundOverflow);
            return TcpQueueResult.CriticalOverflow;
        }

        public void ClearLowPriorityQueue()
        {
            lock (_queueLock) ClearLowLocked();
        }

        public void Disconnect() => Close(TcpCloseReason.Requested);

        internal void RejectWorldPacket(bool oversized, int bytes)
        {
            PacketSecurityMonitor.Instance.RecordBlocked(PacketSecurityStage.Transport,
                oversized ? PacketSecurityReasons.OversizedMessage : PacketSecurityReasons.InvalidMessage,
                "world-packet-frame", bytes, true);
            Close(oversized ? TcpCloseReason.OversizedWorldPacket : TcpCloseReason.InvalidWorldPacket);
        }

        private bool HasCapacity(int bytes) =>
            _queuedPackets < _maxQueuedPackets && bytes <= _maxQueuedBytes - _queuedBytes;

        private void ClearLowLocked()
        {
            while (_low.TryDequeue(out var pending))
            {
                ReleaseLocked(pending.Data);
                Interlocked.Increment(ref _droppedLowPriority);
            }
        }

        private void ReleaseLocked(byte[] data)
        {
            _queuedPackets--;
            _queuedBytes -= data.Length;
        }

        internal async Task RunAsync(Func<ModernTcpConnection, IModernTcpSession> createSession,
            CancellationToken serverToken)
        {
            IModernTcpSession session = null;
            Task writer = Task.CompletedTask;
            try
            {
                _lifetime.Token.ThrowIfCancellationRequested();
                session = createSession(this) ?? throw new InvalidOperationException("No session supplied.");
                await session.OnConnectedAsync(this, _lifetime.Token).ConfigureAwait(false);
                if (!IsConnected) return;
                writer = WriteLoopAsync(_lifetime.Token);
                await ReadLoopAsync(session, _lifetime.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
            {
                Close(serverToken.IsCancellationRequested ? TcpCloseReason.ServerStopping : TcpCloseReason.Requested);
            }
            catch (SocketException)
            {
                Close(serverToken.IsCancellationRequested ? TcpCloseReason.ServerStopping : TcpCloseReason.TransportFault);
            }
            catch (ObjectDisposedException) when (!IsConnected || serverToken.IsCancellationRequested)
            {
                Close(serverToken.IsCancellationRequested ? TcpCloseReason.ServerStopping : TcpCloseReason.Requested);
            }
            catch (Exception)
            {
                // Never include raw incoming bytes, credentials or exception text.
                Close(TcpCloseReason.SessionFault);
            }
            finally
            {
                Close(serverToken.IsCancellationRequested ? TcpCloseReason.ServerStopping : TcpCloseReason.PeerClosed);
                await _closed.Task.ConfigureAwait(false);
                await writer.ConfigureAwait(false);
                if (Trace != null && CloseReason is not (TcpCloseReason.Requested or TcpCloseReason.PeerClosed
                    or TcpCloseReason.ServerStopping) && Enum.TryParse<PacketWarning>(CloseReason.ToString(), out var warning))
                    Trace.Warning(Id, warning);
                if (session != null)
                {
                    try { await session.OnClosedAsync(this, CloseReason).ConfigureAwait(false); }
                    catch (Exception) { Logger.Warn("Modern TCP session close callback failed."); }
                }
                _lifetime.Dispose();
            }
        }

        private async Task ReadLoopAsync(IModernTcpSession session, CancellationToken token)
        {
            var buffer = new byte[ReceiveBufferBytes];
            bool pendingWorld = _worldFrame != null;
            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(token);
            if (pendingWorld) handshake.CancelAfter(_handshakeTimeout);
            while (IsConnected && !token.IsCancellationRequested)
            {
                int count;
                try
                {
                    count = await _socket.ReceiveAsync(buffer.AsMemory(), SocketFlags.None,
                        pendingWorld ? handshake.Token : token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (pendingWorld && !token.IsCancellationRequested && handshake.IsCancellationRequested)
                {
                    Close(TcpCloseReason.HandshakeTimeout);
                    return;
                }
                WorldTiming.End(WorldTiming.Stage.Receive, WorldTiming.Now());
                if (count == 0)
                {
                    Close(TcpCloseReason.PeerClosed);
                    return;
                }
                if (!IsConnected || token.IsCancellationRequested) return;
                // Dropping an arbitrary TCP chunk corrupts a byte stream. The pilot
                // closes on any rejected transport read, including a soft rate violation.
                PacketRateDecision decision = _rate.CheckStreamRead(count);
                if (!decision.Allowed)
                {
                    Close(TcpCloseReason.RateLimited);
                    return;
                }
                byte[] bytes = buffer.AsSpan(0, count).ToArray();
                if (pendingWorld)
                {
                    InitialWorldFrameResult result = _worldFrame.Append(bytes);
                    if (result.Status == InitialWorldFrameStatus.Buffered) continue;
                    if (result.Status == InitialWorldFrameStatus.Rejected)
                    {
                        PacketSecurityMonitor.Instance.RecordBlocked(PacketSecurityStage.Transport,
                            PacketSecurityReasons.OversizedMessage, "initial-world-frame", count, true);
                        Close(TcpCloseReason.OversizedHandshake);
                        return;
                    }
                    if (result.Status != InitialWorldFrameStatus.Split)
                        throw new InvalidOperationException("Unexpected initial World frame state.");
                    pendingWorld = false;
                    handshake.CancelAfter(Timeout.InfiniteTimeSpan);
                    await session.OnBytesAsync(this, result.Frame, token).ConfigureAwait(false);
                    if (result.Remainder.Length > 0 && IsConnected && !token.IsCancellationRequested)
                        await session.OnBytesAsync(this, result.Remainder, token).ConfigureAwait(false);
                }
                else
                {
                    await session.OnBytesAsync(this, bytes, token).ConfigureAwait(false);
                }
            }
        }

        private async Task WriteLoopAsync(CancellationToken token)
        {
            try
            {
                while (IsConnected && await _wake.Reader.WaitToReadAsync(token).ConfigureAwait(false))
                {
                    _wake.Reader.TryRead(out _);
                    while (IsConnected && !token.IsCancellationRequested)
                    {
                        (byte[] Data, long Queued, TaskCompletionSource<bool> Receipt) item;
                        lock (_queueLock)
                        {
                            if (!_high.TryDequeue(out item) && !_low.TryDequeue(out item)) break;
                        }
                        byte[] data = item.Data;
                        WorldTiming.End(WorldTiming.Stage.OutputQueue, item.Queued);
                        long sendStarted = WorldTiming.Now();
                        try
                        {
                            int offset = 0;
                            while (offset < data.Length)
                            {
                                int sent = await _socket.SendAsync(data.AsMemory(offset), SocketFlags.None, token)
                                    .ConfigureAwait(false);
                                if (sent <= 0) throw new SocketException((int)SocketError.ConnectionReset);
                                offset += sent;
                            }
                            HasCompletedWrite = true;
                            Trace?.Written(Id, data.Length);
                            item.Receipt?.TrySetResult(true);
                        }
                        finally
                        {
                            WorldTiming.End(WorldTiming.Stage.Send, sendStarted);
                            lock (_queueLock) ReleaseLocked(data);
                            item.Receipt?.TrySetResult(false);
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception)
            {
                if (!token.IsCancellationRequested) Close(TcpCloseReason.TransportFault);
            }
        }

        private void Close(TcpCloseReason reason)
        {
            if (Interlocked.CompareExchange(ref _reason, (int)reason, 0) != 0) return;
            try
            {
                try { _socket.Dispose(); }
                catch (SocketException) { }
                lock (_queueLock)
                {
                    while (_high.TryDequeue(out var pending))
                    {
                        ReleaseLocked(pending.Data);
                        pending.Receipt?.TrySetResult(false);
                    }
                    ClearLowLocked();
                    _wake.Writer.TryComplete();
                }
                try { _lifetime.Cancel(); }
                catch (AggregateException) { Logger.Warn("Modern TCP cancellation callback failed."); }
            }
            finally { _closed.TrySetResult(); }
        }
    }
}
