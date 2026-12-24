using System.Diagnostics;
using System.Globalization;
using Stage = NosGm.Core.Networking.Modern.WorldTiming.Stage;

// Windows loopback only. All processes share the same performance counter.
// Join timestamps after drain, outside the measured five-minute window.
internal sealed class RoundDiagnostics
{
    private sealed record Round(long Start, long Written, long First, long Last, long End,
        double ResetMs, long Pause, double Total);
    private readonly List<Round> windows = new();
    public object Summary { get; private set; }

    public void Add(long start, long written, long first, long last, long end, double resetMs, long pause, double total)
        => windows.Add(new(start, written, first, last, end, resetMs, pause, total));

    private static double Ms(long ticks) => ticks * 1000d / Stopwatch.Frequency;
    private static string F(double value) => value.ToString("F4", CultureInfo.InvariantCulture);

    public void Export(string report, int rounds)
    {
        if (windows.Count != rounds || rounds == 0) throw new InvalidDataException();
        var stages = Enum.GetValues<Stage>();
        var maxima = new double[rounds, stages.Length];
        var pending = new long[rounds];
        var available = Enumerable.Repeat(int.MaxValue, rounds).ToArray();
        var pauses = new double[rounds];
        var checkpoints = new int[rounds];
        var firstReceive = Enumerable.Repeat(long.MaxValue, rounds).ToArray();
        var lastReceive = new long[rounds];
        var lastSend = new long[rounds];
        var totals = new int[stages.Length];
        var gc = new List<(long At, long Ticks)>();
        using var input = new BinaryReader(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "World", "timings.bin")));
        if (input.ReadInt64() != Stopwatch.Frequency) throw new InvalidDataException();
        int samples = input.ReadInt32();
        if (samples is <= 0 or > 262144) throw new InvalidDataException();
        for (int n = 0; n < samples; n++)
        {
            int kind = input.ReadByte();
            long start = input.ReadInt64(), end = input.ReadInt64(), pause = input.ReadInt64();
            long backlog = input.ReadInt64();
            int workers = input.ReadInt32();
            if (kind >= stages.Length || start > end) throw new InvalidDataException();
            totals[kind]++;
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
                if ((Stage)kind == Stage.Receive)
                {
                    firstReceive[i] = Math.Min(firstReceive[i], start);
                    lastReceive[i] = Math.Max(lastReceive[i], start);
                }
                if ((Stage)kind == Stage.Send && end <= windows[i].End) lastSend[i] = Math.Max(lastSend[i], end);
            }
        }
        if (input.BaseStream.Position != input.BaseStream.Length ||
            totals[(int)Stage.Fanout] != rounds * 10 || totals[(int)Stage.InputQueue] != rounds * 10 ||
            totals[(int)Stage.Send] < rounds * 100 || totals[(int)Stage.FeedQueue] < rounds * 100)
            throw new InvalidDataException("Incomplete movement timing coverage");
        gc.Sort((a,b) => a.At.CompareTo(b.At));
        var csv = new List<string> {
            "round,start_s,total_ms,write_ms,first_read_ms,last_read_ms,validate_ms,reset_before_ms,probe_gc_ms," +
            "world_first_rx_ms,world_last_rx_ms,world_last_send_ms,world_gc_observed_ms,pending_max,workers_available_min,checkpoints," +
            string.Join(",", stages.Skip(1).Select(s => s + "_ms"))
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
                pending[i].ToString(), available[i].ToString(), checkpoints[i].ToString()
            };
            for (int j = 1; j < stages.Length; j++) fields.Add(F(maxima[i,j]));
            lines.Add(string.Join(",", fields));
        }
        csv.AddRange(lines);
        File.WriteAllLines(Path.Combine(report, "rounds.csv"), csv);
        var slowest = Enumerable.Range(0, rounds).OrderByDescending(i => windows[i].Total).ToArray();
        int[] slow = slowest.Where(i => windows[i].Total >= 100).ToArray();
        int[] withSave = slowest.Where(i => checkpoints[i] > 0).ToArray();
        Summary = new {
            samples, slow100ms = slow.Length, withCheckpoint = withSave.Length,
            slowWithCheckpoint = slow.Count(i => checkpoints[i] > 0),
            slowWithGateWait100ms = slow.Count(i => Math.Max(maxima[i,(int)Stage.RouteGate], maxima[i,(int)Stage.StepGate]) >= 100),
            slowAfterReset = slow.Count(i => windows[i].ResetMs > 0),
            worstRound = slowest[0]+1, observedWorldGcMaxMs = pauses.Max(),
            stageMaxMs = stages.Skip(1).ToDictionary(s => s.ToString(),
                s => Math.Round(slowest.Max(i => maxima[i,(int)s]), 4))
        };
        Console.WriteLine("[TIMING] " + csv[0]);
        foreach (int i in slowest.Take(5)) Console.WriteLine("[TIMING] " + lines[i]);
        Console.WriteLine("[PASS] Foundation 40.2-A.1 trace coverage and ordered round report");
    }
}
