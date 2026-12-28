using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using NosGm.DAL.Management;
using NosGm.Data.Management;
using NosGm.Domain;

namespace NosGM.Management;

internal static class ManagementHostSelfTest
{
    internal static async Task Run()
    {
        using var rsa = RSA.Create(2048);
        var certificateRequest = new CertificateRequest("CN=NosGM isolated test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        certificateRequest.CertificateExtensions.Add(san.Build());
        using var generated = certificateRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        // Exercise the same PFX import path as the local operator host, including Windows Schannel.
        using var certificate = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx), (string)null);
        var fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
        string gmKey = StaffKeyRegistry.NewToken(), adminKey = StaffKeyRegistry.NewToken(), userKey = StaffKeyRegistry.NewToken();
        var keys = new StaffKeyRegistry(new[]
        {
            new CredentialRecord("1", StaffKeyRegistry.Digest(gmKey)),
            new CredentialRecord("2", StaffKeyRegistry.Digest(adminKey)),
            new CredentialRecord("4", StaffKeyRegistry.Digest(userKey))
        });
        var clock = new TestClock();
        var sessions = new ManagementSessions(clock, TimeSpan.FromMinutes(15));
        var store = new FakeStore();
        var audit = new FakeAudit();
        var admission = new ManagementReadConcurrencyGate();
        var folder = Directory.CreateTempSubdirectory();
        var journal = new SessionJournal(folder.FullName);
        await using var app = ManagementHost.Build(0, certificate, keys, sessions,
            actor => new ManagementReadService(actor, store, audit, admission, ManagementReadTargetScope.LowerAuthorityOrSelf), journal);
        await app.StartAsync();
        string origin = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>().Addresses.Single();
        Require(origin.StartsWith("https://127.0.0.1:", StringComparison.Ordinal));
        int passed = 0;

        HttpClient NewClient(bool cookies = true)
        {
            // Certificate pin is for the freshly generated synthetic loopback server only.
            var handler = new HttpClientHandler
            {
                UseCookies = cookies,
                AllowAutoRedirect = false,
                ServerCertificateCustomValidationCallback = (_, remote, _, errors) =>
                    remote != null && remote.GetCertHashString(HashAlgorithmName.SHA256) == fingerprint &&
                    (errors & SslPolicyErrors.RemoteCertificateNameMismatch) == 0
            };
            return new HttpClient(handler) { BaseAddress = new Uri(origin) };
        }

        async Task Verify(string name, Func<Task> check)
        {
            try { await check(); passed++; Console.WriteLine("PASS HTTP " + name); }
            catch (Exception ex) { throw new InvalidOperationException("FAILED HTTP " + name, ex); }
        }

