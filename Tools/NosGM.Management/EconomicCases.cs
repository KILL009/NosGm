using NosGm.Data.Management;
using System.Text.Json;

namespace NosGM.Management;

internal sealed record CaseAction(Guid OperationId, string Kind, string Action, int Version);
internal sealed record CaseEvent(long Actor, DateTimeOffset Utc, string Action);
internal sealed record EconomicCase(EconomyEntry Evidence, string Priority, List<CaseEvent> History);

internal sealed class EconomicCases(string directory)
{
    private readonly object gate = new();

    internal IResult Handle(long character, long actor, ManagementPage<EconomyEntry> page,
        CaseAction action, Func<bool> current)
    {
        lock (gate)
        {
            if (!current()) return Results.StatusCode(401);
            string path = Path.Combine(directory, $"economy-{character}.json");
            string temp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                List<EconomicCase> cases;
                try
                {
                    using var input = File.OpenRead(path);
                    if (input.Length > 4194304) return Results.StatusCode(503);
                    cases = JsonSerializer.Deserialize<List<EconomicCase>>(input);
                }
                catch (FileNotFoundException) { cases = new(); }
                if (cases == null || cases.Any(x => x?.Evidence?.Signal == null || x.History == null ||
                    x.History.Count == 0 || x.History.Any(e => e == null))) return Results.StatusCode(503);
                if (action == null)
                    return Results.Json(new { data = new { page.Items, page.HasMore, cases } });

                var entry = cases.SingleOrDefault(x => x.Evidence.OperationId == action.OperationId &&
                    x.Evidence.Kind == action.Kind);
                if (action.Action == "Open")
                {
                    var evidence = page.Items.SingleOrDefault(x => x.OperationId == action.OperationId && x.Kind == action.Kind);
                    if (evidence?.Signal == null || entry != null || action.Version != 0 || cases.Count >= 256)
                        return Results.Conflict();
                    entry = new(evidence, evidence.Signal is "GoldMismatch" or "StockMismatch" ? "High" : "Normal", new());
                    cases.Add(entry);
                }
                else
                {
                    if (entry == null || entry.History.Count != action.Version || entry.History.Count >= 64)
                        return Results.Conflict();
                    bool closed = entry.History[^1].Action is "Resolved" or "Dismissed";
                    if (closed ? action.Action != "Reopen" : action.Action is not ("Resolved" or "Dismissed"))
                        return Results.Conflict();
                }
                entry.History.Add(new(actor, DateTimeOffset.UtcNow, action.Action));
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(output, cases);
                    if (output.Length > 4194304) return Results.StatusCode(503);
                    output.Flush(true);
                }
                if (!current()) return Results.StatusCode(401);
                File.Move(temp, path, true);
                return Results.Ok();
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                return Results.StatusCode(503);
            }
            finally
            {
                try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }
}
