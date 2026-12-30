using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using NosGM.LoadTest;
using NosGm.Authentication.Client;
using NosGm.Communication.Client;
using Auth = NosGm.Cluster.Contracts.Authentication.Runtime.AuthenticationTransportResultCode;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;

internal static class LoginRoute
{
    private static void Check(bool ok, string stage)
    {
        if (ok) return;
        Console.Error.WriteLine("Login route failed: " + stage);
        throw new InvalidOperationException();
    }

    internal static async Task RunAsync(Guid run, List<(string Name, long Id)> rows,
        GrpcGameforgeAuthenticationTransport issuer, GrpcClusterCommunicationTransport registry,
        int expectedPort, Func<int, int, Task> released,
        Process world, CancellationToken ct)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "NosGM.LocalWorld.Probe.exe"))
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true
        };
        foreach (var k in start.Environment.Keys.Where(k => k.StartsWith("NOSGM_AUTH_GRPC_LIVE_",
            StringComparison.OrdinalIgnoreCase) && !k.StartsWith("NOSGM_AUTH_GRPC_LIVE_LOGIN_",
            StringComparison.OrdinalIgnoreCase)).ToArray()) start.Environment.Remove(k);
        start.ArgumentList.Add("--isolated-login");
        start.ArgumentList.Add(run.ToString("N"));
        string key = AuthenticationGrpcClientOptions.AddressVariable;
        var address = new Uri(start.Environment[key]);
        Check(address.Scheme == "https" && address.Host == "127.0.0.1", "private authority");
        await using var link = new LoopbackLink(address.Port);
        start.Environment[key] = $"https://127.0.0.1:{link.Port}";
        using var login = Process.Start(start);
        try
        {
            string ready = await login.StandardOutput.ReadLineAsync(ct);
            if (ready?.Split(' ') is not ["LOGIN", var value] || !int.TryParse(value, out int port) ||
                port is < 1 or > 65535 || port == expectedPort) throw new InvalidOperationException("Login readiness");

            async Task<string> Request(int index, string version = "0.9.3.3256", bool issue = true,
                string header = "NoS0577", byte country = 5, byte? issuedCountry = null, bool wrongInstall = false)
            {
                string code = Guid.NewGuid().ToString("D");
                var installation = Guid.NewGuid();
                if (issue)
                    Check(await issuer.IssueAuthTicketAsync(rows[index].Name, code, installation.ToString("D"), issuedCountry ?? country, ct)
                        == Auth.Success, "issue fixture ticket");
                return NosTaleLoginCodec.BuildModernRequest(header, code, wrongInstall ? Guid.NewGuid() : installation,
                    country.ToString(System.Globalization.CultureInfo.InvariantCulture), version, new string('a', 32));
            }

            async Task<string> Exchange(string request)
            {
                using var client = new TcpClient(AddressFamily.InterNetwork);
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
                wait.CancelAfter(TimeSpan.FromSeconds(30));
                var token = wait.Token;
                await client.ConnectAsync(IPAddress.Loopback, port, token);
                byte[] bytes = NosTaleLoginCodec.EncodeClientPacket(request);
                var stream = client.GetStream();
                await stream.WriteAsync(bytes.AsMemory(0, 11), token);
                await stream.WriteAsync(bytes.AsMemory(11), token);
                var reply = new byte[8192];
                int length = 0;
                while (length < reply.Length)
                {
                    int received = await stream.ReadAsync(reply.AsMemory(length), token);
                    if (received == 0) break;
                    length += received;
                }
                if (length == 0) return null;
                Check(length < reply.Length && reply[length - 1] == 25 &&
                    Array.IndexOf(reply, (byte)25, 0, length) == length - 1, "single complete Login reply");
                return NosTaleLoginCodec.DecodeServerPacket(reply.AsSpan(0, length));
            }

            async Task<(int Session, int Port)> SignIn(int index, string request, byte country = 5)
            {
                string response = await Exchange(request);
                string padding = string.Concat(Enumerable.Repeat("-99 0 ", 56));
                string pairs = index == 0 ? "1 1 -99 1 -99 0 -99 0 " : "1 1 -99 0 -99 0 -99 0 ";
                Check(response != null && response.StartsWith($"NsTeST  {country} {rows[index].Name} 2 {pairs}{padding}",
                    StringComparison.Ordinal), "modern channel layout");
                Check(NosTaleLoginCodec.TryParseWorldTicket(response, out int session, out string host,
                    out int channel) && host == "127.0.0.1" && channel == expectedPort, "channel from Login");
                Check(response.Contains($" {session} 127.0.0.1:{expectedPort}:", StringComparison.Ordinal) &&
                    response.EndsWith(".local401 -1:-1:-1:10000.10000.1", StringComparison.Ordinal),
                    "channel endpoint and terminator");
                var registered = await registry.IsAccountSessionRegisteredAsync(rows[index].Id, session, ct);
                Check(registered.Result == Result.Success && registered.Value, "registered by TCP Login");
                return (session, channel);
            }

            async Task ExpectClosed(TcpClient client, string stage)
            {
                try
                {
                    Check(await client.GetStream().ReadAsync(new byte[1], ct) == 0, stage);
                }
                catch (IOException ex) when (ex.InnerException is SocketException
                    { SocketErrorCode: SocketError.ConnectionReset or SocketError.ConnectionAborted })
                {
                    // A rejected connection may close with RST on Windows.
                }
            }

            async Task Enter(TcpClient client, int index, int session, int channel, string marker)
            {
                await client.ConnectAsync(IPAddress.Loopback, channel, ct);
                byte[] entry = NosTaleWorldCodec.EncodeInitialHandshake(session)
                    .Concat(NosTaleWorldCodec.EncodeClientPacket(session, $"1 {rows[index].Name}"))
                    .Concat(NosTaleWorldCodec.EncodeClientPacket(session, $"2 0 0 {marker}")).ToArray();
                await client.GetStream().WriteAsync(entry.AsMemory(0, 2), ct);
                await client.GetStream().WriteAsync(entry.AsMemory(2), ct);
            }

            // Read exactly one frame even when several updates share a TCP segment.
            async Task<string> ReadFrame(TcpClient peer)
            {
                var reader = new NosTaleWorldPacketReader();
                var nextByte = new byte[1];
                var input = peer.GetStream();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                for (int i = 0; i < 1024; i++)
                {
                    await input.ReadExactlyAsync(nextByte, timeout.Token);
                    reader.Append(nextByte);
                    if (nextByte[0] == 0xff) return reader.DrainPackets().Single();
                }
                throw new InvalidDataException("Oversized World packet");
            }

            long selectedId = 0, observerId = 0;
            var monsterHits = new HashSet<TcpClient>();
            var hpChanges = new HashSet<TcpClient>();
            var movement = new Dictionary<TcpClient, List<string>>();
            async Task<string> ReadPacket(TcpClient peer, bool expectManaRestore = false)
            {
                // Navigation runs on its own clock. Validate and retain interleaved
                // actor deltas instead of assuming a particular scheduler phase.
                for (int i = 0; i < 64; i++)
                {
                    string packet = await ReadFrame(peer);
                    if (packet == $"su 3 601 1 {observerId} 0 600 0 0 0 0 1 99 1 0 0")
                    {
                        Check(monsterHits.Add(peer), "one monster strike per client");
                        continue;
                    }
                    if (!expectManaRestore && packet == "stat 99 100 100 100 0 0")
                    {
                        Check(monsterHits.Contains(peer) && hpChanges.Add(peer), "HP follows monster strike");
                        continue;
                    }
                    if (!packet.StartsWith("mv 2 ", StringComparison.Ordinal) &&
                        !packet.StartsWith("mv 3 ", StringComparison.Ordinal)) return packet;
                    string[] parts = packet.Split(' ');
                    Check(parts.Length == 6 && (parts[1] == "2" ? parts[2] == "2000001" : parts[2] == "601") &&
                        int.Parse(parts[3]) is >= 0 and < 32 && int.Parse(parts[4]) is >= 0 and < 32 &&
                        parts[5] == "10", "entity movement fields");
                    movement[peer].Add(packet);
                }
                throw new InvalidDataException("Too many actor frames before expected reply");
            }

            string Pet(int x) => $"in 2 401 2000001 {x} 0 0 100 100 0 0 3 {selectedId} 1 0 9 LabPet 2 -1 0 0 0 0 0 0 0 0 0 0 0";
            string Spawn(long id, int x, int y, int level = 1)
            {
                bool equipped = id == selectedId;
                string name = equipped ? "LabSecond" : "LabHero001";
                string gear = equipped ? "301.-1.302.-1.-1.-1.-1.-1.303.-1.-1" : "-1.-1.-1.-1.-1.-1.-1.-1.-1.-1.-1";
                return $"in 1 {name} - {id} {x} {y} 0 0 0 0 {(equipped ? 7 : 0)} 0 {gear} " +
                     $"100 100 0 -1 0 0 0 0 0 0 00 00 -1 - 1 0 0 0 0 {level} 0 0|0|0 0 0 106 0 0";
            }

            async Task ConnectCharacter(TcpClient client, int index, int session, int channel, byte slot,
                bool expectSelection = true, bool earlyWalk = false, int expectedX = 0)
            {
                movement.Add(client, new());
                await Enter(client, index, session, channel, "thisisgfmode");
                var stream = client.GetStream();
                string empty = string.Join(".", Enumerable.Repeat("-1", 26));
                string Row(string identity, int job) =>
                    $"clist {identity} 0 0 0 0 0 0 1 0 -1.-1.-1.-1.-1.-1.-1.-1 {job}  1 1 {empty} 0 0";
                Check(await ReadPacket(client) == "clist_start 0", "character list start");
                Check(await ReadPacket(client) == Row($"0 LabHero{index:D3}", 0), "owned primary character");
                if (index == 0)
                {
                    string mates = "9.401." + string.Join(".", Enumerable.Repeat("-1", 25));
                    Check(await ReadPacket(client) ==
                        $"clist 1 LabSecond 0 0 0 0 0 0 1 0 301.-1.303.-1.-1.-1.-1.-1 2  1 1 {mates} 7 0",
                        "hat design, weapon skin priority and pet belong to selected character");
                }
                Check(await ReadPacket(client) == "clist_end", "no foreign or inactive characters");
                await stream.WriteAsync(NosTaleWorldCodec.EncodeClientPacket(session, $"3 select {slot}"), ct);
                if (!expectSelection)
                {
                    await ExpectClosed(client, "inactive selection produced a reply");
                    return;
                }
                Check(await ReadPacket(client) == "OK", "selection confirmation");
                if (earlyWalk)
                {
                    await stream.WriteAsync(NosTaleWorldCodec.EncodeClientPacket(session, "4 walk 1 0 0 10"), ct);
                    await ExpectClosed(client, "map or movement before game_start");
                    return;
                }
                await stream.WriteAsync(NosTaleWorldCodec.EncodeClientPacket(session, "4 game_start"), ct);
                string name = slot == 1 ? "LabSecond" : $"LabHero{index:D3}";
                string info = await ReadPacket(client);
                long id = long.Parse(info.Split(' ')[6]);
                Check(id > 0 && info == $"c_info {name} - -1 -1 - {id} 0 0 0 0 0 1 0 0 0 0 0 0 0 -1",
                    "selected identity");
                if (index == 0 && selectedId == 0) selectedId = id;
                Check(index == 0 ? selectedId == id : selectedId != id, "stable and distinct character IDs");
                Check(await ReadPacket(client) == $"at {id} 20001 {expectedX} 0 0 0 0 2 -1", "map coordinates");
                Check(await ReadPacket(client) == "c_map 0 20001 0", "base map");
                if (index == 0)
                {
                    if (expectedX == 0)
                        Check(await ReadPacket(client) == "ivn 0 0.704.1.0", "ring in bag");
                    Check(await ReadPacket(client) == (expectedX == 0
                        ? "ivn 1 2.705.11.0 3.705.14.0 6.706.1.0" : "ivn 1 3.705.20.0 4.705.3.0 6.706.1.0"), "material snapshot");
                    string ring = expectedX == 0 ? "" : " 7.704.1.0";
                    Check(await ReadPacket(client) == $"ivn 8 0.302.1.0 2.301.1.0{ring} 15.303.1.0",
                        "SQL worn inventory");
                }
                else Check(await ReadPacket(client) == "ivn 1 1.702.1.0", "private potion");
                Check(await ReadPacket(client) == (index == 1 ? "lab_rev 0" : expectedX == 0 ? "lab_rev 1" : "lab_rev 6"),
                    "private material revision");
                Check(await ReadPacket(client) == (expectedX == 0 ? "lab_atk 10" : "lab_atk 15"),
                    "attack rebuilt on admission");
                if (index == 1)
                {
                    observerId = id;
                    Check(await ReadPacket(client) == Spawn(selectedId, 0, 0), "initial equipped peer");
                }
                else if (observerId > 0)
                    Check(await ReadPacket(client) == Spawn(observerId, 0, 1, 2), "existing peer at live position");
                Check(await ReadPacket(client) ==
                    "in 2 403 602 8 4 0 100 100 1 0 0 -1 0 0 -1 - 0 -1 0 0 0 0 0 0 0 0", "static SQL NPC");
                string monster = await ReadPacket(client);
                Check(monster.StartsWith("in 3 402 601 ", StringComparison.Ordinal) &&
                    (expectedX != 0 || monster.StartsWith("in 3 402 601 6 0 ", StringComparison.Ordinal)),
                    "monster from live map");
                if (index == 1) Check(await ReadPacket(client) == Pet(0), "existing owner's active pet");
                Check(await ReadPacket(client) == "finit", "ready after map entry");
                if (index == 0) Check(await ReadPacket(client) == Pet(expectedX), "owner pet at live spawn");
                Check(await ReadPacket(client) == "stat 100 100 100 100 0 0", "private initial health and mana");
            }

            Check(await Exchange(await Request(0, issue: false)) == null, "unknown ticket");
            Check(await Exchange(await Request(0, "0.0.0.1")) == null, "client version");
            Check(await Exchange(await Request(2)) == null, "blocked account");
            Check(await Exchange(await Request(0, header: "NoS0576", issuedCountry: 1)) == null,
                "ticket country mismatch");
            Check(await Exchange(await Request(0, wrongInstall: true)) == null, "ticket installation mismatch");
            // Only account zero has an active character in slot one.
            var wrong = await SignIn(1, await Request(1));
            using (var malformed = new TcpClient(AddressFamily.InterNetwork))
            {
                await Enter(malformed, 1, wrong.Session, wrong.Port, "invalid");
                await ExpectClosed(malformed, "invalid entry exposed a character list");
            }
            using (var rejected = new TcpClient(AddressFamily.InterNetwork))
                await ConnectCharacter(rejected, 1, wrong.Session, wrong.Port, 1, expectSelection: false);
            await released(1, wrong.Session);
            var early = await SignIn(1, await Request(1));
            using (var premature = new TcpClient(AddressFamily.InterNetwork))
                await ConnectCharacter(premature, 1, early.Session, early.Port, 0, earlyWalk: true);
            await released(1, early.Session);
            string firstRequest = await Request(0);
            var a = await SignIn(0, firstRequest);
            Check(await Exchange(firstRequest) == null, "duplicate ticket did not issue a second permit");

            Check(await Exchange(firstRequest.Replace("NoS0577", "NoS0576")) == null,
                "changing header cannot reuse a ticket");

            using var first = new TcpClient(AddressFamily.InterNetwork);
            await ConnectCharacter(first, 0, a.Session, a.Port, 1);
            Check(await Exchange(await Request(0)) == null, "active account cannot be replaced");
            var b = await SignIn(1, await Request(1, header: "NoS0576", country: 1), country: 1);
            using var observer = new TcpClient(AddressFamily.InterNetwork);
            await ConnectCharacter(observer, 1, b.Session, b.Port, 0);
            Check(await ReadPacket(first) == Spawn(observerId, 0, 0), "new peer visible without self echo");

            // The client-supplied speed must not control movement or the broadcast.
            await first.GetStream().WriteAsync(NosTaleWorldCodec.EncodeClientPacket(a.Session, "5 walk 1 0 0 99"), ct);
            string move = $"mv 1 {selectedId} 1 0 10";
            Check(await ReadPacket(first) == move && await ReadPacket(observer) == move &&
                await ReadPacket(first) == $"cond 1 {selectedId} 0 0 10", "server speed and ordered movement");

            await first.GetStream().WriteAsync(NosTaleWorldCodec.EncodeClientPacket(a.Session, "6 walk 99 99 0 10"), ct);
            Check(await ReadPacket(first) == $"tp 1 {selectedId} 1 0 0", "invalid target corrected locally");
            await observer.GetStream().WriteAsync(NosTaleWorldCodec.EncodeClientPacket(b.Session, "5 walk 0 1 0 10"), ct);
            string reverseMove = $"mv 1 {observerId} 0 1 10";
            Check(await ReadPacket(observer) == reverseMove && await ReadPacket(first) == reverseMove &&
                await ReadPacket(observer) == $"cond 1 {observerId} 0 0 10", "reverse movement without leaked correction");
            // Four return trips on the real TCP route. The owner and observer
            // must receive identical positions, with no dropped or stale updates.
            for (int step = 0; step < 32; step++)
            {
                int x = 1 + 4 - Math.Abs((step % 8) + 1 - 4);
                await first.GetStream().WriteAsync(NosTaleWorldCodec.EncodeClientPacket(a.Session,
                    $"{7 + step} walk {x} 0 0 10"), ct);
                string expectedMove = $"mv 1 {selectedId} {x} 0 10";
                Check(await ReadPacket(first) == expectedMove && await ReadPacket(observer) == expectedMove &&
                    await ReadPacket(first) == $"cond 1 {selectedId} 0 0 10", "sustained two-client movement");
            }
            int common = Math.Min(movement[first].Count, movement[observer].Count);
            var shared = movement[first].Take(common).ToArray();
            Check(shared.SequenceEqual(movement[observer].Take(common)) &&
                shared.Any(m => m.StartsWith("mv 2 2000001 ", StringComparison.Ordinal)) &&
                shared.Any(m => m.StartsWith("mv 3 601 ", StringComparison.Ordinal)),
                "both clients see the same monster and pet movement");
            Console.WriteLine($"[PASS] 41.6 TCP: 32 steps, 64 player moves, {common} matching actor moves per peer.");
            async Task Both(string packet, string stage)
            {
                Check(await ReadPacket(first) == packet && await ReadPacket(observer) == packet, stage);
            }
            Check(monsterHits.SetEquals(new[] { first, observer }) && hpChanges.SetEquals(new[] { observer }),
                "shared monster hit and private HP");
            await first.GetStream().WriteAsync(NosTaleWorldCodec.EncodeClientPacket(a.Session, "39 u_s 0 3 601"), ct);
            await Both($"su 1 {selectedId} 3 601 0 600 0 0 0 0 1 80 10 0 0", "basic strike leaves 40 of 50 HP");
            await observer.GetStream().WriteAsync(NosTaleWorldCodec.EncodeClientPacket(b.Session, "6 u_s 1 3 601"), ct);
            await Both($"su 1 {observerId} 3 601 1 10 0 0 0 0 0 0 40 0 0", "skill finishes monster");
            await Both($"die 3 601 1 {observerId}", "death after lethal hit");
            Check(await ReadPacket(observer) == "stat 99 100 85 100 0 0", "skill costs 15 MP only for caster");
            await Both("out 3 601", "monster removed after death");
            Check(await ReadPacket(observer) == "lev 2 25 0 0 100 0 0 0 0 0 0 0" &&
                await ReadPacket(observer) == $"levelup {observerId}", "level and XP remainder");
            string[] loot = (await ReadPacket(observer)).Split(' ');
            Check(loot is ["drop", "701", _, _, _, "1", "0", "0", "-1"] &&
                long.Parse(loot[2]) > 0 && Math.Abs(int.Parse(loot[3])) <= 2 &&
                Math.Abs(int.Parse(loot[4]) - 1) <= 2, "private nearby drop");
            string dropId = loot[2];
            string respawn = await ReadPacket(first);
            Check(respawn.StartsWith("in 3 402 601 6 0 0 100 100 ", StringComparison.Ordinal) &&
                await ReadPacket(observer) == respawn, "same fresh SQL spawn for both players");
            Console.WriteLine("[PASS] 41.7 TCP: shared PvE hits, private HP/MP, death, despawn and full-health respawn.");
            await first.GetStream().WriteAsync(NosTaleWorldCodec.EncodeClientPacket(a.Session,
                $"40 get 1 {selectedId} {dropId}"), ct);
            Check(await ReadPacket(first) == $"cancel 2 {dropId}", "other player cannot claim reward");
            await observer.GetStream().WriteAsync(NosTaleWorldCodec.EncodeClientPacket(b.Session,
                $"7 get 1 {observerId} {dropId}").Concat(NosTaleWorldCodec.EncodeClientPacket(b.Session,
                $"8 get 1 {observerId} {dropId}")).ToArray(), ct);
            Check(await ReadPacket(observer) == $"get 1 {observerId} {dropId} 0" &&
                await ReadPacket(observer) == "ivn 1 0.701.1.0" &&
                await ReadPacket(observer) == $"cancel 2 {dropId}", "exactly one inventory update");
            async Task Command(TcpClient client, int session, string command, params string[] expected)
            {
                await client.GetStream().WriteAsync(NosTaleWorldCodec.EncodeClientPacket(session, command), ct);
                foreach (var packet in expected) Check(await ReadPacket(client) == packet, command);
            }
            await Command(observer, b.Session, "9 wear 0", "cancel 2 0");
            await Command(observer, b.Session, "10 use 1 1");
            var updates = new HashSet<string> { await ReadPacket(observer, expectManaRestore: true),
                await ReadPacket(observer, expectManaRestore: true) };
            Check(updates.SetEquals(new[] { "stat 99 100 100 100 0 0", "ivn 1 1.-1.0.0" }),
                "mana capped, HP unchanged, potion removed");
            await Command(observer, b.Session, "11 use 1 1", "cancel 2 0");
            await Command(first, a.Session, "41 wear 0", "ivn 0 0.-1.0.0", "ivn 8 7.704.1.0", "lab_atk 15");
            await Command(first, a.Session, "42 wear 0", "cancel 2 0");
            await Command(observer, b.Session, "12 lab_delete 0 0 1", "cancel 2 0");
            await Command(first, a.Session, "43 lab_move 1 2 3 7", "cancel 2 0");
            await Command(first, a.Session, "44 lab_move 1 2 3 6", "ivn 1 2.705.5.0 3.705.20.0", "lab_rev 2");
            await Command(first, a.Session, "45 lab_move 2 2 48 5", "cancel 2 0");
            await Command(first, a.Session, "46 lab_move 2 2 4 5", "ivn 1 2.-1.0.0 4.705.5.0", "lab_rev 3");
            await Command(first, a.Session, "47 lab_move 3 4 5 2", "ivn 1 4.705.3.0 5.705.2.0", "lab_rev 4");
            await Command(first, a.Session, "48 lab_delete 4 5 3", "cancel 2 0");
            await Command(first, a.Session, "49 lab_delete 4 5 0", "cancel 2 0");
            await Command(first, a.Session, "50 lab_delete 4 5 1", "ivn 1 5.705.1.0", "lab_rev 5");
            await Command(first, a.Session, "51 lab_delete 4 5 1", "cancel 2 0");
            await Command(first, a.Session, "52 lab_delete 5 5 1", "ivn 1 5.-1.0.0", "lab_rev 6");
            async Task<string> Invite(TcpClient seller, int session, int number)
            {
                await Command(seller, session, $"{number} lab_trade invite {observerId}");
                string offer = await ReadPacket(seller);
                string[] parts = offer.Split(' ');
                Check(parts.Length == 7 && Guid.TryParseExact(parts[1], "N", out _) &&
                    offer == $"trade_offer {parts[1]} {selectedId} {observerId} 706 1 30" &&
                    await ReadPacket(observer) == offer, "same immutable offer on both connections");
                return parts[1];
            }
            string oldDeal = await Invite(first, a.Session, 53);
            await Command(first, a.Session, $"54 lab_trade confirm {oldDeal}", "cancel 2 0");
            await Command(observer, b.Session, $"13 lab_trade accept {oldDeal}", $"trade_accepted {oldDeal}");
            Check(await ReadPacket(first) == $"trade_accepted {oldDeal}", "buyer accepted");
            await Command(first, a.Session, $"55 lab_trade confirm {oldDeal}", $"trade_wait {oldDeal}");
            await Command(first, a.Session, $"56 lab_trade confirm {oldDeal}", "cancel 2 0");
            await Command(first, a.Session, "57 lab_chat map hello map", $"chat map {selectedId} hello map");
            Check(await ReadPacket(observer) == $"chat map {selectedId} hello map", "map chat identity");
            await Command(first, a.Session, $"58 lab_chat pm {observerId} private hello", $"chat_sent {observerId}");
            Check(await ReadPacket(observer) == $"chat pm {selectedId} private hello", "private delivery");
            first.Close();
            var exits = new[] { await ReadPacket(observer), await ReadPacket(observer), await ReadPacket(observer) };
            Check(exits.Count(x => x == $"trade_closed {oldDeal}") == 1 &&
                exits.Where(x => x.StartsWith("out ", StringComparison.Ordinal)).SequenceEqual(
                    new[] { "out 2 2000001", $"out 1 {selectedId}" }), "disconnect cancels offer, pet before owner");
            await released(0, a.Session);
            var next = await SignIn(0, await Request(0));
            Check(next.Session != a.Session, "fresh session");
            using var returning = new TcpClient(AddressFamily.InterNetwork);
            await ConnectCharacter(returning, 0, next.Session, next.Port, 1, expectedX: 1);
            Check(await ReadPacket(observer) == Spawn(selectedId, 1, 0), "reentry at saved position");
            Check(await ReadPacket(observer) == Pet(1), "pet rejoins with owner");
            await Command(returning, next.Session, "5 remove 7", "ivn 8 7.-1.0.0", "ivn 0 0.704.1.0", "lab_atk 10");
            await Command(returning, next.Session, "6 lab_delete 5 4 1", "cancel 2 0");
            string deal = await Invite(returning, next.Session, 7);
            Check(oldDeal != deal, "new offer after disconnect");
            await Command(observer, b.Session, $"14 lab_trade confirm {oldDeal}", "cancel 2 0");
            await Command(observer, b.Session, $"15 lab_trade accept {deal}", $"trade_accepted {deal}");
            Check(await ReadPacket(returning) == $"trade_accepted {deal}", "accepted on fresh session");
            await Command(returning, next.Session, $"8 lab_trade confirm {deal}", $"trade_wait {deal}");
            await Command(observer, b.Session, $"16 lab_trade confirm {deal}", $"trade_done {deal} 70", "ivn 1 6.706.1.0");
            Check(await ReadPacket(returning) == $"trade_done {deal} 130" &&
                await ReadPacket(returning) == "ivn 1 6.-1.0.0", "seller paid once");
            await Command(observer, b.Session, $"17 lab_trade confirm {deal}", "cancel 2 0");
            await Command(returning, next.Session, "9 lab_chat channel hello channel",
                $"chat channel {selectedId} hello channel");
            Check(await ReadPacket(observer) == $"chat channel {selectedId} hello channel", "channel chat after reentry");
            await Command(returning, next.Session, "10 lab_chat map hi again", $"chat map {selectedId} hi again");
            Check(await ReadPacket(observer) == $"chat map {selectedId} hi again", "map after reentry");
            await returning.GetStream().WriteAsync(NosTaleWorldCodec.EncodeClientPacket(next.Session,
                "11 game_start"), ct);
            await ExpectClosed(returning, "duplicate game_start");
            Check(await ReadPacket(observer) == "out 2 2000001" &&
                await ReadPacket(observer) == $"out 1 {selectedId}", "duplicate start removes pet and owner");
            returning.Close();
            await released(0, next.Session);
            await Command(observer, b.Session, "18 lab_shop open 602", "cancel 2 0");
            for (int x = 1; x <= 6; x++)
                await Command(observer, b.Session, $"{18 + x} walk {x} 1 0 10",
                    $"mv 1 {observerId} {x} 1 10", $"cond 1 {observerId} 0 0 10");
            await Command(observer, b.Session, "25 walk 6 2 0 10", $"mv 1 {observerId} 6 2 10",
                $"cond 1 {observerId} 0 0 10");
            await Command(observer, b.Session, "26 lab_shop open 601", "cancel 2 0");
            await Command(observer, b.Session, "27 lab_shop open 602", "shop 602 707 10 4 0 70");
            await Command(observer, b.Session, "28 lab_shop buy 602 707 3 0 1", "cancel 2 0");
            await Command(observer, b.Session, "29 lab_shop buy 602 707 8 0", "cancel 2 0");
            await Command(observer, b.Session, "30 lab_shop buy 602 707 0 0", "cancel 2 0");
            await Command(observer, b.Session, "31 lab_shop buy 602 707 3 0", "shop_done 1 40", "ivn 1 7.707.3.0");
            await Command(observer, b.Session, "32 lab_shop buy 602 707 3 0", "cancel 2 0");
            await Command(observer, b.Session, "33 lab_shop sell 602 706 1 1", "cancel 2 0");
            await Command(observer, b.Session, "34 lab_shop sell 602 707 4 1", "cancel 2 0");
            await Command(observer, b.Session, "35 lab_shop sell 602 707 2 1", "shop_done 2 48", "ivn 1 7.707.1.0");
            await Command(observer, b.Session, "36 lab_shop sell 602 707 2 1", "cancel 2 0");
            await Command(observer, b.Session, "37 lab_shop open 602", "shop 602 707 10 4 2 48");
            await Command(observer, b.Session, $"38 lab_chat pm {selectedId} gone", "chat_error offline");
            await Command(observer, b.Session, "39 lab_chat fake forged", "chat_error format");
            await Command(observer, b.Session, "40 lab_chat channel " + new string('a', 81), "chat_error format");
            await Command(observer, b.Session, "41 lab_chat map solo", $"chat map {observerId} solo");
            await Command(observer, b.Session, "42 lab_chat channel burst", "chat_error rate");
            Check(link.Connections > 0, "private Login used authenticated RPC");
            await link.DisconnectAsync();
            Check(await Exchange(await Request(0)) == null, "Login authority outage fails closed");
            Check(!login.HasExited, "Login isolated rejection");
            await login.StandardInput.WriteLineAsync("stop");
            await login.StandardInput.FlushAsync(ct);
            await login.WaitForExitAsync(ct);
            Check(login.ExitCode == 0, "Login clean shutdown");
            await world.StandardInput.WriteLineAsync("stop");
            await world.StandardInput.FlushAsync(ct);
            string saved = await world.StandardOutput.ReadToEndAsync(ct);
            await world.WaitForExitAsync(ct);
            var positions = saved.Split('\n').Select(line => line.Trim()).ToHashSet();
            Check(world.ExitCode == 0 && positions.Contains($"SLOT {rows[0].Id} 1 1 0") &&
                positions.Contains($"SLOT {rows[0].Id} 0 0 0") && positions.Contains($"SLOT {rows[1].Id} 0 6 2"),
                "both positions saved independently and unused slot unchanged");
            Check(positions.Contains($"REWARD {observerId} 2 25 701"), "fresh SQL reward readback");
            Console.WriteLine("[PASS] 41.13 map, channel, private delivery, reconnect, invalid messages and rate limit.");
            Console.WriteLine("[PASS] 41.12 NPC shop range, SQL prices, replay refusal, two receipts, one item and 48 gold.");
            Console.WriteLine("[PASS] 41.11 trade disconnect, bilateral confirmation, replay, one SQL trade and 130+70 gold.");
            Console.WriteLine("[PASS] 41.10 concurrent writers, merge, move, split, delete, replay and SQL balance 25-2=23.");
            Console.WriteLine("[PASS] 41.9 ring, reconnect, attack, mana potion, duplicate rejection and SQL readback.");
            Console.WriteLine("[PASS] 41.8 XP, level, owned drop, denied duplicate and foreign claims, SQL inventory.");
            await released(1, b.Session);
            Console.WriteLine("[PASS] 41.6 SQL NPC, monster pursuit, pet follow, despawn and reentry.");
        }
        finally
        {
            if (!login.HasExited)
            {
                login.StandardInput.Close();
                if (!login.WaitForExit(15000)) { login.Kill(true); await login.WaitForExitAsync(); }
            }
        }
    }
}
