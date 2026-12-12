using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using NosGm.Core;
using NosGm.Packets.Packets.ClientPackets;
using NosGM.LoadTest;

internal static class WorldPacketReplay
{
    private sealed class Fixture
    {
        public required int SchemaVersion { get; init; }
        public required ReplayCase[] Cases { get; init; }
    }

    private sealed class ReplayCase
    {
        public required string Id { get; init; }
        public required string Direction { get; init; }
        public required string Packet { get; init; }
        public required string WireHex { get; init; }
    }

    public static void Run()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Scenarios", "world-packet-replay.json");
        using var stream = File.OpenRead(path);
        Check(stream.Length > 0 && stream.Length <= 65536, "fixture-size");
        var fixture = JsonSerializer.Deserialize<Fixture>(stream, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            MaxDepth = 8
        });
        Check(fixture != null && fixture.SchemaVersion == 1 && fixture.Cases != null &&
            fixture.Cases.Length > 0 && fixture.Cases.Length <= 128, "fixture-schema");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in fixture.Cases)
        {
            Check(item != null && !string.IsNullOrEmpty(item.Id) && item.Id.Length <= 64 &&
                item.Id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') &&
                ids.Add(item.Id) && !string.IsNullOrEmpty(item.Packet) &&
                item.Packet.Length <= 4096 && item.Packet.All(c => c >= ' ' && c <= '~') &&
                item.WireHex != null && item.WireHex.Length <= 16384, "fixture-case");
        }

        // These are real production packet declarations. Validate field
        // indexes/types independently of the wire encryption tests.
        CheckDefinition<NcifPacket>("ncif",
            ("Type", typeof(byte)), ("TargetId", typeof(long)));
        CheckDefinition<WalkPacket>("walk",
            ("XCoordinate", typeof(short)), ("YCoordinate", typeof(short)),
            ("Unknown", typeof(short)), ("Speed", typeof(short)));

        var crypto = new WorldCryptography();
        var serverPackets = new List<string>();
        foreach (var item in fixture.Cases)
        {
            string[] fields = item.Packet.Split(' ');
            if (item.Direction == "server")
            {
                Check(fields[0] is "c_info" or "st" or "finit", item.Id);
                Check(item.WireHex.Length > 0, item.Id);
                byte[] frame = crypto.Encrypt(item.Packet);
                Check(Convert.ToHexString(frame) == item.WireHex, item.Id + ".golden-wire");
                // Exercise every split position, including split before
                // the terminal byte, using the existing load-test reader.
                for (int split = 0; split < frame.Length; split++)
                {
                    var reader = new NosTaleWorldPacketReader();
                    reader.Append(frame.AsSpan(0, split));
                    Check(reader.DrainPackets().Count == 0, item.Id + ".partial");
                    reader.Append(frame.AsSpan(split));
                    var decoded = reader.DrainPackets();
                    Check(decoded.Count == 1 && decoded[0] == item.Packet, item.Id + ".roundtrip");
                    Check(reader.DrainPackets().Count == 0, item.Id + ".drain");
                }
                serverPackets.Add(item.Packet);
            }
            else if (item.Direction == "client")
            {
                Check(fields.Length >= 2 && (fields[1] is "ncif" or "walk"), item.Id);
                Check(item.WireHex.Length == 0, item.Id);
                foreach (int session in new[] { 1, 64, 128, 192 })
                {
                    byte[] frame = NosTaleWorldCodec.EncodeClientPacket(session, item.Packet);
                    Check(crypto.Decrypt(frame, session) == item.Packet, item.Id + ".client-roundtrip");
                }
            }
            else
                throw new InvalidOperationException("Unknown World replay direction.");

            Console.WriteLine("[PASS] world-replay." + item.Id);
        }

        // Coalesced server frames must preserve ordering, even when the
        // same byte stream is delivered one byte at a time.
        var combined = serverPackets.SelectMany(packet => crypto.Encrypt(packet)).ToArray();
        var combinedReader = new NosTaleWorldPacketReader();
        combinedReader.Append(combined);
        Check(combinedReader.DrainPackets().SequenceEqual(serverPackets, StringComparer.Ordinal), "coalesced-order");
        var byteReader = new NosTaleWorldPacketReader();
        foreach (byte value in combined)
            byteReader.Append(new byte[] { value });
        Check(byteReader.DrainPackets().SequenceEqual(serverPackets, StringComparer.Ordinal), "bytewise-order");

        // A truncated length-prefixed chunk ending in a frame separator
        // must be rejected by the load-test reader (not the server ingress).
        bool malformedRejected = false;
        try
        {
            new NosTaleWorldPacketReader().Append(new byte[] { 3, 0xBE, 0xFF });
        }
        catch (InvalidDataException)
        {
            malformedRejected = true;
        }
        Check(malformedRejected, "malformed-reader-frame");
        Console.WriteLine($"[PASS] {fixture.Cases.Length} World replay fixtures plus schema, ordering and malformed-frame checks.");
    }

    private static void CheckDefinition<T>(string header, params (string Name, Type Type)[] expected)
    {
        var type = typeof(T);
        var attribute = type.GetCustomAttribute<PacketHeaderAttribute>();
        Check(attribute != null && attribute.Identification.SequenceEqual(new[] { header }, StringComparer.Ordinal),
            header + ".header");
        var indexed = type.GetProperties().Select(p => (Property: p, Index: p.GetCustomAttribute<PacketIndexAttribute>()))
            .Where(p => p.Index != null).OrderBy(p => p.Index.Index).ToArray();
        Check(indexed.Length == expected.Length, header + ".field-count");
        for (int i = 0; i < expected.Length; i++)
            Check(indexed[i].Index.Index == i && indexed[i].Property.Name == expected[i].Name &&
                indexed[i].Property.PropertyType == expected[i].Type &&
                !indexed[i].Index.SerializeToEnd && !indexed[i].Index.IsReturnPacket, header + ".field-" + i);
    }

    private static void Check(bool condition, string name)
    {
        if (!condition)
            throw new InvalidOperationException("World replay mismatch: " + name);
    }
}
