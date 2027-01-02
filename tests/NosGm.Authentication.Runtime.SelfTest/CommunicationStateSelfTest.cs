using System.Runtime.CompilerServices;
using Microsoft.Extensions.Configuration;
using NosGm.Authentication.Server;
using NosGm.Authentication.Server.State;
using WireV1 = NosGm.Cluster.Wire.V1;

internal static class CommunicationStateSelfTest
{
    [ModuleInitializer]
    public static void Run()
    {
        var values = new Dictionary<string, string>
        {
            [CommunicationRuntimeOptions.MaximumAccountsVariable] = "10",
            [CommunicationRuntimeOptions.MaximumWorldsVariable] = "10",
            [CommunicationRuntimeOptions.SessionTtlVariable] = "60",
            [CommunicationRuntimeOptions.GlacernonPortVariable] = "5100"
        };
        CommunicationRuntimeOptions options =
            CommunicationRuntimeOptions.Load(
                new ConfigurationBuilder()
                    .AddInMemoryCollection(values)
                    .Build());
        var time = new CommunicationMutableTimeProvider(
            new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var state = new ClusterCommunicationState(options, time);
        Guid worldOne =
            Guid.Parse("11111111-2222-3333-4444-555555555555");
        Guid worldTwo =
            Guid.Parse("22222222-3333-4444-5555-666666666666");
        Guid glacernon =
            Guid.Parse("33333333-4444-5555-6666-777777777777");

        AssertEqual(
            WireV1.CommunicationResultCode.Success,
            state.RegisterWorldServer(
                worldOne,
                "127.0.0.1",
                1337,
                100,
                "S2-Sumeria").Result,
            "Communication state registers the first World");
        AssertEqual(
            1,
            state.RegisterWorldServer(
                worldOne,
                "127.0.0.1",
                1337,
                100,
                "S2-Sumeria").ChannelId,
            "Identical World registration is idempotent");
        AssertEqual(
            2,
            state.RegisterWorldServer(
                worldTwo,
                "127.0.0.1",
                1338,
                100,
                "S2-Sumeria").ChannelId,
            "World channels are allocated deterministically per group");
        AssertEqual(
            CommunicationRuntimeOptions.GlacernonChannelId,
            state.RegisterWorldServer(
                glacernon,
                "127.0.0.1",
                5100,
                100,
                "S2-Sumeria").ChannelId,
            "Glacernon retains its special channel identity");
        AssertEqual(
            2,
            state.ListVisibleWorldServers().Count,
            "The Login projection excludes the Glacernon channel");

        const long accountId = 42;
        const int sessionId = 50219;
        const long characterId = 10004;
        AssertEqual(
            WireV1.CommunicationResultCode.Success,
            state.RegisterAccountLogin(
                accountId,
                sessionId,
                "127.0.0.1"),
            "Login registers an account/session tuple");
        AssertEqual(
            true,
            state.IsAccountSessionRegistered(accountId, sessionId),
            "The exact account/session tuple is visible");
        AssertEqual(
            true,
            state.IsLoginPermitted(accountId, sessionId),
            "A detached registered session may enter World");
        AssertEqual(
            WireV1.CommunicationResultCode.NotFound,
            state.ConnectAccount(worldOne, accountId, sessionId + 1),
            "A mismatched SessionID cannot attach to World");
        AssertEqual(
            WireV1.CommunicationResultCode.Success,
            state.ConnectAccount(worldOne, accountId, sessionId),
            "World attaches the exact account/session tuple");
        AssertEqual(
            true,
            state.IsAccountConnected(accountId),
            "The attached account is reported connected");
        AssertEqual(
            false,
            state.IsLoginPermitted(accountId, sessionId),
            "An attached account cannot repeat the normal World handoff");
        AssertEqual(
            WireV1.CommunicationResultCode.Success,
            state.ConnectCharacter(
                worldOne,
                accountId,
                sessionId,
                characterId),
            "World attaches the selected character");
        AssertEqual(
            1,
            state.ListVisibleWorldServers()[0].ConnectedAccounts,
            "Typed World snapshots include bounded connection counts");
        AssertEqual(
            WireV1.CommunicationResultCode.Success,
            state.DisconnectAccount(
                accountId,
                sessionId,
                true),
            "Gameforge reselection preserves the exact registration");
        AssertEqual(
            true,
            state.IsAccountSessionRegistered(accountId, sessionId),
            "Preserved reselection keeps the stable SessionID");
        AssertEqual(
            true,
            state.IsLoginPermitted(accountId, sessionId),
            "Preserved reselection may receive a fresh World handoff");

        AssertEqual(
            WireV1.CommunicationResultCode.Success,
            state.ConnectAccount(worldTwo, accountId, sessionId),
            "The preserved session can attach to another channel");
        AssertEqual(
            WireV1.CommunicationResultCode.Success,
            state.ConnectCharacter(
                worldTwo,
                accountId,
                sessionId,
                characterId),
            "The preserved session can select a character again");
        AssertEqual(
            WireV1.CommunicationResultCode.Success,
            state.DisconnectCharacter(
                worldTwo,
                accountId,
                sessionId,
                characterId),
            "Character disconnect detaches the World but preserves the login tuple");
        AssertEqual(
            true,
            state.IsLoginPermitted(accountId, sessionId),
            "Character disconnect returns the tuple to Login-permitted state");

        time.Advance(TimeSpan.FromSeconds(61));
        AssertEqual(
            false,
            state.IsAccountSessionRegistered(accountId, sessionId),
            "Unpulsed communication sessions expire after the bounded TTL");
        AssertEqual(
            0,
            state.AccountCount,
            "Expired account registrations are removed from state");

        AssertEqual(
            WireV1.CommunicationResultCode.Success,
            state.UnregisterWorldServer(worldOne),
            "World unregister succeeds exactly once");
        AssertEqual(
            WireV1.CommunicationResultCode.NotFound,
            state.UnregisterWorldServer(worldOne),
            "Repeated World unregister fails closed");

        CheckAtomicAdmission(options, time);
        CheckAdmissionLifecycle(options, time);
        Console.WriteLine(
            "[PASS] Communication state runtime lifecycle self-test");
    }

    private static void CheckAtomicAdmission(CommunicationRuntimeOptions options, CommunicationMutableTimeProvider time)
    {
        var state = new ClusterCommunicationState(options, time);
        var permits = new GameforgeAuthenticationState(time);
        Guid world = Guid.NewGuid();
        Guid first = Guid.NewGuid();
        Guid next = Guid.NewGuid();
        const string owner = "synthetic-world-owner";
        const string ip = "127.0.0.1";
        var ok = WireV1.CommunicationResultCode.Success;
        var authOk = NosGm.Cluster.Contracts.Authentication.Runtime.AuthenticationTransportResultCode.Success;

        AssertEqual(ok, state.RegisterWorldServer(world, ip, 1337, 1, "admission-test", owner).Result,
            "Atomic state owns one-slot test World");
        AssertEqual(ok, state.RegisterAccountLogin(101, 601, ip), "First synthetic account registered");
        AssertEqual(ok, state.RegisterAccountLogin(102, 602, ip), "Second synthetic account registered");
        AssertEqual(authOk, permits.TryIssuePermit(101, 601, ip, TimeSpan.FromSeconds(30)), "First permit");
        AssertEqual(authOk, permits.TryIssuePermit(102, 602, ip, TimeSpan.FromSeconds(30)), "Second permit");
        AssertEqual(ok, state.AdmitWorldAccount(world, 101, 601, ip, first, owner, permits), "First atomic state binding");
        AssertEqual(WireV1.CommunicationResultCode.CapacityExceeded,
            state.AdmitWorldAccount(world, 102, 602, ip, next, owner, permits), "Bounded World capacity denies second account");
        AssertEqual(1, permits.PermitCount, "Capacity denial did not consume second permit");
        AssertEqual(ok, state.ReleaseWorldAccount(world, 101, 601, first, owner, false), "Slot released");
        AssertEqual(ok, state.AdmitWorldAccount(world, 102, 602, ip, next, owner, permits), "Second account claims freed slot");
        time.Advance(TimeSpan.FromSeconds(61));
        AssertEqual(false, state.IsAccountConnected(102), "Unpulsed modern account lease expires using existing TTL");
        AssertEqual(WireV1.CommunicationResultCode.NotFound,
            state.ReleaseWorldAccount(world, 102, 602, next, owner, false), "Expired lease cannot mutate authority");
        Console.WriteLine("[PASS] Foundation 20.0 atomic admission state capacity, permit conservation and expiry.");
    }

    private static void CheckAdmissionLifecycle(CommunicationRuntimeOptions options, CommunicationMutableTimeProvider time)
    {
        var state = new ClusterCommunicationState(options, time);
        var permits = new GameforgeAuthenticationState(time);
        Guid world = Guid.NewGuid();
        Guid lease = Guid.NewGuid();
        Guid otherLease = Guid.NewGuid();
        Guid stale = Guid.NewGuid();
        const string owner = "synthetic-lifecycle-owner";
        const string ip = "127.0.0.1";
        var ok = WireV1.CommunicationResultCode.Success;
        var conflict = WireV1.CommunicationResultCode.Conflict;
        var unauthorized = WireV1.CommunicationResultCode.Unauthorized;
        var missing = WireV1.CommunicationResultCode.NotFound;
        var authOk = NosGm.Cluster.Contracts.Authentication.Runtime.AuthenticationTransportResultCode.Success;

        AssertEqual(ok, state.RegisterWorldServer(world, ip, 1337, 2, "lifecycle", owner).Result, "Register lifecycle World");
        AssertEqual(ok, state.RegisterAccountLogin(201, 701, ip), "Register first lifecycle account");
        AssertEqual(ok, state.RegisterAccountLogin(202, 702, ip), "Register second lifecycle account");
        AssertEqual(authOk, permits.TryIssuePermit(201, 701, ip, TimeSpan.FromSeconds(30)), "Issue first lifecycle permit");
        AssertEqual(authOk, permits.TryIssuePermit(202, 702, ip, TimeSpan.FromSeconds(30)), "Issue second lifecycle permit");
        AssertEqual(ok, state.AdmitWorldAccount(world, 201, 701, ip, lease, owner, permits), "Admit first lifecycle account");
        AssertEqual(ok, state.BindWorldAdmissionCharacter(world, 201, 701, lease, owner, 301), "Reserve character");
        AssertEqual(ok, state.BindWorldAdmissionCharacter(world, 201, 701, lease, owner, 301), "Exact character bind is idempotent");
        AssertEqual(conflict, state.BindWorldAdmissionCharacter(world, 201, 701, lease, owner, 302), "No character replacement in same lease");
        AssertEqual(conflict, state.BindWorldAdmissionCharacter(world, 201, 701, stale, owner, 301), "Stale character bind rejected");
        AssertEqual(unauthorized, state.BindWorldAdmissionCharacter(world, 201, 701, lease, "wrong-owner", 301), "Wrong owner cannot bind");
        AssertEqual(WireV1.CommunicationResultCode.InvalidRequest,
            state.BindWorldAdmissionCharacter(world, 201, 701, lease, owner, 0), "Invalid character denied");
        AssertEqual(ok, state.ConnectAccount(world, 202, 702), "Legacy account on same World");
        AssertEqual(conflict, state.ConnectCharacter(world, 202, 702, 301), "Legacy path cannot duplicate reserved character");
        AssertEqual(ok, state.DisconnectAccount(202, 702, true), "Detach legacy account without deleting login");
        AssertEqual(ok, state.AdmitWorldAccount(world, 202, 702, ip, otherLease, owner, permits), "Admit second lifecycle account");
        AssertEqual(conflict, state.BindWorldAdmissionCharacter(world, 202, 702, otherLease, owner, 301), "Modern path cannot duplicate reserved character");
        AssertEqual(ok, state.ReleaseWorldAccount(world, 201, 701, lease, owner, true), "Exact release frees reserved character and keeps login");
        AssertEqual(ok, state.BindWorldAdmissionCharacter(world, 202, 702, otherLease, owner, 301), "Released character is available to authorized caller");
        AssertEqual(conflict, state.BindWorldAdmissionCharacter(world, 201, 701, lease, owner, 302), "Released lease cannot bind again");

        time.Advance(TimeSpan.FromSeconds(40));
        AssertEqual(conflict, state.PulseAccount(202, 702), "Legacy heartbeat cannot pulse modern lease");
        AssertEqual(conflict, state.PulseWorldAdmission(world, 202, 702, stale, owner), "Stale heartbeat rejected");
        AssertEqual(ok, state.PulseWorldAdmission(world, 202, 702, otherLease, owner), "Exact heartbeat extends lease using existing TTL");
        time.Advance(TimeSpan.FromSeconds(59));
        AssertEqual(true, state.IsAccountConnected(202), "Lease survives original TTL after valid heartbeat");
        AssertEqual(unauthorized, state.PulseWorldAdmission(world, 202, 702, otherLease, "wrong-owner"), "Wrong owner heartbeat denied near expiry");
        AssertEqual(conflict, state.PulseWorldAdmission(world, 202, 702, stale, owner), "Stale heartbeat denied near expiry");
        AssertEqual(missing, state.PulseWorldAdmission(world, 202, 703, otherLease, owner), "Wrong session heartbeat rejected");
        time.Advance(TimeSpan.FromSeconds(1));
        AssertEqual(false, state.IsAccountConnected(202), "Failed heartbeats did not postpone exact TTL boundary");
        AssertEqual(missing, state.PulseWorldAdmission(world, 202, 702, otherLease, owner), "Expired lease cannot be resurrected");
        AssertEqual(missing, state.BindWorldAdmissionCharacter(world, 202, 702, otherLease, owner, 301), "Expired lease cannot bind");
        Console.WriteLine("[PASS] Foundation 21.0 exact lease heartbeat, character reservation, duplicate prevention and expiry.");
    }

    internal static async Task CheckTransfersAsync()
    {
        var time = new CommunicationMutableTimeProvider(DateTimeOffset.UnixEpoch);
        var options = CommunicationRuntimeOptions.Load(new ConfigurationBuilder().Build());
        var state = new ClusterCommunicationState(options, time);
        var grants = new GameforgeAuthenticationState(time);
        var ok = WireV1.CommunicationResultCode.Success;
        var denied = WireV1.CommunicationResultCode.Unauthorized;
        var conflict = WireV1.CommunicationResultCode.Conflict;
        var permitOk = NosGm.Cluster.Contracts.Authentication.Runtime.AuthenticationTransportResultCode.Success;
        const string ip = "127.0.0.1";
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), other = Guid.NewGuid(), lease = Guid.NewGuid();
        AssertEqual(ok, state.RegisterWorldServer(a, ip, 1337, 6, "lab", "source").Result, "Transfer source");
        AssertEqual(ok, state.RegisterWorldServer(b, ip, 1338, 6, "lab", "target").Result, "Transfer destination");
        AssertEqual(ok, state.RegisterWorldServer(other, ip, 1339, 6, "other", "third").Result, "Other group");
        AssertEqual(ok, state.RegisterAccountLogin(11, 22, ip), "Transfer login");
        void Issue() => AssertEqual(permitOk, state.IssueWorldPermit(grants, 11, 22, ip, TimeSpan.FromSeconds(60)),
            "Login permit");
        Issue();
        AssertEqual(ok, state.AdmitWorldAccount(a, 11, 22, ip, lease, "source", grants), "Source admission");
        AssertEqual(conflict, state.BeginWorldTransfer(a, 11, 22, lease, "source", b, grants), "Selection required");
        AssertEqual(ok, state.BindWorldAdmissionCharacter(a, 11, 22, lease, "source", 33), "Transfer character");
        AssertEqual(denied, state.BeginWorldTransfer(a, 11, 22, lease, "wrong", b, grants), "Wrong owner");
        AssertEqual(denied, state.BeginWorldTransfer(a, 11, 22, lease, "source", other, grants), "Wrong group");
        AssertEqual(conflict, state.BeginWorldTransfer(a, 11, 22, Guid.NewGuid(), "source", b, grants), "Stale lease");
        Issue();
        var sends = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            state.BeginWorldTransfer(a, 11, 22, lease, "source", b, grants))));
        AssertEqual(1, sends.Count(x => x == ok), "One source surrender");
        AssertEqual(7, sends.Count(x => x == conflict), "Replayed surrender refused");
        AssertEqual(0, grants.PermitCount, "No pre-transfer permit retained");
        AssertEqual(conflict, state.ReleaseWorldAccount(a, 11, 22, lease, "source", false), "No late source release");
        AssertEqual(conflict, state.ConnectAccount(a, 11, 22), "No legacy attach");
        AssertEqual(conflict, state.DisconnectAccount(11, 22, false), "No legacy teardown");
        AssertEqual(conflict, state.PulseAccount(11, 22), "No legacy renewal");
        AssertEqual(conflict, state.RegisterAccountLogin(11, 23, ip), "No replacement login");
        AssertEqual(ok, state.RegisterAccountLogin(12, 24, ip), "Observer login");
        AssertEqual(ok, state.ConnectAccount(a, 12, 24), "Observer attach");
        AssertEqual(conflict, state.ConnectCharacter(a, 12, 24, 33), "Character reserved in transit");
        Issue();
        AssertEqual(conflict, state.AdmitWorldAccount(a, 11, 22, ip, Guid.NewGuid(), "source", grants), "Wrong channel");
        AssertEqual(denied, state.AdmitWorldAccount(b, 11, 22, ip, Guid.NewGuid(), "source", grants), "Wrong instance");
        AssertEqual(NosGm.Cluster.Contracts.Authentication.Runtime.AuthenticationTransportResultCode.NotFoundOrExpired,
            grants.TryConsumePermit(11, 22, ip), "Unscoped consumer cannot burn transfer");
        AssertEqual(1, grants.PermitCount, "Wrong destination preserves permit");
        var leases = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid()).ToArray();
        var claims = await Task.WhenAll(leases.Select(key => Task.Run(() =>
            state.AdmitWorldAccount(b, 11, 22, ip, key, "target", grants))));
        AssertEqual(1, claims.Count(x => x == ok), "Single destination claim");
        AssertEqual(7, claims.Count(x => x == conflict), "Concurrent claims refused");
        var winner = leases[Array.IndexOf(claims, ok)];
        AssertEqual(conflict, state.BindWorldAdmissionCharacter(b, 11, 22, winner, "target", 34), "Same character required");
        AssertEqual(ok, state.BindWorldAdmissionCharacter(b, 11, 22, winner, "target", 33), "Target selection");
        AssertEqual(ok, state.BeginWorldTransfer(b, 11, 22, winner, "target", a, grants), "Return handoff");
        Issue();
        AssertEqual(denied, state.UnregisterWorldServer(a, "wrong"), "Pending target owner protected");
        AssertEqual(ok, state.UnregisterWorldServer(a, "source"), "Target unregister");
        AssertEqual(ok, state.RegisterWorldServer(a, ip, 1337, 6, "lab", "source").Result, "Target re-register");
        AssertEqual(conflict, state.AdmitWorldAccount(a, 11, 22, ip, Guid.NewGuid(), "source", grants), "World generation isolated");
        time.Advance(TimeSpan.FromSeconds(14));
        AssertEqual(true, state.IsAccountSessionRegistered(11, 22), "Reservation before expiry");
        time.Advance(TimeSpan.FromSeconds(1));
        AssertEqual(false, state.IsAccountSessionRegistered(11, 22), "Reservation expires exactly at deadline");
        // Issuance sweeps expired permits. A still-live scoped permit would conflict.
        AssertEqual(permitOk, grants.TryIssuePermit(11, 22, ip, TimeSpan.FromSeconds(30)),
            "Scoped lifetime capped by reservation");
        Console.WriteLine("[PASS] Foundation 40.3-B concurrent authority transfers, isolation and deterministic expiry");
    }

    internal static async Task CheckWorldLivenessAsync()
    {
        var time = new CommunicationMutableTimeProvider(DateTimeOffset.UnixEpoch);
        var options = CommunicationRuntimeOptions.Load(new ConfigurationBuilder().Build());
        var state = new ClusterCommunicationState(options, time);
        var permits = new GameforgeAuthenticationState(time);
        var ok = WireV1.CommunicationResultCode.Success;
        var missing = WireV1.CommunicationResultCode.NotFound;
        var denied = WireV1.CommunicationResultCode.Unauthorized;
        var conflict = WireV1.CommunicationResultCode.Conflict;
        const string ip = "127.0.0.1";
        Guid legacy = Guid.NewGuid(), live = Guid.NewGuid(), dead = Guid.NewGuid(), lease = Guid.NewGuid();
        ClusterCommunicationState.RegisterWorldResult Register(Guid id, int port) =>
            state.RegisterWorldServer(id, ip, port, 2, "lab", "owner", leased: true);
        AssertEqual(ok, state.RegisterWorldServer(legacy, ip, 1336, 2, "lab").Result, "Permanent registration");
        AssertEqual(ok, Register(live, 1337).Result, "Healthy idle World");
        var original = Register(dead, 1338);
        AssertEqual(ok, original.Result, "Leased target");
        AssertEqual(conflict, Register(Guid.NewGuid(), 1338).Result, "No duplicate live endpoint");
        AssertEqual(missing, state.PulseWorldServer(legacy, "owner"), "Cannot upgrade legacy World by pulse");
        AssertEqual(denied, state.UnregisterWorldServer(dead, "other"), "Idle World owner required");
        AssertEqual(ok, state.RegisterAccountLogin(11, 22, ip), "Leased login");
        AssertEqual(conflict, state.ConnectAccount(dead, 11, 22), "No legacy attachment to leased host");
        AssertEqual(NosGm.Cluster.Contracts.Authentication.Runtime.AuthenticationTransportResultCode.Success,
            permits.TryIssuePermit(11, 22, ip, TimeSpan.FromSeconds(30)), "World permit");
        AssertEqual(ok, state.AdmitWorldAccount(dead, 11, 22, ip, lease, "owner", permits), "Leased admission");
        AssertEqual(ok, state.BindWorldAdmissionCharacter(dead, 11, 22, lease, "owner", 33), "Leased character");
        time.Advance(TimeSpan.FromMilliseconds(7999));
        AssertEqual(ok, state.PulseWorldServer(live, "owner"), "Renew independent of player count");
        AssertEqual(denied, state.PulseWorldServer(dead, "other"), "Wrong owner cannot renew");
        AssertEqual(ok, Register(dead, 1338).Result, "Matching registration retry");
        AssertEqual(ok, state.PulseWorldAdmission(dead, 11, 22, lease, "owner"), "Player heartbeat before deadline");
        time.Advance(TimeSpan.FromMilliseconds(1));
        var pulses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            Task.Run(() => state.PulseWorldServer(dead, "owner"))));
        AssertEqual(8, pulses.Count(x => x == missing), "Concurrent late heartbeats cannot resurrect channel");
        AssertEqual(2, state.ListVisibleWorldServers().Count, "Permanent and renewed Worlds remain");
        AssertEqual(false, state.IsAccountConnected(11), "Expired World no longer connected");
        AssertEqual(true, state.IsAccountSessionRegistered(11, 22), "Old session fenced until original expiry");
        AssertEqual(conflict, state.RegisterAccountLogin(11, 23, ip), "No early takeover after outage");
        AssertEqual(missing, state.PulseWorldAdmission(dead, 11, 22, lease, "owner"), "Stale checkpoint denied");
        AssertEqual(missing, state.ReleaseWorldAccount(dead, 11, 22, lease, "owner", false), "Late release refused");
        AssertEqual(conflict, Register(dead, 1338).Result, "Retired boot cannot re-register");
        AssertEqual(conflict, state.RegisterWorldServer(dead, ip, 1338, 2, "lab").Result, "No downgrade after expiry");
        var replacement = Guid.NewGuid();
        AssertEqual(original.ChannelId, Register(replacement, 1338).ChannelId, "New generation reuses channel");
        AssertEqual(missing, state.UnregisterWorldServer(dead, "owner"), "Late stop cannot remove replacement");
        AssertEqual(ok, state.PulseWorldServer(replacement, "owner"), "Replacement unaffected");
        AssertEqual(ok, state.UnregisterWorldServer(replacement, "owner"), "Exact clean stop");
        AssertEqual(conflict, Register(replacement, 1338).Result, "Clean stop also fences its generation");
        time.Advance(TimeSpan.FromSeconds(options.SessionTtlSeconds));
        AssertEqual(1, state.WorldCount, "Only permanent World survives");
        AssertEqual(ok, state.RegisterAccountLogin(11, 23, ip), "Fresh login after expiry");
        Console.WriteLine("[PASS] Foundation 40.3-C monotonic expiry, concurrent stale pulses, legacy isolation and restart");
    }

    internal static void CheckAuthorityGeneration()
    {
        var legacy = new CommunicationCallbackRuntimeIdentity(TimeProvider.System);
        var pinned = new CommunicationCallbackRuntimeIdentity(TimeProvider.System, true);
        string previous = legacy.GenerationId.ToString("D");
        string current = pinned.GenerationId.ToString("D");
        AssertEqual(true, legacy.Accepts("") && legacy.Accepts(previous) && !legacy.Accepts(current),
            "40.3-D compatibility accepts absent or matching authority generation");
        AssertEqual(true, pinned.Accepts(current) && !pinned.Accepts(previous) &&
            !pinned.Accepts(null) && !pinned.Accepts("") && !pinned.Accepts("invalid") &&
            !pinned.Accepts(" " + current) && !pinned.Accepts(Guid.Empty.ToString("D")),
            "40.3-D recovery requires the current authority generation");
    }

    private static void AssertEqual<T>(T expected, T actual, string name)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException(
                $"{name}: expected '{expected}', received '{actual}'.");
        }

        Console.WriteLine($"[PASS] {name}");
    }

    private sealed class CommunicationMutableTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public CommunicationMutableTimeProvider(DateTimeOffset utcNow)
        {
            _utcNow = utcNow;
        }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _utcNow.Ticks;

        public override DateTimeOffset GetUtcNow()
        {
            return _utcNow;
        }

        public void Advance(TimeSpan duration)
        {
            _utcNow = _utcNow.Add(duration);
        }
    }
}
