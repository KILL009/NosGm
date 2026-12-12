using System.Globalization;
using System.Text.Json;
using NosGm.Core;
using NosGm.Master.Library.Interface;
using NosGm.Master.Server;

internal static class WorldChannelScenarios
{
    private sealed record World(string Group, int ChannelId, string Host, int Port,
        int AccountLimit, int ConnectedAccounts);
    private const string Account = "TEST_ACCOUNT";
    private const int Session = 4242;

    internal static void Run()
    {
        using var fixture = Read("world-channel-lists.json");
        using var regionFixture = Read("client-region-map.json");
        var root = fixture.RootElement;
        var regions = regionFixture.RootElement;
        Check(root.GetProperty("schemaVersion").GetInt32() == 1 &&
            regions.GetProperty("schemaVersion").GetInt32() == 2, "fixture version");
        var protocol = root.GetProperty("protocol");
        Check(protocol.GetProperty("header").GetString() == "NsTeST" &&
            protocol.GetProperty("paddingPairs").GetInt32() == 56 &&
            protocol.GetProperty("sentinel").GetString() == "-1:-1:-1:10000.10000.1", "protocol constants");
        var prefixes = root.GetProperty("characterPrefixes").EnumerateArray()
            .ToDictionary(x => x.GetProperty("characterCount").GetByte(), x => x.GetProperty("value").GetString());
        Check(prefixes.Count == 5 && Enumerable.Range(0, 5).All(n => prefixes.ContainsKey((byte)n)), "character prefix coverage");
        Check(regions.GetProperty("baseLoginPort").GetInt32() == ClientRegionMap.BaseLoginPort &&
            ClientRegionMap.RegionCount == 10, "regional listener count");
        var ids = new HashSet<byte>();
        foreach (var r in regions.GetProperty("regions").EnumerateArray())
        {
            var id = r.GetProperty("regionType").GetByte();
            var port = r.GetProperty("loginPort").GetInt32();
            var culture = r.GetProperty("serverCulture").GetString();
            var prefix = r.GetProperty("protocolPrefix").GetString();
            Check(ids.Add(id), "unique region");
            Check(ClientRegionMap.TryResolveLoginPort(port, out var actualId, out var actualCulture) &&
                actualId == id && actualCulture == culture && ClientRegionMap.GetLoginPort(id) == port, "port mapping " + id);
            Check(ClientRegionMap.TryGetProfile(id, out var profile) && profile.ProtocolPrefix == prefix &&
                profile.ClientFileSuffix == r.GetProperty("clientFileSuffix").GetString() &&
                profile.ServerCulture == culture, "region profile " + id);
            Check(GameforgeLoginPacketParser.TryGetCulture(id, out var modernCulture) && modernCulture == culture, "modern country " + id);
            var alias = prefix + "_" + Account;
            Check(ClientRegionMap.IsProtocolUsernameForAccount(alias, Account, id) &&
                !ClientRegionMap.IsProtocolUsernameForAccount(alias.ToLowerInvariant(), Account, id) &&
                !ClientRegionMap.IsProtocolUsernameForAccount(alias, Account, (byte)((id + 1) % 10)), "alias binding " + id);
        }
        Check(ids.Count == 10 && ids.SetEquals(root.GetProperty("regionTypes").EnumerateArray().Select(x => x.GetByte())), "region coverage");
        Check(root.GetProperty("supportedCultures").EnumerateArray().Select(x => x.GetString())
            .ToHashSet(StringComparer.Ordinal).SetEquals(ClientRegionMap.All.Select(x => x.ServerCulture)), "culture coverage");
        foreach (var port in new[] { 3999, 4010, 1337, 0 })
            Check(!ClientRegionMap.TryResolveLoginPort(port, out _, out _), "reject listener " + port);
        Check(!ClientRegionMap.TryGetProfile(10, out _) && !ClientRegionMap.TryGetProfile(255, out _), "reject unknown regions");

        var cases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in root.GetProperty("cases").EnumerateArray())
        {
            var id = c.GetProperty("id").GetString();
            Check(cases.Add(id), "unique world case");
            var region = c.GetProperty("regionType").GetByte();
            var count = c.GetProperty("characterCount").GetByte();
            var worlds = c.GetProperty("worlds").EnumerateArray().Select(ReadWorld).ToArray();
            var expected = c.GetProperty("expected");
            var entries = expected.GetProperty("worldEntries").EnumerateArray().Select(x => x.GetString()).ToArray();
            Check(expected.GetProperty("packetAvailable").GetBoolean() == (entries.Length > 0), id + " expected availability");
            Verify(worlds, region, count, prefixes[count], entries, id);
            Verify(worlds.Reverse(), region, count, prefixes[count], entries, id + " reverse");
        }
        Check(cases.Count == 6, "existing world fixture count");

