using System.Text.Json;
using NosGm.Domain;

namespace NosGM.Management;

internal sealed record ReviewInput(string Action, string Permission, string RequestId, string Confirm);
internal sealed record PermissionReview(Guid Id, long Target, long Author, string Permission,
    string Proposal, DateTimeOffset Created, string State, long? Reviewer, DateTimeOffset? Decided);

internal sealed class PermissionReviews(string directory)
{
    private readonly object gate = new();
    private readonly List<PermissionReview> entries = new();

    internal IResult Handle(long actor, long target, ReviewInput input, Func<bool> active)
    {
        lock (gate)
        {
            if (!active()) return Results.StatusCode(401);
            var now = DateTimeOffset.UtcNow;
            entries.RemoveAll(x => now - x.Created >= TimeSpan.FromMinutes(30));
            if (input == null)
                return Results.Json(new { data = new { items = entries.Where(x => x.Target == target).Reverse().ToArray() } });
            if (input.Confirm != target.ToString(System.Globalization.CultureInfo.InvariantCulture))
                return Results.BadRequest();
            int index = -1;
            PermissionReview next;
            if (input.Action is "Grant" or "Revoke")
            {
                if (!Enum.TryParse<StaffPermission>(input.Permission, out var permission) ||
                    !Enum.IsDefined(permission) || permission is StaffPermission.None or StaffPermission.All ||
                    permission.ToString() != input.Permission) return Results.BadRequest();
                if (entries.Count >= 256 || entries.Any(x => x.Target == target &&
                    x.Permission == input.Permission && x.State == "Pending")) return Results.Conflict();
                next = new(Guid.NewGuid(), target, actor, input.Permission, input.Action, now, "Pending", null, null);
            }
            else
            {
                if (input.Action is not ("Approve" or "Reject") ||
                    !Guid.TryParseExact(input.RequestId, "D", out var id)) return Results.BadRequest();
                index = entries.FindIndex(x => x.Id == id && x.Target == target);
                if (index < 0 || entries[index].State != "Pending") return Results.Conflict();
                if (entries[index].Author == actor) return Results.StatusCode(403);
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
                return Results.StatusCode(503);
            }
            if (index < 0) entries.Add(next);
            else entries[index] = next;
            return Results.Ok();
        }
    }
}
