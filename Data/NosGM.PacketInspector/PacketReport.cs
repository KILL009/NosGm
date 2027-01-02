using System.Text.Json;

namespace NosGM.PacketInspector;

public enum InspectorHost { Login, World }

/// <summary>Local lab only. Serialize detached snapshots off the socket callbacks.</summary>
public sealed class PacketReport : IAsyncDisposable
{
    private readonly PeriodicTimer timer = new(TimeSpan.FromMilliseconds(500));
    private readonly string path;
    private readonly string prefix;
    private readonly Task writer;
    public PacketTrace Trace { get; }

    private PacketReport(string directory, InspectorHost host)
    {
        Trace = new PacketTrace(host == InspectorHost.World);
        path = Path.Combine(directory, host + ".js");
        prefix = "window.NosGM" + host + " = ";
        writer = PublishAsync();
    }

    public static PacketReport? Start(InspectorHost host)
    {
        string? directory = Environment.GetEnvironmentVariable("NOSGM_LAB_INSPECTOR_DIR");
        return string.IsNullOrEmpty(directory) ? null : new PacketReport(directory, host);
    }

    private async Task PublishAsync()
    {
        while (true)
        {
            bool finished = !await timer.WaitForNextTickAsync().ConfigureAwait(false);
            try
            {
                var state = new { finished, snapshot = Trace.Capture() };
                // The assignment contains only numeric counters, booleans and fixed labels.
                string content = prefix + JsonSerializer.Serialize(state, JsonSerializerOptions.Web);
                await File.WriteAllTextAsync(path + ".tmp", content).ConfigureAwait(false);
                for (int attempt = 0; ; attempt++)
                {
                    try { File.Move(path + ".tmp", path, true); break; }
                    catch (IOException) when (finished && attempt < 3)
                    {
                        await Task.Delay(50).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A locked file may be readable again next tick. Never fail a session on report I/O.
                if (finished) Console.Error.WriteLine("PacketInspector could not save the final snapshot.");
            }
            if (finished) return;
        }
    }

    public async ValueTask DisposeAsync()
    {
        timer.Dispose();
        await writer.ConfigureAwait(false);
    }
}