        var normal = new World("Sumeria", 1, "HOST_A", 1337, 100, 0);
        var hidden = new World("Act4", 51, "HOST_ACT4", 5100, 100, 0);
        var second = new World("Sumeria", 2, "HOST_B", 1338, 100, 50);
        var third = new World("Sumeria", 3, "HOST_C", 1339, 100, 100);
        foreach (var region in ids.OrderBy(x => x))
        foreach (var count in prefixes.Keys.OrderBy(x => x))
            Verify(new[] { hidden, third, normal, second }, region, count, prefixes[count],
                new[] { "HOST_A:1337:1:1.1.Sumeria", "HOST_B:1338:11:1.2.Sumeria", "HOST_C:1339:21:1.3.Sumeria" },
                $"matrix {region}/{count}");

        // Snapshots emulate disconnect/rejoin and channel visibility changes,
        // not the actual Master registration/disconnect or socket handlers.
        Verify(new[] { hidden, normal, second }, 5, 1, prefixes[1],
            new[] { "HOST_A:1337:1:1.1.Sumeria", "HOST_B:1338:11:1.2.Sumeria" }, "two channels");
        Verify(new[] { hidden, second }, 5, 1, prefixes[1],
            new[] { "HOST_B:1338:11:1.2.Sumeria" }, "first channel offline");
        Verify(new[] { hidden }, 5, 1, prefixes[1], Array.Empty<string>(), "only ACT4 remains");
        Verify(new[] { hidden, normal with { ConnectedAccounts = 250, AccountLimit = 250 } }, 5, 1, prefixes[1],
            new[] { "HOST_A:1337:21:1.1.Sumeria" }, "channel returns at capacity");
        // Preserve existing midpoint-to-even rounding, not a new load policy.
        Verify(new[] { normal with { ConnectedAccounts = 2, AccountLimit = 80 },
                       second with { ConnectedAccounts = 6, AccountLimit = 80 } }, 5, 0, prefixes[0],
            new[] { "HOST_A:1337:1:1.1.Sumeria", "HOST_B:1338:3:1.2.Sumeria" }, "rounding boundaries");
        Console.WriteLine("[PASS] World/channel scenarios: 6 fixtures in both orders, 50 region/slot combinations, 5 visibility/load snapshots and 10 region profiles.");
    }

    private static void Verify(IEnumerable<World> worlds, byte region, byte count, string prefix, string[] entries, string id)
    {
        var snapshot = worlds.ToArray();
        var countReads = 0;
        var occupancyReads = 0;
        var packet = WorldChannelList.Build(snapshot, w => w.ChannelId, w => w.Group, w => w.Host,
            w => w.Port, w => w.AccountLimit, w => { occupancyReads++; Check(w.ChannelId != 51, "hidden occupancy"); return w.ConnectedAccounts; },
            () => { countReads++; return count; }, Account, region, Session, out var groups, out var visible);
        Check(visible == entries.Length && occupancyReads == entries.Length && countReads == (entries.Length > 0 ? 1 : 0), id + " snapshot and lazy character query");
        Check(groups == snapshot.Where(w => w.ChannelId != 51).Select(w => w.Group).Distinct(StringComparer.Ordinal).Count(), id + " group count");
        if (entries.Length == 0) { Check(packet == null, id + " empty list"); return; }
        string expected = string.Join(" ", new[] { "NsTeST", region.ToString(CultureInfo.InvariantCulture), Account, prefix,
            string.Join(" ", Enumerable.Repeat("-99 0", 56)), Session.ToString(CultureInfo.InvariantCulture) }
            .Concat(entries).Append("-1:-1:-1:10000.10000.1"));
        Check(string.Equals(packet, expected, StringComparison.Ordinal), id + " entire NsTeST packet");
        Check(packet.Split(' ')[123] == "4242", id + " fixed session offset");
    }

    private static World ReadWorld(JsonElement x) => new(x.GetProperty("group").GetString(),
        x.GetProperty("channelId").GetInt32(), x.GetProperty("host").GetString(), x.GetProperty("port").GetInt32(),
        x.GetProperty("accountLimit").GetInt32(), x.GetProperty("connectedAccounts").GetInt32());

    private static JsonDocument Read(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Scenarios", name);
        Check(new FileInfo(path).Length <= 65536, "fixture size");
        return JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { MaxDepth = 12 });
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("World/channel scenario failed: " + name);
    }
}
