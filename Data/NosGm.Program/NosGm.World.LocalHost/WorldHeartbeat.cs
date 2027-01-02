using System.Diagnostics;
using Grpc.Core;
using NosGm.Communication.Client;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;

// One heartbeat per process, independent of the number of admitted players.
internal sealed class WorldHeartbeat : IAsyncDisposable
{
    private static readonly TimeSpan LocalBudget = TimeSpan.FromSeconds(6);
    private readonly CancellationTokenSource stop = new();
    private readonly Task loop;

    public WorldHeartbeat(GrpcClusterCommunicationTransport world, Guid id, long registeredAt, Lazy<Task> drain)
    {
        loop = RunAsync(world, id, registeredAt, drain);
    }

    public bool Lost => loop.IsCompleted && !stop.IsCancellationRequested;

    public async Task<string> ReadAsync()
    {
        // Console.In may block synchronously on Windows even with ReadLineAsync.
        var input = Task.Run(() => Console.ReadLine());
        await Task.WhenAny(loop, input);
        if (Lost) throw new WorldHeartbeatLostException();
        return await input;
    }

    private async Task RunAsync(GrpcClusterCommunicationTransport world, Guid id, long confirmed, Lazy<Task> drain)
    {
        try
        {
            TimeSpan delay = TimeSpan.FromSeconds(2);
            while (!stop.IsCancellationRequested)
            {
                var remaining = LocalBudget - Stopwatch.GetElapsedTime(confirmed);
                if (remaining <= TimeSpan.Zero) return;
                await Task.Delay(remaining < delay ? remaining : delay, stop.Token);
                long sent = Stopwatch.GetTimestamp();
                remaining = LocalBudget - Stopwatch.GetElapsedTime(confirmed, sent);
                if (remaining <= TimeSpan.Zero) return;
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                attempt.CancelAfter(remaining < TimeSpan.FromSeconds(2) ? remaining : TimeSpan.FromSeconds(2));
                delay = TimeSpan.FromMilliseconds(400);
                try
                {
                    if (await world.PulseWorldServerAsync(id, attempt.Token) != Result.Success ||
                        Stopwatch.GetElapsedTime(confirmed) >= LocalBudget) return;
                    // Count time from dispatch, never extend local ownership by the response latency.
                    confirmed = sent;
                    delay = TimeSpan.FromSeconds(2);
                }
                catch (RpcException e) when (e.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded or StatusCode.Cancelled)
                {
                    if (stop.IsCancellationRequested) return;
                }
                catch (OperationCanceledException) when (attempt.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception e)
        {
            Console.Error.WriteLine($"World heartbeat stopped ({e.GetType().Name}).");
        }
        finally
        {
            // Stop accepting clients even if the control pipe is busy with another command.
            if (!stop.IsCancellationRequested) _ = drain.Value;
        }
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        try { await loop; }
        finally { stop.Dispose(); }
    }
}

internal sealed class WorldHeartbeatLostException : Exception { }
