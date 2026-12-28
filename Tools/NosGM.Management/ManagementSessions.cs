using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using NosGm.Data.Management;

namespace NosGM.Management;

internal sealed record CredentialRecord(string AccountId, string KeySha256);

internal sealed class StaffKeyRegistry
{
    private readonly Dictionary<long, byte[]> _keys = new();
    private static readonly byte[] MissingDigest = RandomNumberGenerator.GetBytes(32);

    public StaffKeyRegistry(IEnumerable<CredentialRecord> entries)
    {
        foreach (var item in entries)
        {
            if (!long.TryParse(item.AccountId, NumberStyles.None, CultureInfo.InvariantCulture, out long id) ||
                id <= 0 || item.KeySha256?.Length != 64 || _keys.Count >= 128)
                throw new InvalidOperationException("Invalid management credential registry.");
            byte[] digest = Convert.FromHexString(item.KeySha256);
            if (digest.All(b => b == 0) || _keys.Values.Any(d => CryptographicOperations.FixedTimeEquals(d, digest)) ||
                !_keys.TryAdd(id, digest))
                throw new InvalidOperationException("Invalid or duplicate management credential.");
        }
        if (_keys.Count == 0) throw new InvalidOperationException("No management credentials provisioned.");
    }

    public static StaffKeyRegistry FromJson(string json) => new(
        JsonSerializer.Deserialize<CredentialRecord[]>(json ?? throw new InvalidOperationException("Missing credential registry."),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ??
        throw new InvalidOperationException("Invalid management credential registry."));

    public bool Verify(string accountId, string key, out long actorId)
    {
        actorId = 0;
        if (!long.TryParse(accountId, NumberStyles.None, CultureInfo.InvariantCulture, out long value) ||
            value <= 0 || !IsToken(key)) return false;
        byte[] actual = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        bool found = _keys.TryGetValue(value, out byte[] expected);
        bool matches = CryptographicOperations.FixedTimeEquals(actual, expected ?? MissingDigest);
        if (!found || !matches) return false;
        actorId = value;
        return true;
    }

    internal static bool IsToken(string value) =>
        value != null && value.Length == 43 && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_');

    internal static string NewToken() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    internal static string Digest(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

internal sealed record ManagementSession(long AccountId, DateTimeOffset ExpiresAt, string Digest);

/// <summary>One session per account, immutable actor, absolute lifetime; raw cookies never stored.</summary>
internal sealed class ManagementSessions
{
    private readonly object _sync = new();
    private readonly Dictionary<string, ManagementSession> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<long, string> _byAccount = new();
    private readonly TimeProvider _clock;
    private readonly TimeSpan _lifetime;
    private readonly int _maximum;
    public ManagementSessions(TimeProvider clock, TimeSpan lifetime, int maximum = 128)
    {
        if (lifetime <= TimeSpan.Zero || lifetime > TimeSpan.FromMinutes(15) || maximum is < 1 or > 128)
            throw new ArgumentOutOfRangeException(nameof(lifetime));
        _clock = clock;
        _lifetime = lifetime;
        _maximum = maximum;
    }

    public (string Token, ManagementSession Session) Create(long actorId)
    {
        if (actorId <= 0) throw new ArgumentOutOfRangeException(nameof(actorId));
        lock (_sync)
        {
            var now = _clock.GetUtcNow();
            Purge(now);
            if (_byAccount.TryGetValue(actorId, out string previous)) Remove(previous);
            if (_sessions.Count >= _maximum) return (null, null);
            string token = StaffKeyRegistry.NewToken();
            string digest = StaffKeyRegistry.Digest(token);
            var session = new ManagementSession(actorId, now.Add(_lifetime), digest);
            _sessions.Add(digest, session);
            _byAccount.Add(actorId, digest);
            return (token, session);
        }
    }

    public ManagementSession Resolve(string token)
    {
        if (!StaffKeyRegistry.IsToken(token)) return null;
        string digest = StaffKeyRegistry.Digest(token);
        lock (_sync)
        {
            Purge(_clock.GetUtcNow());
            return _sessions.GetValueOrDefault(digest);
        }
    }

    public bool IsCurrent(ManagementSession session)
    {
        if (session == null) return false;
        lock (_sync)
        {
            Purge(_clock.GetUtcNow());
            return _sessions.TryGetValue(session.Digest, out var value) && ReferenceEquals(session, value);
        }
    }

    public void Revoke(ManagementSession session)
    {
        if (session == null) return;
        lock (_sync) Remove(session.Digest);
    }

    private void Purge(DateTimeOffset now)
    {
        foreach (var entry in _sessions.Values.Where(s => s.ExpiresAt <= now).ToArray()) Remove(entry.Digest);
    }

    private void Remove(string digest)
    {
        if (_sessions.Remove(digest, out var value)) _byAccount.Remove(value.AccountId);
    }
}

internal sealed class RequestActor(long accountId) : IManagementActorContext
{
    public bool TryGetAuthenticatedAccountId(out long actorId)
    {
        actorId = accountId;
        return actorId > 0;
    }
}
