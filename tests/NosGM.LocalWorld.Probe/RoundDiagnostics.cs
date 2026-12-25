using System.Diagnostics;
using System.Globalization;
using Timing = NosGm.Core.Networking.Modern.WorldTiming;
using Stage = NosGm.Core.Networking.Modern.WorldTiming.Stage;

// Windows loopback only. All processes share the same performance counter.
// Join timestamps after drain, outside the measured five-minute window.
internal sealed class RoundDiagnostics
{
    private sealed record Round(long Start, long Written, long First, long Last, long End,
        double ResetMs, long Pause, double Total);
    private readonly List<Round> windows = new();
    public object Summary { get; private set; }

    // Probe process only. Exercise the long-run writer in the short CI load.
    internal static void CheckCompactTrace()
    {
        Timing.Begin(10, true);
        for (int i = 0; i < 64; i++) Timing.End(Stage.Send, Timing.Now());
        Timing.End(Stage.Send, Timing.Now() - Stopwatch.Frequency);
        Timing.End(Stage.InputQueue, Timing.Now());
        using var stream = new MemoryStream();
        Timing.Export(stream);
        stream.Position = 0;
        using var reader = new BinaryReader(stream);
        if (reader.ReadInt64() != Stopwatch.Frequency) throw new InvalidDataException();
        int records = reader.ReadInt32(), sends = 0, inputs = 0, slow = 0;
        for (int i = 0; i < records; i++)
        {
            Stage stage = (Stage)reader.ReadByte();
            long start = reader.ReadInt64(), end = reader.ReadInt64();
            if (stage == Stage.Send)
            {
                sends++;
                if (end - start >= Stopwatch.Frequency) slow++;
            }
            if (stage == Stage.InputQueue) inputs++;
            if (Timing.Detailed(stage)) stream.Position += 20;
        }
        if (!reader.ReadBoolean()) throw new InvalidDataException();
        int skipped = 0;
        foreach (Stage stage in Enum.GetValues<Stage>())
        {
            int value = reader.ReadInt32();
            if (stage == Stage.Send) skipped = value;
            else if (value != 0) throw new InvalidDataException();
        }
        if (sends + skipped != 65 || skipped == 0 || slow == 0 || inputs != 1 ||
            reader.ReadInt32() != 0 || stream.Position != stream.Length)
            throw new InvalidDataException("Compact timing coverage");
        Console.WriteLine("[PASS] Foundation 40.2-G.3 compact trace counts and slow send retention");
    }

    public void Add(long start, long written, long first, long last, long end, double resetMs, long pause, double total)
        => windows.Add(new(start, written, first, last, end, resetMs, pause, total));

    private static double Ms(long ticks) => ticks * 1000d / Stopwatch.Frequency;
    private static string F(double value) => value.ToString("F4", CultureInfo.InvariantCulture);

