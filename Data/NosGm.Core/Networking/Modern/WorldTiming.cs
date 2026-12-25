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
        FeedQueue, Encode, OutputQueue, Send, Checkpoint, Heartbeat,
        CheckpointConfirm, CheckpointSql,
        CheckpointOpen, CheckpointCommit, WorkerDispatch, CheckpointQueue
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 1)]
    private readonly record struct Interval(Stage Kind, long Start, long End);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 1)]
    private readonly record struct Sample(Stage Kind, long Start, long End, long Pause, long Pending, int Available);
    private static Sample[] samples;
    private static Interval[] intervals;
    private static int used, shortUsed;
    public static long Now() => Volatile.Read(ref samples) == null ? 0 : Stopwatch.GetTimestamp();

    // About 320 rounds: four events per delivery plus about ten per peer.
    public static int CapacityFor(int peers) => peers is 10 or 50 or 84 or 100
        ? 320 * (4 * peers * peers + 10 * peers) + 65536
        : throw new ArgumentOutOfRangeException(nameof(peers));

    private static bool compactMode;
    private static readonly int[] skipped = new int[Enum.GetValues<Stage>().Length];
    private static readonly int[] seen = new int[skipped.Length];
    private static readonly System.Collections.Generic.Dictionary<long, System.Collections.Generic.List<long>> commits = new();

    // The key never leaves the process. Include successful saves across reconnects.
    public static void Saved(long character)
    {
        if (Volatile.Read(ref samples) == null) return;
        lock (commits)
        {
            if (!commits.TryGetValue(character, out var times)) commits.Add(character, times = new());
            times.Add(Stopwatch.GetTimestamp());
        }
    }

    public static void Begin(int peers) => Begin(peers, false);

    public static void Begin(int peers, bool soak)
    {
        int total = CapacityFor(peers);
        int detailed = 320 * (peers * peers + 3 * peers) + 32768;
        if (samples != null) throw new InvalidOperationException("Timing already enabled");
        compactMode = soak;
        Array.Clear(seen);
        Array.Clear(skipped);
        lock (commits) commits.Clear();
        intervals = new Interval[total - detailed];
        Volatile.Write(ref samples, new Sample[detailed]);
    }

    public static bool Detailed(Stage kind) => kind is Stage.Receive or Stage.Send or Stage.Checkpoint or Stage.InputQueue;

    public static void End(Stage kind, long start)
    {
        if (start != 0) Record(kind, start, Stopwatch.GetTimestamp());
    }

    public static void EndCheckpoint(long start, long confirmationTicks)
    {
        if (start == 0) return;
        long end = Stopwatch.GetTimestamp();
        Record(Stage.Checkpoint, start, end);
        // Duration only. Anchor to the same start for inclusion in summary statistics.
        Record(Stage.CheckpointSql, start, end - confirmationTicks);
    }

    private static void Record(Stage kind, long start, long end)
    {
        if (start == 0) return;
        var buffer = Volatile.Read(ref samples);
        if (buffer == null) return;
        // In soak mode keep every slow delivery and one in sixteen fast events.
        // Separate omitted counts preserve exact coverage checks after drain.
        if (compactMode && (kind is Stage.Send or Stage.Encode or Stage.FeedQueue or Stage.OutputQueue)
            && end - start < Stopwatch.Frequency / 200
            && (Interlocked.Increment(ref seen[(int)kind]) & 15) != 0)
        {
            Interlocked.Increment(ref skipped[(int)kind]);
            return;
        }
        if (!Detailed(kind))
        {
            int slot = Interlocked.Increment(ref shortUsed) - 1;
            if ((uint)slot < intervals.Length) intervals[slot] = new Interval(kind, start, end);
            return;
        }
        int index = Interlocked.Increment(ref used) - 1;
        long pause = GC.GetTotalPauseDuration().Ticks;
        long pending = ThreadPool.PendingWorkItemCount;
        ThreadPool.GetAvailableThreads(out int available, out _);
        if ((uint)index < buffer.Length) buffer[index] = new Sample(kind, start, end, pause, pending, available);
    }

    public static void Export(Stream stream)
    {
        var buffer = Interlocked.Exchange(ref samples, null);
        int count = Interlocked.Exchange(ref used, 0);
        var compact = Interlocked.Exchange(ref intervals, null);
        int small = Interlocked.Exchange(ref shortUsed, 0);
        if (buffer == null || count > buffer.Length || compact == null || small > compact.Length) throw new InvalidOperationException("Incomplete timing trace");
        using var output = new BinaryWriter(stream, System.Text.Encoding.UTF8, true);
        output.Write(Stopwatch.Frequency);
        output.Write(checked(count + small));
        for (int i = 0; i < small; i++)
        {
            output.Write((byte)compact[i].Kind);
            output.Write(compact[i].Start);
            output.Write(compact[i].End);
        }
        for (int i = 0; i < count; i++)
        {
            output.Write((byte)buffer[i].Kind);
            output.Write(buffer[i].Start);
            output.Write(buffer[i].End);
            output.Write(buffer[i].Pause);
            output.Write(buffer[i].Pending);
            output.Write(buffer[i].Available);
        }
        output.Write(compactMode);
        foreach (int omitted in skipped) output.Write(omitted);
        lock (commits)
        {
            output.Write(commits.Count);
            foreach (var times in commits.Values)
            {
                output.Write(times.Count);
                foreach (long at in times) output.Write(at);
            }
            commits.Clear();
        }
    }
}
