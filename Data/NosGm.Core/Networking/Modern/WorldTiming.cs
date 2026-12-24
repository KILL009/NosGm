using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace NosGm.Core.Networking.Modern;

// Single isolated host per process. No protocol fields, identities or payloads.
// Writers own distinct slots. Export only after all connection workers drain.
public static class WorldTiming
{
    public enum Stage : byte
    {
        Receive, InputQueue, RouteGate, Route, StepGate, MapLock, Fanout,
        FeedQueue, Encode, OutputQueue, Send, Checkpoint, Heartbeat
    }
    private readonly record struct Sample(Stage Kind, long Start, long End, long Pause, long Pending, int Available);
    private static Sample[] samples;
    private static int used;
    public static long Now() => Volatile.Read(ref samples) == null ? 0 : Stopwatch.GetTimestamp();

    public static void Begin()
    {
        if (Interlocked.CompareExchange(ref samples, new Sample[262144], null) != null)
            throw new InvalidOperationException("Timing already enabled");
    }

    public static void End(Stage kind, long start)
    {
        if (start == 0) return;
        var buffer = Volatile.Read(ref samples);
        if (buffer == null) return;
        long end = Stopwatch.GetTimestamp();
        int index = Interlocked.Increment(ref used) - 1;
        long pause = -1, pending = 0;
        int available = int.MaxValue;
        if (kind is Stage.Receive or Stage.Send or Stage.Checkpoint)
        {
            pause = GC.GetTotalPauseDuration().Ticks;
            pending = ThreadPool.PendingWorkItemCount;
            ThreadPool.GetAvailableThreads(out available, out _);
        }
        if ((uint)index < buffer.Length) buffer[index] = new Sample(kind, start, end, pause, pending, available);
    }

    public static void Export(Stream stream)
    {
        var buffer = Interlocked.Exchange(ref samples, null);
        int count = Interlocked.Exchange(ref used, 0);
        if (buffer == null || count > buffer.Length) throw new InvalidOperationException("Incomplete timing trace");
        using var output = new BinaryWriter(stream, System.Text.Encoding.UTF8, true);
        output.Write(Stopwatch.Frequency);
        output.Write(count);
        for (int i = 0; i < count; i++)
        {
            output.Write((byte)buffer[i].Kind);
            output.Write(buffer[i].Start);
            output.Write(buffer[i].End);
            output.Write(buffer[i].Pause);
            output.Write(buffer[i].Pending);
            output.Write(buffer[i].Available);
        }
    }
}
