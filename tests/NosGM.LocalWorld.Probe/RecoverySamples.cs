using System.Diagnostics;

// Only sample the exact children of this run. Do not include unrelated SQL instances.
internal sealed class RecoverySamples
{
    private readonly (string Role, Process Process)[] targets;
    private readonly List<(double Cpu, long Working, long Private)>[] series;
    private readonly Stopwatch clock = new();

    public RecoverySamples(Process[] worlds, Process authority, Process sql, Process probe)
    {
        targets = worlds.Select((p, i) => ($"World{i+1}", p)).Concat(new[]
            { ("Authority", authority), ("LocalDB", sql), ("Probe", probe) }).ToArray();
        series = targets.Select(_ => new List<(double, long, long)>()).ToArray();
    }

    private void Sample()
    {
        for (int i = 0; i < targets.Length; i++)
        {
            Process process = targets[i].Process;
            process.Refresh();
            series[i].Add((process.TotalProcessorTime.TotalMilliseconds, process.WorkingSet64, process.PrivateMemorySize64));
        }
    }

    private async Task Monitor(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        try
        {
            while (await timer.WaitForNextTickAsync(token)) Sample();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    public async Task<object> MeasureAsync(Func<Task> run)
    {
        using var stop = new CancellationTokenSource();
        Sample();
        clock.Start();
        var sampler = Monitor(stop.Token);
        try { await run(); }
        finally
        {
            stop.Cancel();
            await sampler;
            clock.Stop();
        }
        Sample();
        return new
        {
            durationMs = clock.ElapsedMilliseconds,
            samples = series[0].Count,
            processes = targets.Select((t, i) => new
            {
                role = t.Role,
                cpuMs = Math.Round(series[i][^1].Cpu - series[i][0].Cpu, 2),
                peakWorkingMiB = Math.Round(series[i].Max(s => s.Working) / 1048576d, 2),
                peakPrivateMiB = Math.Round(series[i].Max(s => s.Private) / 1048576d, 2)
            }).ToArray()
        };
    }
}
