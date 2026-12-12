using System.Text.Json;
using System.Text.Json.Serialization;
using NosGm.Master.Library.Interface;

internal static class PacketReplay
{
    // Fixtures contain ONLY named synthetic transformations, never raw
    // captures, real credentials or user-controlled network destinations.
    private const string SyntheticToken = "11111111-1111-4111-8111-111111111111";
    private const string SyntheticInstallation = "22222222-2222-4222-8222-222222222222";
    private const string Version = "0.9.3.3256";
    private const string Md5 = "0123456789ABCDEF0123456789ABCDEF";
    private const int MaxFixtureBytes = 65536;
    private const int MaxCases = 256;

    private sealed class Fixture
    {
        public required int SchemaVersion { get; init; }
        public required ReplayCase[] Cases { get; init; }
    }

    private sealed class ReplayCase
    {
        public required string Id { get; init; }
        public required string Variant { get; init; }
        public required string Expected { get; init; }
    }

    public static void Run()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Scenarios", "login-packet-replay.json");
        using var stream = File.OpenRead(path);
        if (stream.Length == 0 || stream.Length > MaxFixtureBytes)
            throw new InvalidOperationException("Packet replay fixture size is invalid.");

        var fixture = JsonSerializer.Deserialize<Fixture>(stream, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            MaxDepth = 8
        });
        if (fixture == null || fixture.SchemaVersion != 1 || fixture.Cases == null ||
            fixture.Cases.Length == 0 || fixture.Cases.Length > MaxCases)
            throw new InvalidOperationException("Packet replay fixture schema or case count is invalid.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in fixture.Cases)
        {
            if (item == null || string.IsNullOrEmpty(item.Id) || item.Id.Length > 64 ||
                !item.Id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ||
                !ids.Add(item.Id) || string.IsNullOrEmpty(item.Variant) ||
                string.IsNullOrEmpty(item.Expected) || item.Expected.Length > 128)
                throw new InvalidOperationException("Packet replay fixture has an invalid or duplicate case.");
        }

        // Replay in both the same and reversed order: a parser must not
        // depend on state left over from a preceding packet.
        string[] first = Replay(fixture.Cases);
        string[] reversed = Replay(fixture.Cases.Reverse()).Reverse().ToArray();
        if (!first.SequenceEqual(reversed, StringComparer.Ordinal))
            throw new InvalidOperationException("Packet replay depends on execution order.");

        foreach (var item in fixture.Cases)
            Console.WriteLine("[PASS] packet-replay." + item.Id);
        Console.WriteLine($"[PASS] {first.Length} packet replay cases match expectations in both orders.");
    }

    private static string[] Replay(IEnumerable<ReplayCase> cases)
    {
        var results = new List<string>();
        foreach (var item in cases)
        {
            string actual = Observe(BuildPacket(item.Variant));
            if (!string.Equals(actual, item.Expected, StringComparison.Ordinal))
                throw new InvalidOperationException("Packet replay mismatch: " + item.Id);
            results.Add(actual);
        }
        return results.ToArray();
    }

    private static string Canonical(string header = "NoS0577", int country = 5) =>
        FormattableString.Invariant($"{header} {SyntheticToken}  {SyntheticInstallation} 0123ABCD {country}\v{Version} 0 {Md5}");

    private static string BuildPacket(string variant)
    {
        string packet = Canonical();
        if (variant.Length == 9 && variant.StartsWith("country-", StringComparison.Ordinal) &&
            variant[8] >= '0' && variant[8] <= '9')
            return Canonical(country: variant[8] - '0');

        return variant switch
        {
            "canonical" => packet,
            "header-0576" => Canonical("NoS0576"),
            "terminal-nul" => packet + '\0',
            "terminal-cr" => packet + '\r',
            "terminal-lf" => packet + '\n',
            "embedded-nul" => packet.Insert(20, "\0"),
            "embedded-cr" => packet.Insert(20, "\r"),
            "embedded-lf" => packet.Insert(20, "\n"),
            "double-nul" => packet + "\0\0",
            "terminal-crlf" => packet + "\r\n",
            "terminal-lfcr" => packet + "\n\r",
            "single-separator" => packet.Replace("  ", " ", StringComparison.Ordinal),
            "triple-separator" => packet.Replace("  ", "   ", StringComparison.Ordinal),
            "unsupported-header" => Canonical("NoS0000"),
            "invalid-token" => packet.Replace(SyntheticToken, "invalid", StringComparison.Ordinal),
            "invalid-installation" => packet.Replace(SyntheticInstallation, "invalid", StringComparison.Ordinal),
            "invalid-random-hex" => packet.Replace("0123ABCD", "0123ABCG", StringComparison.Ordinal),
            "missing-vertical-tab" => packet.Replace("\v", "-", StringComparison.Ordinal),
            "invalid-country" => Canonical(country: 10),
            "invalid-version" => packet.Replace(Version, "0.9", StringComparison.Ordinal),
            "invalid-constant" => packet.Replace(" 0 ", " 1 ", StringComparison.Ordinal),
            "invalid-client-md5" => packet.Replace(Md5, "not-md5", StringComparison.Ordinal),
            "missing-field" => packet[..packet.LastIndexOf(' ')],
            "trailing-space" => packet + " ",
            "empty" => string.Empty,
            "oversized" => new string('X', 8193),
            _ => throw new InvalidOperationException("Unknown synthetic replay variant.")
        };
    }

    private static string Observe(string packet)
    {
        bool accepted = GameforgeLoginPacketParser.TryParse(packet, out var payload, out var error);
        if (!accepted)
        {
            if (payload != null || string.IsNullOrEmpty(error))
                throw new InvalidOperationException("Rejected packet returned an invalid parser result.");
            return "rejected:" + error;
        }

        if (payload == null || error != null ||
            payload.AuthToken != SyntheticToken ||
            payload.InstallationId != Guid.Parse(SyntheticInstallation) ||
            payload.RandomHex != "0123ABCD" || payload.UnknownConstant != 0 ||
            payload.ClientMd5 != Md5 ||
            !GameforgeLoginPacketParser.TryGetCulture(payload.CountryId, out string culture))
            throw new InvalidOperationException("Accepted packet returned invalid metadata.");

        return FormattableString.Invariant($"accepted:{payload.Header}:{payload.CountryId}:{payload.ClientVersion}:{culture}");
    }
}
