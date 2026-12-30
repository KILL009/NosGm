using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
#if !NETFRAMEWORK
using NosGM.PacketInspector;
#endif

namespace NosGm.Core.Networking.Modern
{
    /// <summary>
    /// Opt-in loopback network manager for the modern runtime. It accepts
    /// sockets asynchronously, bounds active sessions, and owns their lifetime.
    /// No production listener, session authentication or SCS fallback is enabled.
    /// </summary>
#if NETFRAMEWORK
    public sealed class ModernTcpServer
#else
    public sealed class ModernTcpServer : IAsyncDisposable
#endif
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _stop = new();
        private readonly int _maxConnections;
        private readonly int _maxQueuedPackets;
        private readonly int _maxQueuedBytes;
        private readonly TimeSpan _handshakeTimeout;
        private readonly bool _world;
#if !NETFRAMEWORK
        private readonly PacketTrace _trace;
#endif
        private readonly Func<ModernTcpConnection, IModernTcpSession> _createSession;
        private readonly Task _run;
        private readonly object _stopLock = new();
        private Task _stopTask;
        private long _nextId;
        private int _active;
        private long _rejected;

        public ModernTcpServer(IPEndPoint endpoint, bool world,
            int maxConnections, int maxQueuedPackets, int maxQueuedBytes,
#if NETFRAMEWORK
            TimeSpan handshakeTimeout, Func<ModernTcpConnection, IModernTcpSession> createSession)
#else
            TimeSpan handshakeTimeout, Func<ModernTcpConnection, IModernTcpSession> createSession,
            PacketTrace trace = null)
#endif
        {
            if (endpoint == null) throw new ArgumentNullException(nameof(endpoint));
            if (createSession == null) throw new ArgumentNullException(nameof(createSession));
            if (!IPAddress.IsLoopback(endpoint.Address))
                throw new ArgumentException("The modern pilot must bind to loopback.", nameof(endpoint));
            if (maxConnections <= 0) throw new ArgumentOutOfRangeException(nameof(maxConnections));
            if (maxQueuedPackets <= 0) throw new ArgumentOutOfRangeException(nameof(maxQueuedPackets));
            if (maxQueuedBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxQueuedBytes));
            if (handshakeTimeout <= TimeSpan.Zero || handshakeTimeout.TotalMilliseconds > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(handshakeTimeout));

            _maxConnections = maxConnections;
            _maxQueuedPackets = maxQueuedPackets;
            _maxQueuedBytes = maxQueuedBytes;
            _handshakeTimeout = handshakeTimeout;
            _world = world;
#if !NETFRAMEWORK
            _trace = trace;
#endif
            _createSession = createSession;
            _listener = new TcpListener(endpoint);
            try { _listener.Start(maxConnections); }
            catch
            {
                _listener.Stop();
                _stop.Dispose();
                throw;
            }
            LocalEndPoint = (IPEndPoint)_listener.LocalEndpoint;
            _run = AcceptLoopAsync(_stop.Token);
        }

        public IPEndPoint LocalEndPoint { get; }
        public int ActiveConnections => Volatile.Read(ref _active);
        public long RejectedConnections => Interlocked.Read(ref _rejected);
        public Task Completion => _run;

        public Task StopAsync()
        {
            lock (_stopLock) return _stopTask ??= StopCoreAsync();
        }

#if !NETFRAMEWORK
        public ValueTask DisposeAsync() => new(StopAsync());
#endif

        private async Task StopCoreAsync()
        {
            try
            {
#if NETFRAMEWORK
                try { _stop.Cancel(); }
#else
                try { await _stop.CancelAsync().ConfigureAwait(false); }
#endif
                catch (AggregateException) { Logger.Warn("Modern TCP server cancellation callback failed."); }
                finally { _listener.Stop(); }
                await _run.ConfigureAwait(false);
            }
            finally { _stop.Dispose(); }
        }

        private async Task AcceptLoopAsync(CancellationToken token)
        {
            // Only this loop owns the collection. It never contains more than the
            // configured number of sessions, including teardown in progress.
            var workers = new List<Task>();
            try
            {
                while (!token.IsCancellationRequested)
                {
#if NETFRAMEWORK
                    Socket socket = await _listener.AcceptSocketAsync().ConfigureAwait(false);
#else
                    Socket socket = await _listener.AcceptSocketAsync(token).ConfigureAwait(false);
#endif
                    try
                    {
                        // A worker decrements ActiveConnections just before its task
                        // completes. Do not reject a new connection in that tiny gap.
                        if (workers.Count >= _maxConnections && ActiveConnections < _maxConnections)
                            await Task.WhenAny(workers).ConfigureAwait(false);
                        for (int i = workers.Count - 1; i >= 0; i--)
                        {
                            if (!workers[i].IsCompleted) continue;
                            await workers[i].ConfigureAwait(false);
                            workers.RemoveAt(i);
                        }
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                    if (token.IsCancellationRequested || workers.Count >= _maxConnections)
                    {
                        socket.Dispose();
                        if (!token.IsCancellationRequested) Interlocked.Increment(ref _rejected);
                        continue;
                    }
                    if (_nextId == long.MaxValue)
                    {
                        socket.Dispose();
                        throw new InvalidOperationException("Connection IDs exhausted.");
                    }
                    ModernTcpConnection connection;
                    try
                    {
                        connection = new ModernTcpConnection(++_nextId, socket, _world,
#if NETFRAMEWORK
                            _maxQueuedPackets, _maxQueuedBytes, _handshakeTimeout, token);
#else
                            _maxQueuedPackets, _maxQueuedBytes, _handshakeTimeout, token, _trace);
#endif
                    }
                    catch (SocketException)
                    {
                        socket.Dispose();
                        Interlocked.Increment(ref _rejected);
                        continue;
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                    Interlocked.Increment(ref _active);
                    workers.Add(ServeAsync(connection, token));
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (SocketException) when (token.IsCancellationRequested) { }
            catch (ObjectDisposedException) when (token.IsCancellationRequested) { }
            catch (InvalidOperationException) when (token.IsCancellationRequested) { }
            finally
            {
                // Even an unexpected accept fault terminates admitted sessions.
                _listener.Stop();
#if NETFRAMEWORK
                try { _stop.Cancel(); }
#else
                try { await _stop.CancelAsync().ConfigureAwait(false); }
#endif
                catch (AggregateException) { Logger.Warn("Modern TCP listener cancellation callback failed."); }
                finally { await Task.WhenAll(workers).ConfigureAwait(false); }
            }
        }

        private async Task ServeAsync(ModernTcpConnection connection, CancellationToken token)
        {
            try
            {
                await Task.Yield();
                await connection.RunAsync(_createSession, token).ConfigureAwait(false);
            }
            finally { Interlocked.Decrement(ref _active); }
        }
    }
}
