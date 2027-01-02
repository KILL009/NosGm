using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;
using static SyntheticWorldFrames;

internal static class LoadRun
{
    internal sealed class Peer : IDisposable
    {
        public readonly TcpClient Socket = new(AddressFamily.InterNetwork) { NoDelay = true };
        public StreamReader Reader;
        public int Session, Sequence = 2;
        public void Dispose() { Socket.Dispose(); Reader?.Dispose(); }
    }

    internal static object Stats(List<double> data)
    {
        if (data.Count == 0) return null;
        var sorted = data.Order().ToArray();
        double P(int n) => Math.Round(sorted[(int)Math.Ceiling(n * sorted.Length / 100d) - 1], 3);
        return new { count = data.Count, p50 = P(50), p95 = P(95), p99 = P(99), max = P(100) };
    }

    public static async Task Execute(Process host, int sqlPid, (long Account, long Character)[] rows,
        Func<int, Task<int>> authenticate, Func<int, int, Task> permit,
        Func<TcpClient, int, int, Task> connect, Func<int, int, Task> released, CancellationToken token)
    {
        bool sharedCatalog = Environment.GetEnvironmentVariable("NOSGM_SHARED_LAB") == "1";
        long? deadlocks = null, clusterDeadlocks = null;
        int count = rows.Length;
        if (count == 10) RoundDiagnostics.CheckCompactTrace();
        int targetSeconds = Environment.GetEnvironmentVariable("NOSGM_LOAD_SECONDS") == "1800" ? 1800 : 300;
        int resets = targetSeconds / 60 - 1;
        bool sqlPooling = Environment.GetEnvironmentVariable("NOSGM_LAB_SQL_POOLING") != "0";
        var report = Environment.GetEnvironmentVariable("NOSGM_REPORT_DIR");
        using var auth = Process.GetProcessById(int.Parse(Environment.GetEnvironmentVariable("NOSGM_AUTH_PID")));
        using var sql = Process.GetProcessById(sqlPid);
        using var probe = Process.GetCurrentProcess();
        var processes = new[] { host, auth, sql, probe };
        string[] names = { "World", "Authority", "LocalDB", "Probe" };
        var peers = new Peer[count];
        var x = new int[count];
        var login = new List<double>();
        var entry = new List<double>();
        var fanout = new List<double>();
        var recovery = new List<double>();
        var clock = new Stopwatch();
        var startUtc = DateTime.UtcNow;
        var samples = new List<(double Time, int Index, double Cpu, long Ws, long Private, int Threads)>();
        int rounds = 0, moves = 0, deliveries = 0, saved = 0, releases = 0;
        int[] collections = null;
        long? allocated = null;
        object sqlWaitMs = null, sqlFiles = null;
        bool passed = false;
        string phase = "setup";
        string Position(int i) => $"{rows[i].Character},{x[i]},0";
        void Check(bool ok, string label)
        {
            if (ok) return;
            phase = label;
            throw new InvalidOperationException(label);
        }
        async Task<string> Read(int i)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            var line = await peers[i].Reader.ReadLineAsync(deadline.Token);
            Check(line != null, "unexpected EOF");
            return line;
        }
        async Task Join(int i)
        {
            phase = "login";
            var peer = peers[i] = new Peer();
            var timer = Stopwatch.StartNew();
            peer.Session = await authenticate(i);
            await permit(i, peer.Session);
            login.Add(timer.Elapsed.TotalMilliseconds);
            timer.Restart();
            phase = "entry";
            await connect(peer.Socket, i, peer.Session);
            peer.Reader = new StreamReader(peer.Socket.GetStream());
            var initial = await Read(i);
            Check(initial.StartsWith("Initial|", StringComparison.Ordinal), "initial frame");
            var others = Enumerable.Range(0, count).Where(j => j != i && peers[j] != null).ToArray();
            Check(initial[8..].Split(';', StringSplitOptions.RemoveEmptyEntries).Order()
                .SequenceEqual(others.Select(Position).Order()), "initial membership");
            foreach (int j in others) Check(await Read(j) == "Enter|" + Position(i), "peer arrival");
            entry.Add(timer.Elapsed.TotalMilliseconds);
        }
        async Task Reset(int i)
        {
            phase = "reset";
            var timer = Stopwatch.StartNew();
            var old = peers[i];
            old.Socket.Client.LingerState = new LingerOption(true, 0);
            old.Dispose();
            peers[i] = null;
            for (int j = 0; j < count; j++)
                if (j != i) Check(await Read(j) == "Leave|" + Position(i), "departure");
            await released(i, old.Session);
            releases++;
            await Join(i);
            recovery.Add(timer.Elapsed.TotalMilliseconds);
        }
        var diagnostics = new RoundDiagnostics();
        double previousReset = 0;
        async Task Round()
        {
            phase = "movement";
            var timer = Stopwatch.StartNew();
            long started = Stopwatch.GetTimestamp();
            long pause = GC.GetTotalPauseDuration().Ticks;
            var writes = new Task[count];
            for (int i = 0; i < count; i++)
            {
                var p = peers[i];
                x[i] ^= 1;
                byte[] packet = PacketFrame($"{p.Sequence++} walk {x[i]} 0 0 10", p.Session);
                writes[i] = p.Socket.GetStream().WriteAsync(packet.AsMemory(), token).AsTask();
            }
            await Task.WhenAll(writes);
            long written = Stopwatch.GetTimestamp();
            long first = long.MaxValue, last = 0;
            var arrivals = new long[count];
            var expected = Enumerable.Range(0, count).Select(i => "Move|" + Position(i)).ToHashSet();
            async Task<string[]> Receive(int i)
            {
                var frames = new string[count];
                for (int k = 0; k < count; k++)
                {
                    frames[k] = await Read(i);
                    if (k == 0) arrivals[i] = Stopwatch.GetTimestamp();
                }
                return frames;
            }
            var batches = await Task.WhenAll(Enumerable.Range(0, count).Select(Receive));
            last = Stopwatch.GetTimestamp();
            first = arrivals.Min();
            Check(expected.SetEquals(batches[0]) && batches.All(b => b.SequenceEqual(batches[0])), "fanout mismatch");
            fanout.Add(timer.Elapsed.TotalMilliseconds);
            diagnostics.Add(started, written, first, last, Stopwatch.GetTimestamp(), previousReset,
                GC.GetTotalPauseDuration().Ticks - pause, fanout[^1]);
            previousReset = 0;
            moves += count;
            deliveries += count * count;
            rounds++;
        }
        void Sample()
        {
            for (int i = 0; i < processes.Length; i++)
            {
                var p = processes[i];
                p.Refresh();
                samples.Add((clock.Elapsed.TotalSeconds, i, p.TotalProcessorTime.TotalSeconds, p.WorkingSet64, p.PrivateMemorySize64, p.Threads.Count));
            }
        }
        try
        {
            Check(count is 10 or 50 or 84 or 100 && rows.Select(r => r.Character).Distinct().Count() == count &&
                sql.ProcessName.Equals("sqlservr", StringComparison.OrdinalIgnoreCase), "fixture identity");
            for (int i = 0; i < count; i++) await Join(i);
            phase = "channel barrier";
            var barrier = Environment.GetEnvironmentVariable("NOSGM_LAB_BARRIER");
            if (sharedCatalog) Check(barrier != null, "shared barrier");
            if (barrier != null)
            {
                int channels = int.Parse(Environment.GetEnvironmentVariable("NOSGM_LAB_CHANNELS"));
                int index = int.Parse(Environment.GetEnvironmentVariable("NOSGM_LAB_CHANNEL"));
                Check(channels is 2 or 3 && index >= 0 && index < channels, "channel configuration");
                if (sharedCatalog)
                    Check(channels == 3 && rows.All(row => row.Account > index * count && row.Account <= (index+1) * count &&
                        row.Character > index * count && row.Character <= (index+1) * count), "shared fixture partition");
                else Check(rows.All(row => row.Account > index * 1000 && row.Account < (index + 1) * 1000 &&
                    row.Character > index * 1000 && row.Character < (index + 1) * 1000), "distinct channel identities");
                File.WriteAllText(Path.Combine(barrier, "ready-" + index), "");
                var waiting = Stopwatch.StartNew();
                while (Directory.GetFiles(barrier, "ready-*").Length < channels)
                {
                    Check(waiting.Elapsed < TimeSpan.FromSeconds(20), "channel barrier");
                    await Task.Delay(100, token);
                }

            }
            if (sharedCatalog)
            {
                phase = "cross-channel ownership";
                await host.StandardInput.WriteLineAsync($"verify {rows[0].Account} {peers[0].Session}");
                await host.StandardInput.FlushAsync(token);
                Check(await host.StandardOutput.ReadLineAsync(token) == "OWNERSHIP_OK", "duplicate, write and release denied");
                Console.WriteLine("[PASS] Foundation 40.2-H foreign admission, checkpoint and release denied");
            }
            await host.StandardInput.WriteLineAsync("begin");
            await host.StandardInput.FlushAsync(token);
            Check(await host.StandardOutput.ReadLineAsync(token) == (sqlPooling ? "MEASURING POOLED" : "MEASURING"), "metrics handshake");
            startUtc = DateTime.UtcNow;
            clock.Start();
            Sample();
            int nextReset = 60, nextProgress = 30;
            while (clock.Elapsed.TotalSeconds < targetSeconds)
            {
                double begin = clock.Elapsed.TotalSeconds;
                if (begin >= nextReset && nextReset < targetSeconds)
                {
                    if (x[0] == 0)
                    {
                        await Round();
                        await Task.Delay(200, token);
                    }
                    await Reset(nextReset / 60 - 1);
                    previousReset = recovery[^1];
                    nextReset += 60;
                }
                await Round();
                double wait = Math.Min(begin + 1, targetSeconds) - clock.Elapsed.TotalSeconds;
                if (wait > 0) await Task.Delay(TimeSpan.FromSeconds(wait), token);
                Sample();
                if (clock.Elapsed.TotalSeconds >= nextProgress)
                {
                    Console.WriteLine($"[LOAD] {clock.Elapsed.TotalSeconds:F1}s rounds={rounds} deliveries={deliveries} reconnects={recovery.Count}");
                    nextProgress += 30;
                }
            }
            // End on a non-spawn tile so an omitted SQL update cannot pass.
            if (x[0] == 0)
            {
                await Task.Delay(200, token);
                await Round();
                Sample();
            }
            clock.Stop();
            phase = "drain";
            await host.StandardInput.WriteLineAsync("stop");
            await host.StandardInput.FlushAsync(token);
            var output = (await host.StandardOutput.ReadToEndAsync(token)).Split('\n').Select(s => s.Trim()).ToArray();
            await host.WaitForExitAsync(token);
            Check(host.ExitCode == 0, "host exit");
            var gc = output.Single(s => s.StartsWith("GC ", StringComparison.Ordinal)).Split(' ');
            allocated = long.Parse(gc[1]);
            collections = gc.Skip(2).Select(int.Parse).ToArray();
            if (sharedCatalog)
            {
                long delta = long.Parse(output.Single(line => line.StartsWith("DEADLOCKS ", StringComparison.Ordinal)).Split(' ')[1]);
                if (delta >= 0) deadlocks = delta;
                Check(delta is -1 or 0, "SQL deadlock detected");
                if (Environment.GetEnvironmentVariable("NOSGM_LAB_CHANNEL") == "0")
                {
                    clusterDeadlocks = long.Parse(output.Single(line => line.StartsWith("XEDEADLOCKS ", StringComparison.Ordinal)).Split(' ')[1]);
                    Check(clusterDeadlocks == 0, "shared SQL deadlocks through drain");
                }
            }
            var waits = output.Single(s => s.StartsWith("WAITS ", StringComparison.Ordinal))
                .Split(' ').Skip(1).Select(long.Parse).ToArray();
            Check(waits.Length == 3 && waits.All(v => v >= 0), "private SQL wait counters");
            sqlWaitMs = new { writeLog = waits[0], locks = waits[1], pageIoLatch = waits[2] };
            var files = output.Where(line => line.StartsWith("FILEIO ", StringComparison.Ordinal))
                .Select(line =>
                {
                    var f = line.Split(' ');
                    Check(f.Length == 9 && (f[2] is "ROWS" or "LOG") &&
                        (f[3] == "?" || (f[3].Length == 2 && char.IsAsciiLetter(f[3][0]) && f[3][1] == ':')),
                        "private file counter format");
                    long writes = long.Parse(f[4]), bytes = long.Parse(f[5]), stall = long.Parse(f[6]);
                    long initial = long.Parse(f[7]), final = long.Parse(f[8]);
                    Check(writes >= 0 && bytes >= 0 && stall >= 0 && initial > 0 && final > 0, "SQL file counters");
                    return new { fileId = int.Parse(f[1]), kind = f[2], drive = f[3], writes, bytes, stallMs = stall,
                        meanWriteMs = writes == 0 ? (double?)null : Math.Round((double)stall / writes, 4),
                        initialKiB = initial * 8, finalKiB = final * 8, growthKiB = (final-initial) * 8 };
                }).ToArray();
            Check(files.Any(f => f.kind == "LOG") && files.Any(f => f.kind == "ROWS") &&
                files.Select(f => f.fileId).Distinct().Count() == files.Length, "SQL data and log coverage");
            sqlFiles = files;
            var positions = output.Where(s => s.StartsWith("SAVED ", StringComparison.Ordinal)).ToArray();
            Check(positions.Length == count, "SQL count");
            for (int i = 0; i < count; i++)
            {
                Check(positions.Contains($"SAVED {rows[i].Account} {x[i]} 0"), "SQL position");
                saved++;
                await released(i, peers[i].Session);
                releases++;
            }
            Check(moves == rounds * count && deliveries == rounds * count * count, "exact movement and delivery totals");
            Check(recovery.Count == resets && rounds >= targetSeconds * 9 / 10 && releases == count + resets, "load completion");
            phase = "diagnostics";
            diagnostics.Export(report, rounds, count, targetSeconds);
            Console.WriteLine($"[PASS] Foundation 40.2-G.3 {targetSeconds / 300} windows, checkpoint gaps and input coverage");
            Console.WriteLine("[PASS] Foundation 40.2-G.1 per-file SQL and worker timing coverage");
            passed = true;
            phase = "complete";
        }
        finally
        {
            clock.Stop();
            foreach (var peer in peers) peer?.Dispose();
            var csv = new List<string> { "seconds,process,cpu_percent,working_set_bytes,private_bytes,threads" };
            var resources = new Dictionary<string, object>();
            for (int i = 0; i < names.Length; i++)
            {
                var s = samples.Where(v => v.Index == i).ToArray();
                if (s.Length < 2) continue;
                double Cpu(int a, int b) => 100 * (s[b].Cpu - s[a].Cpu) / (s[b].Time - s[a].Time) / Environment.ProcessorCount;
                for (int j = 1; j < s.Length; j++)
                    csv.Add(FormattableString.Invariant($"{s[j].Time:F3},{names[i]},{Cpu(j-1,j):F4},{s[j].Ws},{s[j].Private},{s[j].Threads}"));
                resources[names[i]] = new { cpuPercent = Math.Round(Cpu(0, s.Length - 1), 4),
                    windows = Enumerable.Range(0, targetSeconds / 300).Select(k =>
                    {
                        var span = s.Where(v => v.Time >= k * 300 && (k == targetSeconds / 300 - 1 || v.Time < (k+1)*300)).ToArray();
                        return span.Length == 0 ? null : new { minute = 5*k, privateStart = span[0].Private,
                            privateEnd = span[^1].Private, peakWorkingSet = span.Max(v => v.Ws),
                            threadsStart = span[0].Threads, threadsEnd = span[^1].Threads, peakThreads = span.Max(v => v.Threads) };
                    }).ToArray(),
                    peakSampledWorkingSetBytes = s.Max(v => v.Ws), peakSampledPrivateBytes = s.Max(v => v.Private) };
            }
            File.WriteAllLines(Path.Combine(report, "resources.csv"), csv);
            if (!passed) Console.Error.WriteLine($"Load failed during {phase} after {rounds} rounds");
            var summary = new { passed, phase, targetSeconds, sharedCatalog, deadlocks, clusterDeadlocks, diagnostics = diagnostics.Summary, startUtc, clients = count, channel = 1 + int.Parse(Environment.GetEnvironmentVariable("NOSGM_LAB_CHANNEL") ?? "0"), sqlPooling, sqlWaitMs, sqlFiles, seconds = clock.Elapsed.TotalSeconds,
                rounds, moves, deliveries, reconnects = recovery.Count, saved, releases,
                loginMs = Stats(login), entryMs = Stats(entry), fullRoundMs = Stats(fanout),
                reconnectMs = Stats(recovery), worldAllocatedBytes = allocated, worldGcCollections = collections, resources };
            string json = JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(Path.Combine(report, "summary.json"), json);
            Console.WriteLine(json);
        }
        Console.WriteLine($"[PASS] Foundation 40.2 {count} peers, ordered movement, reconnects, SQL and drain");
    }
}
