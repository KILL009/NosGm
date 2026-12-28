using NosGm.Data.Management;
using System.Text.Json;

namespace NosGM.Management;

internal sealed record CaseAction(Guid OperationId, string Kind, string Action, int Version, string ExpectedOwner = null);
internal sealed record CaseEvent(long Actor, DateTimeOffset Utc, string Action);
internal sealed record EconomicCase(EconomyEntry Evidence, string Priority, List<CaseEvent> History)
{
    public long? Assignee => History[^1].Action is "Claim" or "Takeover" ? History[^1].Actor : null;
}

internal sealed class EconomicCases(string directory)
{
    private readonly object gate = new();

    private static List<EconomicCase> Load(string path)
    {
        try
        {
            using var input = File.OpenRead(path);
            if (input.Length > 4194304) throw new InvalidDataException();
            var cases = JsonSerializer.Deserialize<List<EconomicCase>>(input);
            if (cases == null || cases.Count > 256 || cases.Any(x => x?.Evidence?.Signal == null ||
                x.History == null || x.History.Count is 0 or > 64 || x.History.Any(e => e == null)))
                throw new InvalidDataException();
            return cases;
        }
        catch (FileNotFoundException) { return new(); }
    }

    internal IResult Inbox(int batch, Func<long, ManagementReadStatus> authorize, Func<bool> current)
    {
        const int size = 8;
        try
        {
            var ids = Directory.EnumerateFiles(directory, "economy-*.json")
                .Select(path => long.TryParse(Path.GetFileNameWithoutExtension(path)[8..], out var id) ? id : 0)
                .Where(id => id > 0).Distinct().OrderBy(id => id).Skip(batch * size).Take(size + 1).ToArray();
            var items = new List<object>();
            foreach (var characterId in ids.Take(size))
            {
                if (!current()) return Results.StatusCode(401);
                var access = authorize(characterId);
                if (access is ManagementReadStatus.Forbidden or ManagementReadStatus.NotFound) continue;
                if (access != ManagementReadStatus.Ok) return Results.StatusCode(503);
                lock (gate)
                {
                    foreach (var entry in Load(Path.Combine(directory, $"economy-{characterId}.json")))
                    {
                        var last = entry.History[^1];
                        items.Add(new { characterId, entry.Evidence.OperationId, entry.Evidence.Kind, entry.Priority,
                            entry.Assignee, last.Utc, last.Action, entry.Evidence.Signal });
                    }
                }
            }
            return current() ? Results.Json(new { items, hasMore = ids.Length > size }) : Results.StatusCode(401);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            return Results.StatusCode(503);
        }
    }

    internal IResult Handle(long character, long actor, ManagementPage<EconomyEntry> page,
        CaseAction action, Func<bool> current, long verifiedOwner = 0, bool supervisor = false)
    {
        lock (gate)
        {
            if (!current()) return Results.StatusCode(401);
            string path = Path.Combine(directory, $"economy-{character}.json");
            string temp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                var cases = Load(path);
                if (action == null)
                    return Results.Json(new { data = new { page.Items, page.HasMore, cases, supervisor } });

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
                    if (action.Action == "Takeover")
                    {
                        if (!supervisor || verifiedOwner <= 0 || verifiedOwner == actor || entry.Assignee != verifiedOwner)
                            return Results.StatusCode(403);
                    }
                    else if (entry.Assignee.HasValue && entry.Assignee != actor) return Results.StatusCode(403);
                    if (closed ? action.Action != "Reopen" : action.Action switch
                    {
                        "Takeover" => entry.History.Count >= 63,
                        "Claim" => entry.Assignee.HasValue || entry.History.Count >= 63,
                        "Release" => !entry.Assignee.HasValue,
                        "Resolved" or "Dismissed" => false,
                        _ => true
                    })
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
            catch (Exception e) when (e is JsonException or InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException)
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