    public void Export(string report, int rounds, int peers, int targetSeconds)
    {
        if (windows.Count != rounds || rounds == 0) throw new InvalidDataException();
        var stages = Enum.GetValues<Stage>();
        var maxima = new double[rounds, stages.Length];
        var pending = new long[rounds];
        var available = Enumerable.Repeat(int.MaxValue, rounds).ToArray();
        var pauses = new double[rounds];
        var checkpoints = new int[rounds];
        var commits = new int[rounds];
        var dispatches = new int[rounds];
        var bursts = new Dictionary<long, int>();
        var timeline = new List<(long Start, long End, Stage Kind)>();
        var firstReceive = Enumerable.Repeat(long.MaxValue, rounds).ToArray();
        var lastReceive = new long[rounds];
        var lastSend = new long[rounds];
        var totals = new int[stages.Length];
        var gc = new List<(long At, long Ticks)>();
        // Full durations, not clipped to a round. Drain saves are excluded.
        var durations = new Dictionary<Stage, List<double>>
        {
            [Stage.Checkpoint] = new(), [Stage.CheckpointConfirm] = new(), [Stage.CheckpointSql] = new(),
            [Stage.CheckpointOpen] = new(), [Stage.CheckpointCommit] = new(), [Stage.WorkerDispatch] = new(), [Stage.CheckpointQueue] = new()
        };
        using var input = new BinaryReader(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "World", "timings.bin")));
        if (input.ReadInt64() != Stopwatch.Frequency) throw new InvalidDataException();
        int samples = input.ReadInt32();
        if (samples <= 0 || samples > NosGm.Core.Networking.Modern.WorldTiming.CapacityFor(peers)) throw new InvalidDataException();
        for (int n = 0; n < samples; n++)
        {
            int kind = input.ReadByte();
            long start = input.ReadInt64(), end = input.ReadInt64();
            bool detailed = NosGm.Core.Networking.Modern.WorldTiming.Detailed((Stage)kind);
            long pause = detailed ? input.ReadInt64() : -1;
            long backlog = detailed ? input.ReadInt64() : 0;
            int workers = detailed ? input.ReadInt32() : int.MaxValue;
            if (kind >= stages.Length || start > end) throw new InvalidDataException();
            totals[kind]++;
            if (durations.TryGetValue((Stage)kind, out var measured) &&
                start >= windows[0].Start && start <= windows[^1].End)
            {
                measured.Add(Ms(end - start));
                if ((Stage)kind is Stage.Checkpoint or Stage.CheckpointCommit or Stage.WorkerDispatch or Stage.CheckpointQueue)
                    timeline.Add((start, end, (Stage)kind));
                if ((Stage)kind == Stage.Checkpoint)
                {
                    long bin = (start - windows[0].Start) * 10 / Stopwatch.Frequency;
                    bursts[bin] = bursts.GetValueOrDefault(bin) + 1;
                }
            }
            if ((Stage)kind == Stage.CheckpointSql) continue;
            if (pause >= 0) gc.Add((end, pause));
            // First window whose end falls on or after the event start.
            int lo = 0, hi = rounds;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (windows[mid].End < start) lo = mid + 1;
                else hi = mid;
            }
            for (int i = lo; i < rounds && windows[i].Start <= end; i++)
            {
                long overlap = Math.Min(windows[i].End, end) - Math.Max(windows[i].Start, start);
                maxima[i, kind] = Math.Max(maxima[i, kind], Ms(overlap));
                available[i] = Math.Min(available[i], workers);
                pending[i] = Math.Max(pending[i], backlog);
                if ((Stage)kind == Stage.Checkpoint) checkpoints[i]++;
                if ((Stage)kind == Stage.CheckpointCommit) commits[i]++;
                if ((Stage)kind == Stage.WorkerDispatch) dispatches[i]++;
                if ((Stage)kind == Stage.Receive)
                {
                    firstReceive[i] = Math.Min(firstReceive[i], start);
                    lastReceive[i] = Math.Max(lastReceive[i], start);
                }
                if ((Stage)kind == Stage.Send && end <= windows[i].End) lastSend[i] = Math.Max(lastSend[i], end);
            }
        }
        if (durations[Stage.Checkpoint].Count != durations[Stage.CheckpointSql].Count ||
            durations[Stage.CheckpointOpen].Count == 0 || durations[Stage.CheckpointCommit].Count == 0 ||
            durations[Stage.Checkpoint].Count == 0 || durations[Stage.CheckpointConfirm].Count == 0)
            throw new InvalidDataException("Missing checkpoint timings");
        if (durations[Stage.CheckpointQueue].Count == 0) throw new InvalidOperationException("Missing periodic queue coverage");
        if (durations[Stage.WorkerDispatch].Count == 0 || bursts.Values.Sum() != durations[Stage.Checkpoint].Count)
            throw new InvalidDataException("Missing dispatch or checkpoint coverage");
        bool sampled = input.ReadBoolean();
        if (sampled != (targetSeconds == 1800)) throw new InvalidDataException("Trace mode mismatch");
        var omitted = new int[stages.Length];
        foreach (var stage in stages)
        {
            int n = omitted[(int)stage] = input.ReadInt32();
            if (n < 0 || (n > 0 && (!sampled || stage is not (Stage.Send or Stage.Encode or Stage.FeedQueue or Stage.OutputQueue))))
                throw new InvalidDataException("Invalid sample accounting");
            totals[(int)stage] = checked(totals[(int)stage] + n);
        }
        if (sampled && omitted[(int)Stage.Send] == 0) throw new InvalidDataException("Soak sampling inactive");
        int characters = input.ReadInt32();
        if (characters != peers) throw new InvalidDataException("Missing character saves");
        var gaps = new List<double>();
        var savedRows = new List<string> { "peer,at_ms,gap_ms" };
        for (int peer = 1; peer <= characters; peer++)
        {
            int count = input.ReadInt32();
            long previous = 0;
            int captured = 0;
            for (int j = 0; j < count; j++)
            {
                long at = input.ReadInt64();
                if (at < previous) throw new InvalidDataException("Unordered saves");
                if (at < windows[0].Start || at > windows[^1].End) continue;
                string gap = "";
                if (previous != 0)
                {
                    gaps.Add(Ms(at - previous));
                    gap = F(gaps[^1]);
                }
                savedRows.Add($"{peer},{F(Ms(at - windows[0].Start))},{gap}");
                previous = at;
                captured++;
            }
            if (captured < 2) throw new InvalidDataException("Insufficient per-character saves");
        }
        File.WriteAllLines(Path.Combine(report, "saves.csv"), savedRows);
        if (input.BaseStream.Position != input.BaseStream.Length ||
            totals[(int)Stage.Fanout] != rounds * peers || totals[(int)Stage.InputQueue] != rounds * peers ||
            totals[(int)Stage.Send] < rounds * peers * peers || totals[(int)Stage.FeedQueue] < rounds * peers * peers)
            throw new InvalidDataException("Incomplete movement timing coverage");
        gc.Sort((a,b) => a.At.CompareTo(b.At));
        var csv = new List<string> {
            "round,start_s,total_ms,write_ms,first_read_ms,last_read_ms,validate_ms,reset_before_ms,probe_gc_ms," +
            "world_first_rx_ms,world_last_rx_ms,world_last_send_ms,world_gc_observed_ms,pending_max,workers_available_min,checkpoints,commits_overlapping,dispatches_overlapping," +
            string.Join(",", stages.Skip(1).Where(s => s != Stage.CheckpointSql).Select(s => s + "_ms"))
        };
        int cursor = 0;
        var lines = new List<string>();
        for (int i = 0; i < rounds; i++)
        {
            var w = windows[i];
            if (lastReceive[i] == 0 || available[i] == int.MaxValue) throw new InvalidDataException("No inbound timestamp");
            while (cursor < gc.Count && gc[cursor].At < w.Start) cursor++;
            long min = long.MaxValue, max = 0;
            while (cursor < gc.Count && gc[cursor].At <= w.End)
            {
                min = Math.Min(min, gc[cursor].Ticks);
                max = Math.Max(max, gc[cursor++].Ticks);
            }
            pauses[i] = Math.Max(0, max - min) / 10000d;
            var fields = new List<string> {
                (i+1).ToString(), F(Ms(w.Start - windows[0].Start) / 1000), F(w.Total),
                F(Ms(w.Written-w.Start)), F(Ms(w.First-w.Start)), F(Ms(w.Last-w.Start)),
                F(Ms(w.End-w.Last)), F(w.ResetMs), F(w.Pause / 10000d),
                F(Ms(firstReceive[i]-w.Start)), F(Ms(lastReceive[i]-w.Start)),
                lastSend[i] == 0 ? "" : F(Ms(lastSend[i]-w.Start)), F(pauses[i]),
                pending[i].ToString(), available[i].ToString(), checkpoints[i].ToString(), commits[i].ToString(), dispatches[i].ToString()
            };
            for (int j = 1; j < stages.Length; j++) if ((Stage)j != Stage.CheckpointSql) fields.Add(F(maxima[i,j]));
            lines.Add(string.Join(",", fields));
        }
        csv.AddRange(lines);
        File.WriteAllLines(Path.Combine(report, "rounds.csv"), csv);
        File.WriteAllLines(Path.Combine(report, "timeline.csv"),
            timeline.OrderBy(e => e.Start).Select(e =>
                $"{e.Kind},{F(Ms(e.Start-windows[0].Start))},{F(Ms(e.End-e.Start))}")
                .Prepend("stage,start_ms,duration_ms"));
        var slowest = Enumerable.Range(0, rounds).OrderByDescending(i => windows[i].Total).ToArray();
        int[] slow = slowest.Where(i => windows[i].Total >= 100).ToArray();
        int[] withSave = slowest.Where(i => checkpoints[i] > 0).ToArray();
        var periods = Enumerable.Range(0, targetSeconds / 300).Select(k =>
        {
            var indices = Enumerable.Range(0, rounds).Where(i =>
                Math.Min(targetSeconds / 300 - 1, (int)((windows[i].Start - windows[0].Start) / Stopwatch.Frequency / 300)) == k).ToArray();
            if (indices.Length == 0) throw new InvalidDataException("Empty load window");
            return new { minute = k * 5, rounds = indices.Length,
                fullRoundMs = LoadRun.Stats(indices.Select(i => windows[i].Total).ToList()),
                slow100ms = indices.Count(i => windows[i].Total >= 100),
                inputQueueMaxPerRoundMs = LoadRun.Stats(indices.Select(i => maxima[i,(int)Stage.InputQueue]).ToList()),
                peakPendingWorkItems = indices.Max(i => pending[i]),
                minAvailableWorkers = indices.Min(i => available[i]),
                checkpoints = timeline.Count(t => t.Kind == Stage.Checkpoint &&
                    Math.Min(targetSeconds / 300 - 1, (int)((t.Start - windows[0].Start) / Stopwatch.Frequency / 300)) == k) };
        }).ToArray();
        Summary = new {
            periods, sampled, saveGapMs = LoadRun.Stats(gaps),
            omittedFastEvents = stages.ToDictionary(s => s.ToString(), s => omitted[(int)s]),
            traceBytes = input.BaseStream.Length,
            traceCounts = stages.ToDictionary(s => s.ToString(), s => totals[(int)s]),
            samples, traceCapacity = NosGm.Core.Networking.Modern.WorldTiming.CapacityFor(peers),
            checkpointMs = LoadRun.Stats(durations[Stage.Checkpoint]),
            checkpointConfirmMs = LoadRun.Stats(durations[Stage.CheckpointConfirm]),
            checkpointSqlMs = LoadRun.Stats(durations[Stage.CheckpointSql]),
            checkpointOpenMs = LoadRun.Stats(durations[Stage.CheckpointOpen]),
            checkpointCommitMs = LoadRun.Stats(durations[Stage.CheckpointCommit]),
            checkpointQueueMs = LoadRun.Stats(durations[Stage.CheckpointQueue]),
            workerDispatchMs = LoadRun.Stats(durations[Stage.WorkerDispatch]),
            peakCheckpointStarts100ms = bursts.Values.Max(),
            firstWorldReceiveMs = LoadRun.Stats(windows.Select((w,i) => Ms(firstReceive[i]-w.Start)).ToList()),
            slowWithCommit = slow.Count(i => commits[i] > 0),
            slowWithDispatchWait25ms = slow.Count(i => maxima[i,(int)Stage.WorkerDispatch] >= 25),
            slow100ms = slow.Length, withCheckpoint = withSave.Length,
            slowWithCheckpoint = slow.Count(i => checkpoints[i] > 0),
            slowWithGateWait100ms = slow.Count(i => Math.Max(maxima[i,(int)Stage.RouteGate], maxima[i,(int)Stage.StepGate]) >= 100),
            slowAfterReset = slow.Count(i => windows[i].ResetMs > 0),
            worstRound = slowest[0]+1, observedWorldGcMaxMs = pauses.Max(),
            stageMaxMs = stages.Skip(1).Where(s => s != Stage.CheckpointSql).ToDictionary(s => s.ToString(),
                s => Math.Round(slowest.Max(i => maxima[i,(int)s]), 4))
        };
        Console.WriteLine("[TIMING] " + csv[0]);
        foreach (int i in slowest.Take(5)) Console.WriteLine("[TIMING] " + lines[i]);
        Console.WriteLine("[PASS] Foundation 40.2-A.1 trace coverage and ordered round report");
    }
}
