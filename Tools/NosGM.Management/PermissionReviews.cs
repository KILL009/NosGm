using System.Text.Json;
using NosGm.Domain;

namespace NosGM.Management;

internal sealed record ReviewInput(string Action, string Permission, string RequestId, string Confirm);
internal sealed record PermissionReview(Guid Id, long Target, long Author, string Permission,
    string Proposal, DateTimeOffset Created, string State, long? Reviewer, DateTimeOffset? Decided, long? Baseline = null);

internal sealed class PermissionReviews(string directory)
{
    private readonly object gate = new();
    private readonly List<PermissionReview> entries = new();

    private bool loaded;
    private bool failed;

    private void Restore(DateTimeOffset now)
    {
        var records = new Dictionary<Guid, PermissionReview>();
        foreach (var day in new[] { now.AddDays(-1), now })
        {
            var path = Path.Combine(directory, $"reviews-{day:yyyyMMdd}.jsonl");
            try
            {
                using var stream = File.OpenRead(path);
                if (stream.Length > 16 * 1024 * 1024) throw new InvalidDataException();
                using var reader = new StreamReader(stream);
                while (reader.ReadLine() is string line)
                {
                    var item = JsonSerializer.Deserialize<PermissionReview>(line);
                    if (item == null || item.Id == Guid.Empty || item.Target <= 0 || item.Author <= 0 ||
                        item.Author == item.Target || item.Created > now ||
                        item.Proposal is not ("Grant" or "Revoke") ||
                        !StaffPermissionCatalog.Categories.Any(c => c.ToString() == item.Permission))
                        throw new InvalidDataException();
                    if (now - item.Created >= TimeSpan.FromDays(1)) continue;
                    if (item.State == "Pending")
                    {
                        if (item.Reviewer != null || item.Decided != null || !records.TryAdd(item.Id, item))
                            throw new InvalidDataException();
                    }
                    else
                    {
                        if (item.State is not ("Approved" or "Rejected") || item.Reviewer is not > 0 ||
                            item.Reviewer == item.Author || item.Reviewer == item.Target ||
                            item.Decided == null || item.Decided < item.Created || item.Decided > now ||
                            !records.TryGetValue(item.Id, out var original) || original.State != "Pending" ||
                            (item with { State = "Pending", Reviewer = null, Decided = null }) != original)
                            throw new InvalidDataException();
                        records[item.Id] = item;
                    }
                }
            }
            catch (FileNotFoundException) { }
        }
        entries.AddRange(records.Values.OrderBy(x => x.Created));
        loaded = true;
    }

    internal IResult Handle(long actor, long target, ReviewInput input, StaffPermission effective, Func<bool> active)
    {
        lock (gate)
        {
            if (!active()) return Results.StatusCode(401);
            var now = DateTimeOffset.UtcNow;
            if (failed) return Results.StatusCode(503);
            try { if (!loaded) Restore(now); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                failed = true;
                return Results.StatusCode(503);
            }
            entries.RemoveAll(x => now - x.Created >= TimeSpan.FromDays(1));
            for (int i = 0; i < entries.Count; i++)
                if (entries[i].State == "Pending" && now - entries[i].Created >= TimeSpan.FromMinutes(30))
                    entries[i] = entries[i] with { State = "Expired" };
            if (input == null)
                return Results.Json(new { data = new { effective = StaffPermissionCatalog.Categories.Where(c => (effective & c) != 0).Select(c => c.ToString()).ToArray(),
                    items = entries.Where(x => x.Target == target).Reverse().Take(100).Select(x =>
                        x.State == "Pending" && x.Baseline != (long)effective ? x with { State = "Changed" } : x).ToArray() } });
            if (input.Confirm != target.ToString(System.Globalization.CultureInfo.InvariantCulture))
                return Results.BadRequest();
            int index = -1;
            PermissionReview next;
            if (input.Action is "Grant" or "Revoke")
            {
                if (!Enum.TryParse<StaffPermission>(input.Permission, out var permission) ||
                    !Enum.IsDefined(permission) || permission is StaffPermission.None or StaffPermission.All ||
                    permission.ToString() != input.Permission) return Results.BadRequest();
                if (entries.Count(x => x.State == "Pending") >= 256 || entries.Any(x => x.Target == target &&
                    x.Permission == input.Permission && x.State == "Pending")) return Results.Conflict();
                next = new(Guid.NewGuid(), target, actor, input.Permission, input.Action, now, "Pending", null, null, (long)effective);
            }
            else
            {
                if (input.Action is not ("Approve" or "Reject") ||
                    !Guid.TryParseExact(input.RequestId, "D", out var id)) return Results.BadRequest();
                index = entries.FindIndex(x => x.Id == id && x.Target == target);
                if (index < 0 || entries[index].State != "Pending") return Results.Conflict();
                if (entries[index].Author == actor) return Results.StatusCode(403);
                if (input.Action == "Approve" && entries[index].Baseline != (long)effective)
                    return Results.Conflict();
                next = entries[index] with { Reviewer = actor, Decided = now,
                    State = input.Action == "Approve" ? "Approved" : "Rejected" };
            }
            // Persist the decision before publishing it. There is no permission writer.
            try
            {
                using var file = new FileStream(Path.Combine(directory, $"reviews-{now:yyyyMMdd}.jsonl"),
                    FileMode.Append, FileAccess.Write, FileShare.Read);
                JsonSerializer.Serialize(file, next);
                file.WriteByte(10);
                file.Flush(true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed = true;
                return Results.StatusCode(503);
            }
            if (index < 0) entries.Add(next);
            else entries[index] = next;
            return Results.Ok();
        }
    }
}
