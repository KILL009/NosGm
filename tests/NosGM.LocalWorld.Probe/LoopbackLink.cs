using System.Net;
using System.Net.Sockets;

// Private fault injection for the restarted child's loopback authority link.
// Forward opaque TLS bytes to the original loopback port only. No TLS termination.
internal sealed class LoopbackLink : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly object gate = new();
    private readonly Task accepting;
    private CancellationTokenSource connections = new();
    private int count;

    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
    public int Connections => Volatile.Read(ref count);

    public LoopbackLink(int authorityPort)
    {
        listener.Start(8);
        accepting = AcceptAsync(authorityPort);
    }

    public void Interrupt()
    {
        CancellationTokenSource previous;
        lock (gate)
        {
            previous = connections;
            connections = new();
        }
        previous.Cancel();
        previous.Dispose();
    }

    public async Task DisconnectAsync()
    {
        stop.Cancel();
        await accepting;
    }

    private async Task AcceptAsync(int port)
    {
        var active = new List<Task>();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(stop.Token);
                CancellationTokenSource lifetime;
                lock (gate) lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, connections.Token);
                active.RemoveAll(task => task.IsCompletedSuccessfully);
                active.Add(ForwardAsync(client, port, lifetime));
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            listener.Stop();
            await Task.WhenAll(active);
        }
    }

    private async Task ForwardAsync(TcpClient client, int port, CancellationTokenSource lifetime)
    {
        using (lifetime)
        using (client)
        using (var authority = new TcpClient(AddressFamily.InterNetwork))
        {
            try
            {
                await authority.ConnectAsync(IPAddress.Loopback, port, lifetime.Token);
                Interlocked.Increment(ref count);
                var upstream = client.GetStream().CopyToAsync(authority.GetStream(), lifetime.Token);
                var downstream = authority.GetStream().CopyToAsync(client.GetStream(), lifetime.Token);
                await Task.WhenAny(upstream, downstream);
                lifetime.Cancel();
                await Task.WhenAll(upstream, downstream);
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (IOException) { /* One side closed the stream. */ }
            catch (SocketException) { /* A reset is part of the fault scenario. */ }
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { await DisconnectAsync(); }
        finally
        {
            connections.Dispose();
            stop.Dispose();
        }
    }
}
