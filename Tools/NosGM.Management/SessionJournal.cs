using System.Text.Json;

namespace NosGM.Management;

internal enum SessionEvent { InvalidCredential, Denied, Unavailable, Issued, Logout }

internal sealed class SessionJournal(string directory)
{
    internal EconomicCases Cases { get; } = new(directory);
    internal PermissionReviews Reviews { get; } = new(directory);
    private readonly object gate = new();

    public bool Record(SessionEvent kind, long? actor = null)
    {
        try
        {
            lock (gate)
            {
                var utc = DateTimeOffset.UtcNow;
                var path = Path.Combine(directory, $"sessions-{utc:yyyyMMdd}.jsonl");
                using var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
                JsonSerializer.Serialize(file, new { utc, kind = kind.ToString(), actor });
                file.WriteByte(10);
                file.Flush(true);
                return true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine("Session audit unavailable. Check directory permissions and disk space.");
            return false;
        }
    }
}

internal static class AuditMonitor
{
    internal const string Pending = """
        SELECT COUNT(*) FROM dbo.ManagementReadAudit AS started
        WHERE started.Stage = 1 AND started.OccurredAtUtc < DATEADD(minute,-5,SYSUTCDATETIME())
        AND NOT EXISTS (SELECT 1 FROM dbo.ManagementReadAudit AS finished
            WHERE finished.RequestId = started.RequestId AND finished.Stage = 2)
        """;
}