        async Task<HttpResponseMessage> Post(HttpClient client, string path, object value, string requestOrigin = null, bool header = true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(value) };
            if (requestOrigin != null) request.Headers.Add("Origin", requestOrigin);
            if (header) request.Headers.Add("X-NosGM-Request", "management");
            return await client.SendAsync(request);
        }

        async Task<HttpResponseMessage> Login(HttpClient client, string id, string key) =>
            await Post(client, "/api/session/login", new { accountId = id, key }, origin);

        using var gm = NewClient();
        using var admin = NewClient();
        using var anonymous = NewClient();
        string firstCookie = null;
        try
        {
            await Verify("original embedded panel and hardened response headers", async () =>
            {
                using var page = await anonymous.GetAsync("/");
                Require(page.StatusCode == HttpStatusCode.OK && page.Headers.CacheControl.NoStore);
                string html = await page.Content.ReadAsStringAsync();
                Require(html.Contains("Consola administrativa") && html.Contains("/console.js") &&
                    !html.Contains("<script>"));
                Require(page.Headers.GetValues("Content-Security-Policy").Single().Contains("frame-ancestors 'none'"));
                Require(!page.Headers.Contains("Access-Control-Allow-Origin"));
                using var script = await anonymous.GetAsync("/console.js");
                Require(script.IsSuccessStatusCode && (await script.Content.ReadAsStringAsync()).Contains("textContent"));
            });
            await Verify("unauthenticated API cannot enter audited read boundary", async () =>
            {
                Require((await anonymous.GetAsync("/api/accounts/101")).StatusCode == HttpStatusCode.Unauthorized);
                Require((await anonymous.GetAsync("/api/session")).StatusCode == HttpStatusCode.Unauthorized);
                Require(audit.Entries.IsEmpty);
            });
            await Verify("login rejects wrong key without returning a cookie", async () =>
            {
                using var response = await Login(anonymous, "1", StaffKeyRegistry.NewToken());
                Require(response.StatusCode == HttpStatusCode.Unauthorized && !response.Headers.Contains("Set-Cookie"));
            });
            await Verify("cross-origin and missing CSRF header rejected", async () =>
            {
                Require((await Post(anonymous, "/api/session/login", new { accountId = "1", key = gmKey }, "https://external.invalid")).StatusCode == HttpStatusCode.Forbidden);
                Require((await Post(anonymous, "/api/session/login", new { accountId = "1", key = gmKey }, origin, false)).StatusCode == HttpStatusCode.Forbidden);
                Require((await Post(anonymous, "/api/session/login", new { accountId = "1", key = gmKey })).StatusCode == HttpStatusCode.Forbidden);
            });
            await Verify("exact loopback Host rejects spoofed authority", async () =>
            {
                // Separate TLS target from the HTTP Host header to exercise server-side validation.
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(IPAddress.Loopback, new Uri(origin).Port);
                using var tls = new SslStream(tcp.GetStream(), false, (_, remote, _, errors) =>
                    remote != null && remote.GetCertHashString(HashAlgorithmName.SHA256) == fingerprint &&
                    (errors & SslPolicyErrors.RemoteCertificateNameMismatch) == 0);
                await tls.AuthenticateAsClientAsync("127.0.0.1");
                await tls.WriteAsync(Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: external.invalid\r\nConnection: close\r\n\r\n"));
                using var responseReader = new StreamReader(tls);
                string status = await responseReader.ReadLineAsync();
                Require(status != null && status.Contains(" 403 "));
            });
            await Verify("successful login sets secure non-readable session cookie", async () =>
            {
                using var login = await Login(gm, "1", gmKey);
                Require(login.IsSuccessStatusCode);
                string setCookie = login.Headers.GetValues("Set-Cookie").Single();
                Require(setCookie.StartsWith(ManagementHost.CookieName + "=") &&
                    setCookie.Contains("secure", StringComparison.OrdinalIgnoreCase) &&
                    setCookie.Contains("httponly", StringComparison.OrdinalIgnoreCase) &&
                    setCookie.Contains("samesite=strict", StringComparison.OrdinalIgnoreCase) &&
                    !setCookie.Contains("domain=", StringComparison.OrdinalIgnoreCase));
                using var named = await Post(gm, "/api/lookup/character", "synthetic-character", origin);
                using var denied = await Post(gm, "/api/lookup/character", "synthetic-admin", origin);
                using var account = await Post(gm, "/api/lookup/account", "synthetic-target", origin);
                using var missing = await Post(gm, "/api/lookup/account", "%", origin);
                Require(named.IsSuccessStatusCode && account.IsSuccessStatusCode &&
                    (int)denied.StatusCode == 403 && (int)missing.StatusCode == 404);
                firstCookie = setCookie.Split(';')[0];
                using var session = await gm.GetAsync("/api/session");
                using var document = JsonDocument.Parse(await session.Content.ReadAsStringAsync());
                Require(session.IsSuccessStatusCode && document.RootElement.GetProperty("accountId").GetString() == "1" &&
                    !document.RootElement.TryGetProperty("digest", out _));
            });
            await Verify("status requires staff session and audited eligibility", async () =>
            {
                Require((await anonymous.GetAsync("/api/status")).StatusCode == HttpStatusCode.Unauthorized);
                Require((await gm.GetStringAsync("/api/status")).Contains("checkMs"));
                audit.Failure = true;
                try { Require((await gm.GetAsync("/api/status")).StatusCode == HttpStatusCode.ServiceUnavailable); }
                finally { audit.Failure = false; }
            });
            await Verify("authorized account returns exact 64-bit ID as a string", async () =>
            {
                using var response = await gm.GetAsync("/api/accounts/9007199254740993");
                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                Require(response.IsSuccessStatusCode && document.RootElement.GetProperty("data").GetProperty("accountId").GetString() == "9007199254740993");
                Require(audit.Entries.All(e => e.ActorAccountId == 1));
                Require(audit.Entries.Any(e => e.Operation == ManagementReadOperation.SessionEligibility &&
                    e.Outcome == ManagementReadStatus.Ok));
            });
            await Verify("caller-supplied actor headers/query cannot elevate authority", async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "/api/accounts/2?actorId=2");
                request.Headers.Add("X-Actor-Id", "2");
                Require((await gm.SendAsync(request)).StatusCode == HttpStatusCode.Forbidden);
                Require(audit.Entries.Last().ActorAccountId == 1 && audit.Entries.Last().Outcome == ManagementReadStatus.Forbidden);
            });
            await Verify("self access and lower-authority staff policy", async () =>
            {
                Require((await gm.GetAsync("/api/accounts/1")).IsSuccessStatusCode);
                Require((await gm.GetAsync("/api/accounts/2")).StatusCode == HttpStatusCode.Forbidden);
                Require((await gm.GetAsync("/api/characters/2002")).StatusCode == HttpStatusCode.Forbidden);
                Require((await gm.GetAsync("/api/accounts/2/characters")).StatusCode == HttpStatusCode.Forbidden);
                Require((await gm.GetAsync("/api/accounts/999/command-audit")).StatusCode == HttpStatusCode.NotFound);
                Require((await Login(admin, "2", adminKey)).IsSuccessStatusCode);
                Require((await admin.GetAsync("/api/accounts/1")).IsSuccessStatusCode);
                Require((await admin.GetAsync("/api/accounts/2")).IsSuccessStatusCode);
                Require((await admin.GetAsync("/api/accounts/3")).StatusCode == HttpStatusCode.Forbidden);
            });
            await Verify("reviews require independent decision, exact target and single completion", async () =>
            {
                const string path = "/api/reviews/101";
                var proposal = new { action = "Grant", permission = "Investigation", confirm = "101" };
                Require((await Post(gm, path, proposal)).StatusCode == HttpStatusCode.Forbidden);
                Require((await gm.GetAsync("/api/reviews/1")).StatusCode == HttpStatusCode.Forbidden);
                Require((await Post(gm, path, proposal, origin)).IsSuccessStatusCode);
                Require((await Post(gm, path, proposal, origin)).StatusCode == HttpStatusCode.Conflict);
                using var list = System.Text.Json.JsonDocument.Parse(await admin.GetStringAsync(path));
                var id = list.RootElement.GetProperty("data").GetProperty("items")[0].GetProperty("id").GetString();
                var decision = new { action = "Approve", requestId = id, confirm = "101" };
                Require((await Post(gm, path, decision, origin)).StatusCode == HttpStatusCode.Forbidden);
                Require((await Post(admin, path, new { action = "Approve", requestId = id, confirm = "1" }, origin)).StatusCode == HttpStatusCode.BadRequest);
                var responses = await Task.WhenAll(Post(admin, path, decision, origin), Post(admin, path, decision, origin));
                Require(responses.Count(x => x.IsSuccessStatusCode) == 1 && responses.Count(x => x.StatusCode == HttpStatusCode.Conflict) == 1);
                Require(Directory.GetFiles(folder.FullName, "reviews-*.jsonl").SelectMany(File.ReadAllLines).Count() == 2);
            });
            await Verify("review restart, changed baseline, replay and damaged journal", () =>
            {
                var dir = Directory.CreateTempSubdirectory();
                try
                {
                    var first = new PermissionReviews(dir.FullName);
                    var request = new ReviewInput("Grant", "Security", null, "101");
                    first.Handle(1, 101, request, StaffPermission.Investigation, () => true);
                    var file = Directory.GetFiles(dir.FullName).Single();
                    var record = System.Text.Json.JsonSerializer.Deserialize<PermissionReview>(File.ReadAllText(file));
                    var decision = new ReviewInput("Approve", null, record.Id.ToString(), "101");
                    var restored = new PermissionReviews(dir.FullName);
                    int? Code(IResult result) => ((IStatusCodeHttpResult)result).StatusCode;
                    Require(Code(restored.Handle(2, 101, decision, StaffPermission.None, () => true)) == 409);
                    Require(Code(restored.Handle(2, 101, decision, StaffPermission.Investigation, () => true)) == 200);
                    Require(Code(new PermissionReviews(dir.FullName).Handle(2, 101, decision, StaffPermission.Investigation, () => true)) == 409);
                    File.AppendAllText(file, "{");
                    Require(Code(new PermissionReviews(dir.FullName).Handle(2, 101, null, StaffPermission.None, () => true)) == 503);
                }
                finally { dir.Delete(true); }
                return Task.CompletedTask;
            });
            await Verify("investigation separates repeated instances from ordinary stacks", async () =>
            {
                var id = Guid.NewGuid();
                ManagementInventoryItem Item(Guid key, short slot, int amount) =>
                    new(key, 1001, InventoryType.Main, slot, 12, amount);
                var rows = new[] { Item(id, 0, 3), Item(Guid.NewGuid(), 1, 2) };
                Require(Investigation.Inspect(rows).Length == 0);
                var signals = Investigation.Inspect(rows.Append(Item(id, 1, 0)).Append(Item(Guid.Empty, 3, -1)));
                Require(signals.Length == 5 && signals.Select(x => x.Reason).Distinct().Count() == 4);
                var body = await gm.GetStringAsync("/api/investigations/1001?type=Main");
                Require(body.Contains("Executed") && !body.Contains("synthetic-character"));
                Require((await gm.GetAsync("/api/investigations/2002?type=Main")).StatusCode == HttpStatusCode.Forbidden);
                Require((await gm.GetAsync("/api/investigations/1001?type=Main&type=Wear")).StatusCode == HttpStatusCode.BadRequest);
            });
            await Verify("all five read endpoints use persisted policy and bounded parameters", async () =>
            {
                foreach (string path in new[] { "/api/accounts/101", "/api/accounts/101/characters?size=1",
                    "/api/characters/1001", "/api/characters/1001/inventory?type=Main&size=1", "/api/accounts/101/command-audit" })
                    Require((await gm.GetAsync(path)).IsSuccessStatusCode);
                foreach (string path in new[] { "/api/accounts/0", "/api/accounts/101/characters?size=101",
                    "/api/accounts/101/characters?offset=-1", "/api/characters/1001/inventory?type=255",
                    "/api/accounts/101/characters?size=1&size=2" })
                    Require((await gm.GetAsync(path)).StatusCode == HttpStatusCode.BadRequest);
                Require((await gm.DeleteAsync("/api/accounts/101")).StatusCode == HttpStatusCode.MethodNotAllowed);
            });
            await Verify("inactive/nonstaff provisioned credential cannot establish session", async () =>
            {
                using var nonstaff = NewClient();
                using var denied = await Login(nonstaff, "4", userKey);
                Require(denied.StatusCode == HttpStatusCode.Unauthorized && !denied.Headers.Contains("Set-Cookie"));
                Require((await nonstaff.GetAsync("/api/accounts/101")).StatusCode == HttpStatusCode.Unauthorized);
                Require(audit.Entries.Last().Operation == ManagementReadOperation.SessionEligibility &&
                    audit.Entries.Last().Outcome == ManagementReadStatus.Forbidden);
            });
            await Verify("persisted revocation and failed audit withhold response", async () =>
            {
                store.Revoked = true;
                try { Require((await gm.GetAsync("/api/accounts/101")).StatusCode == HttpStatusCode.Forbidden); }
                finally { store.Revoked = false; }
                audit.Failure = true;
                try
                {
                    using var failure = await gm.GetAsync("/api/accounts/101");
                    Require(failure.StatusCode == HttpStatusCode.ServiceUnavailable &&
                        !(await failure.Content.ReadAsStringAsync()).Contains("synthetic-target"));
                }
                finally { audit.Failure = false; }
            });
            await Verify("target promoted in flight cannot release data", async () =>
            {
                store.PromoteOnSecondRead = true;
                try { Require((await gm.GetAsync("/api/accounts/101")).StatusCode == HttpStatusCode.Forbidden); }
                finally { store.RestoreTarget(); }
            });
            await Verify("session rotation invalidates previous cookie", async () =>
            {
                Require((await Login(gm, "1", gmKey)).IsSuccessStatusCode);
                using var old = NewClient(false);
                using var request = new HttpRequestMessage(HttpMethod.Get, "/api/session");
                request.Headers.Add("Cookie", firstCookie);
                Require((await old.SendAsync(request)).StatusCode == HttpStatusCode.Unauthorized);
            });
            await Verify("cross-origin logout rejected and valid logout revokes session", async () =>
            {
                Require((await Post(gm, "/api/session/logout", new {}, "https://external.invalid")).StatusCode == HttpStatusCode.Forbidden);
                Require((await gm.GetAsync("/api/session")).IsSuccessStatusCode);
                Require((await Post(gm, "/api/session/logout", new {}, origin)).StatusCode == HttpStatusCode.NoContent);
                Require((await gm.GetAsync("/api/session")).StatusCode == HttpStatusCode.Unauthorized);
            });
            await Verify("absolute expiry cannot be refreshed by reads", async () =>
            {
                Require((await Login(gm, "1", gmKey)).IsSuccessStatusCode);
                clock.Advance(TimeSpan.FromMinutes(14));
                Require((await gm.GetAsync("/api/session")).IsSuccessStatusCode);
                clock.Advance(TimeSpan.FromMinutes(2));
                Require((await gm.GetAsync("/api/accounts/101")).StatusCode == HttpStatusCode.Unauthorized);
            });
            await Verify("read limiter is bounded by authenticated actor", async () =>
            {
                Require((await Login(admin, "2", adminKey)).IsSuccessStatusCode);
                Require((await Login(gm, "1", gmKey)).IsSuccessStatusCode);
                bool limited = false;
                for (int i = 0; i < 125; i++)
                {
                    using var response = await admin.GetAsync("/api/session");
                    if ((int)response.StatusCode == 429) { limited = true; break; }
                    Require(response.IsSuccessStatusCode);
                }
                Require(limited && (int)(await admin.GetAsync("/api/accounts/101")).StatusCode == 429);
                Require((await gm.GetAsync("/api/accounts/101")).IsSuccessStatusCode);
            });
            await Verify("bounded rate limiter rejects excess login attempts", async () =>
            {
                bool limited = false;
                for (int i = 0; i < 15; i++)
                {
                    using var response = await Login(anonymous, "1", StaffKeyRegistry.NewToken());
                    if ((int)response.StatusCode == 429) { limited = true; break; }
                    Require(response.StatusCode == HttpStatusCode.Unauthorized);
                }
                Require(limited);
            });
            await Verify("admitted reads have correlated durable audit stages", () =>
            {
                var groups = audit.Entries.GroupBy(e => e.RequestId).ToList();
                Require(groups.Count > 10 && groups.All(g => g.Count() == 2 &&
                    g.ElementAt(0).Stage == ManagementReadAuditStage.Started &&
                    g.ElementAt(1).Stage == ManagementReadAuditStage.Completed &&
                    g.ElementAt(0).ActorAccountId == g.ElementAt(1).ActorAccountId));
                return Task.CompletedTask;
            });

            // Non-HTTP tests exercise registry and session bounds not determined by the transport.
            await Verify("credential registry refuses shared key digests", () =>
            {
                bool refused = false;
                try { _ = new StaffKeyRegistry(new[] { new CredentialRecord("1", StaffKeyRegistry.Digest(gmKey)),
                    new CredentialRecord("2", StaffKeyRegistry.Digest(gmKey)) }); }
                catch (InvalidOperationException) { refused = true; }
                Require(refused);
                return Task.CompletedTask;
            });
            await Verify("session capacity is bounded and expired entries are reclaimed", () =>
            {
                var isolated = new ManagementSessions(clock, TimeSpan.FromMinutes(1), 1);
                var one = isolated.Create(1);
                Require(one.Session != null && isolated.Create(2).Session == null);
                clock.Advance(TimeSpan.FromMinutes(2));
                Require(isolated.Create(2).Session != null && isolated.Resolve(one.Token) == null);
                return Task.CompletedTask;
            });
            await Verify("persistent minimal session events", () =>
            {
                var lines = Directory.GetFiles(folder.FullName, "sessions-*.jsonl").SelectMany(File.ReadAllLines).ToArray();
                Require(lines.Any(x => x.Contains("InvalidCredential") && x.Contains("\"actor\":null")));
                Require(lines.Any(x => x.Contains("Issued")) && lines.Any(x => x.Contains("Logout")) &&
                    lines.Any(x => x.Contains("Denied")));
                Require(lines.All(x => !x.Contains(gmKey) && !x.Contains(adminKey) &&
                    System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object>>(x).Count == 3));
                return Task.CompletedTask;
            });
            await Verify("concurrent journal writes and unavailable directory", async () =>
            {
                var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
                    Task.Run(() => journal.Record(SessionEvent.Unavailable, 1234))));
                Require(results.All(x => x));
                Require(Directory.GetFiles(folder.FullName, "sessions-*.jsonl").SelectMany(File.ReadAllLines).Count(x => x.Contains("\"actor\":1234}")) == 8);
                Require(!new SessionJournal(Path.Combine(folder.FullName, "absent")).Record(SessionEvent.Issued, 1));
            });
            await Verify("fresh channel totals, stale and malformed reports", () =>
            {
                var now = DateTime.UtcNow;
                var path = Path.Combine(folder.FullName, "master.status");
                File.WriteAllText(path, $"v1|{now.Ticks}|1048576\nVGVzdA==|1|12|250\n");
                Require(MasterSample.Load(folder.FullName, now)?.Channels.Single().Online == 12);
                Require(MasterSample.Load(folder.FullName, now.AddSeconds(31)) == null);
                File.WriteAllText(path, "invalid");
                Require(MasterSample.Load(folder.FullName, now) == null);
                return Task.CompletedTask;
            });
            Console.WriteLine($"PASS: {passed} real HTTPS loopback management host scenarios (synthetic game data).");
        }
        finally { await app.StopAsync(); folder.Delete(true); }
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Management host test assertion failed.");
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan amount) => _now += amount;
    }

    private sealed class FakeAudit : IManagementReadAuditSink
    {
        public readonly ConcurrentQueue<ManagementReadAuditEvent> Entries = new();
        public volatile bool Failure;
        public void Append(ManagementReadAuditEvent entry)
        {
            if (Failure) throw new InvalidOperationException("synthetic audit failure");
            Entries.Enqueue(entry);
        }
    }

    private sealed class FakeStore : IManagementReadStore, IManagementNameLookup
    {
        public long ResolveName(string name, bool character) => (name, character) switch
        {
            ("synthetic-character", true) => 1001,
            ("synthetic-admin", true) => 2002,
            ("synthetic-target", false) => 101,
            _ => 0
        };
        public volatile bool Revoked, PromoteOnSecondRead;
        private int _targetReads;
        private readonly Dictionary<long, AuthorityType> _authority = new()
        {
            [1] = AuthorityType.GM, [2] = AuthorityType.ADMIN, [3] = AuthorityType.DEV, [4] = AuthorityType.User,
            [101] = AuthorityType.User, [9007199254740993L] = AuthorityType.User
        };
        public ManagementStaffAccess LoadStaffAccess(long actorId) =>
            _authority.TryGetValue(actorId, out var authority) ?
                new ManagementStaffAccess(authority, !(Revoked && actorId == 1), StaffPermission.All) : null;
        public ManagementAccount FindAccount(long id)
        {
            if (!_authority.TryGetValue(id, out var authority)) return null;
            var result = new ManagementAccount(id, "synthetic-target", authority);
            if (id == 101 && PromoteOnSecondRead && Interlocked.Increment(ref _targetReads) == 2)
                _authority[id] = AuthorityType.ADMIN;
            return result;
        }
        public void RestoreTarget()
        {
            PromoteOnSecondRead = false;
            _authority[101] = AuthorityType.User;
            _targetReads = 0;
        }
        public ManagementCharacter FindCharacter(long id) => id switch
        {
            1001 => new ManagementCharacter(id, 101, "synthetic-character", 10, 5, 1),
            2002 => new ManagementCharacter(id, 2, "synthetic-admin", 10, 5, 1),
            _ => null
        };
        public IReadOnlyList<ManagementCharacter> ListCharacters(long accountId, int offset, int take) =>
            new[] { FindCharacter(1001), FindCharacter(2002) }.Where(c => c.AccountId == accountId).Skip(offset).Take(take).ToArray();
        public IReadOnlyList<ManagementInventoryItem> ListInventory(long characterId, InventoryType type, int offset, int take) =>
            new[] { new ManagementInventoryItem(Guid.NewGuid(), characterId, type, 1, 12, 2) }.Skip(offset).Take(take).ToArray();
        public IReadOnlyList<ManagementAuditEntry> ListAudit(long accountId, int offset, int take) =>
            new[] { new ManagementAuditEntry(1, accountId, DateTime.UtcNow, GmCommandAuditOutcome.Executed) }.Skip(offset).Take(take).ToArray();
    }
}
