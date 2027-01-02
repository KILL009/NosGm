using Microsoft.Extensions.Configuration;
using Grpc.Core;
using NosGm.Authentication.Client;
using NosGm.Authentication.Server;
using NosGm.Authentication.Server.Security;
using NosGm.Authentication.Server.State;
using NosGm.Cluster.Contracts.Authentication.Runtime;
using NosGm.Cluster.Contracts.V1;
using WireNodeRole = NosGm.Cluster.Wire.V1.ClusterNodeRole;

if (args.Length > 0 &&
    string.Equals(
        args[0],
        "--generate-ci-certificate-bundle",
        StringComparison.Ordinal))
{
    if (args.Length != 3 ||
        !int.TryParse(args[2], out int keyLength))
    {
        throw new InvalidOperationException(
            "Usage: --generate-ci-certificate-bundle <output-directory> <key-length>");
    }

    Console.WriteLine(
        LocalAuthenticationCertificateGenerator.Generate(
            args[1],
            keyLength));
    return;
}

await CommunicationStateSelfTest.CheckTransfersAsync();
await CommunicationStateSelfTest.CheckWorldLivenessAsync();
CommunicationStateSelfTest.CheckAuthorityGeneration();

static void AssertEqual<T>(T expected, T actual, string name)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException(
            $"{name}: expected '{expected}', received '{actual}'.");
    }

    Console.WriteLine($"[PASS] {name}");
}

static void AssertThrows<TException>(Action action, string name)
    where TException : Exception
{
    try
    {
        action();
    }
    catch (TException)
    {
        Console.WriteLine($"[PASS] {name}");
        return;
    }

    throw new InvalidOperationException(
        $"{name}: expected {typeof(TException).Name}.");
}

static string ReadRequiredEnvironment(string variableName)
{
    string value = Environment.GetEnvironmentVariable(variableName);
    if (string.IsNullOrWhiteSpace(value))
    {
        throw new InvalidOperationException(
            $"Live gRPC acceptance requires {variableName}.");
    }

    return value;
}

static AuthenticationGrpcClientOptions LoadLiveClientOptions(
    ClusterNodeRole role,
    string roleName, string instanceId = null)
{
    string prefix =
        "NOSGM_AUTH_GRPC_LIVE_" + roleName.ToUpperInvariant();
    return AuthenticationGrpcClientOptions.Load(
        role,
        variableName => variableName switch
        {
            AuthenticationGrpcClientOptions.AddressVariable =>
                ReadRequiredEnvironment(
                    AuthenticationGrpcClientOptions.AddressVariable),
            AuthenticationGrpcClientOptions.CertificatePathVariable =>
                ReadRequiredEnvironment(prefix + "_CERT_PATH"),
            AuthenticationGrpcClientOptions.CertificatePasswordVariable =>
                Environment.GetEnvironmentVariable(
                    prefix + "_CERT_PASSWORD") ?? string.Empty,
            AuthenticationGrpcClientOptions
                    .TrustedRootCertificatePathVariable =>
                Environment.GetEnvironmentVariable(
                    AuthenticationGrpcClientOptions
                        .TrustedRootCertificatePathVariable),
            AuthenticationGrpcClientOptions.CallerInstanceIdVariable =>
                instanceId ?? ("acceptance-" + roleName.ToLowerInvariant() + "-1"),
            AuthenticationGrpcClientOptions.DeadlineVariable => "10000",
            AuthenticationGrpcClientOptions.WireModeVariable =>
                Environment.GetEnvironmentVariable(
                    AuthenticationGrpcClientOptions.WireModeVariable),
            _ => null
        });
}

static async Task AssertPermissionDeniedAsync(
    Func<Task> action,
    string name)
{
    try
    {
        await action();
    }
    catch (RpcException exception)
        when (exception.StatusCode == StatusCode.PermissionDenied)
    {
        Console.WriteLine($"[PASS] {name}");
        return;
    }

    throw new InvalidOperationException(
        $"{name}: expected a permission-denied gRPC response.");
}

static async Task RunLiveGrpcAcceptanceAsync()
{
    using var authBridge =
        new GrpcGameforgeAuthenticationTransport(
            LoadLiveClientOptions(
                ClusterNodeRole.AuthBridge,
                "AuthBridge"));
    using var login =
        new GrpcGameforgeAuthenticationTransport(
            LoadLiveClientOptions(ClusterNodeRole.Login, "Login"));
    using var world =
        new GrpcGameforgeAuthenticationTransport(
            LoadLiveClientOptions(ClusterNodeRole.World, "World"));
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));

    string authorizationCode = Guid.NewGuid().ToString("D");
    string installationId = Guid.NewGuid().ToString("D");
    const uint countryId = 5;

    AssertEqual(
        AuthenticationTransportResultCode.Success,
        await authBridge.IssueAuthTicketAsync(
            "grpc-acceptance",
            authorizationCode,
            installationId,
            countryId,
            timeout.Token),
        "Live AuthBridge certificate issues a ticket through mTLS");

    await AssertPermissionDeniedAsync(
        async () =>
        {
            await authBridge.ConsumeAuthTicketAsync(
                authorizationCode,
                installationId,
                countryId,
                61000,
                timeout.Token);
        },
        "Live role policy rejects AuthBridge ticket consumption");

    AuthenticationTicketConsumptionResult first =
        await login.ConsumeAuthTicketAsync(
            authorizationCode,
            installationId,
            countryId,
            61001,
            timeout.Token);
    AuthenticationTicketConsumptionResult second =
        await login.ConsumeAuthTicketAsync(
            authorizationCode,
            installationId,
            countryId,
            61002,
            timeout.Token);
    AuthenticationTicketConsumptionResult third =
        await login.ConsumeAuthTicketAsync(
            authorizationCode,
            installationId,
            countryId,
            61003,
            timeout.Token);
    AuthenticationTicketConsumptionResult fourth =
        await login.ConsumeAuthTicketAsync(
            authorizationCode,
            installationId,
            countryId,
            61004,
            timeout.Token);

    AssertEqual(
        AuthenticationTransportResultCode.Success,
        first.Result,
        "Live Login certificate consumes the first ticket entry");
    AssertEqual(
        first.SessionId,
        second.SessionId,
        "Live second Login stage preserves the SessionID");
    AssertEqual(
        first.SessionId,
        third.SessionId,
        "Live third Login stage preserves the SessionID");
    AssertEqual(
        AuthenticationTransportResultCode.Success,
        fourth.Result,
        "Live fourth Login entry remains inside the active-session lease");
    AssertEqual(
        first.SessionId,
        fourth.SessionId,
        "Live fourth Login entry preserves the SessionID");
    AssertEqual(
        4,
        fourth.ConsumptionNumber,
        "Live fourth Login entry advances the active-session counter");

    const long accountId = 9100001;
    AssertEqual(
        AuthenticationTransportResultCode.Success,
        await login.IssueWorldPermitAsync(
            accountId,
            first.SessionId,
            "127.0.0.1",
            timeout.Token),
        "Live Login certificate issues a World permit");
    AssertEqual(
        AuthenticationTransportResultCode.Success,
        await world.ConsumeWorldPermitAsync(
            accountId,
            first.SessionId,
            "127.0.0.1",
            timeout.Token),
        "Live World certificate consumes its permit");
    AssertEqual(
        AuthenticationTransportResultCode.NotFoundOrExpired,
        await world.ConsumeWorldPermitAsync(
            accountId,
            first.SessionId,
            "127.0.0.1",
            timeout.Token),
        "Live World permit cannot be replayed");
    AssertEqual(
        AuthenticationTransportResultCode.Success,
        await login.IssueWorldPermitAsync(
            accountId,
            first.SessionId,
            "127.0.0.1",
            timeout.Token),
        "Live Login issues a fresh character-reselection permit");
    AssertEqual(
        AuthenticationTransportResultCode.Success,
        await world.ConsumeWorldPermitAsync(
            accountId,
            first.SessionId,
            "127.0.0.1",
            timeout.Token),
        "Live World consumes the fresh character-reselection permit");
    AssertEqual(
        AuthenticationTransportResultCode.NotFoundOrExpired,
        await world.ConsumeWorldPermitAsync(
            accountId,
            first.SessionId,
            "127.0.0.1",
            timeout.Token),
        "Live character-reselection permit cannot be replayed");

    AssertEqual(
        AuthenticationTransportResultCode.Success,
        await login.IssueWorldPermitAsync(
            accountId + 1,
            first.SessionId + 1,
            string.Empty,
            timeout.Token),
        "Live Login certificate issues the revocation test permit");
    AssertEqual(
        AuthenticationTransportResultCode.Success,
        await login.RevokeWorldPermitAsync(
            accountId + 1,
            first.SessionId + 1,
            timeout.Token),
        "Live Login certificate revokes a World permit");
    AssertEqual(
        AuthenticationTransportResultCode.NotFoundOrExpired,
        await world.ConsumeWorldPermitAsync(
            accountId + 1,
            first.SessionId + 1,
            "127.0.0.1",
            timeout.Token),
        "A revoked live World permit cannot be consumed");

    await RunWorldPermitAdmissionAcceptanceAsync(login, timeout.Token);
    await RunAtomicWorldAdmissionAcceptanceAsync(login, timeout.Token);
    Console.WriteLine(
        "Live NosGM authentication gRPC acceptance completed successfully.");
}

// Exercise the production admission client against both actual authoritative
// gRPC services, not a permissive mock or alternate ticket store.
static async Task RunWorldPermitAdmissionAcceptanceAsync(
    GrpcGameforgeAuthenticationTransport login, CancellationToken token)
{
    var options = LoadLiveClientOptions(ClusterNodeRole.World, "World");
    using var admission = new WorldPermitAdmissionClient(options);
    using var communication = new NosGm.Communication.Client.GrpcClusterCommunicationTransport(
        LoadLiveClientOptions(ClusterNodeRole.Login, "Login"));
    AssertThrows<InvalidOperationException>(() =>
        new WorldPermitAdmissionClient(LoadLiveClientOptions(ClusterNodeRole.Login, "Login")),
        "World admission rejects the Login identity");

    const long account = 9100451;
    const int session = 61991;
    var peer = System.Net.IPAddress.Loopback;

    async Task IssueAsync()
    {
        AssertEqual(AuthenticationTransportResultCode.Success,
            await login.IssueWorldPermitAsync(account, session, peer.ToString(), token),
            "Live admission test issues a new permit");
    }

    try
    {
        await IssueAsync();
        AssertEqual(false, await admission.VerifyAsync(account, session, peer, token),
            "Permit alone cannot authorize an unregistered account");
        AssertEqual(NosGm.Communication.Client.CommunicationTransportResultCode.Success,
            await communication.RegisterAccountLoginAsync(account, session, peer.ToString(), token),
            "Live admission test registers exact account/session");
        AssertEqual(false, await admission.VerifyAsync(account, session + 1, peer, token),
            "Admission rejects a different session");
        AssertEqual(false, await admission.VerifyAsync(account, session, System.Net.IPAddress.Any, token),
            "Admission rejects an unspecified peer address");
        // The invalid/unregistered requests must not have consumed the permit.
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            try
            {
                await admission.VerifyAsync(account, session, peer, cancelled.Token);
                throw new InvalidOperationException("Cancelled admission was unexpectedly accepted.");
            }
            catch (OperationCanceledException) { }
        }
        AssertEqual(true, await admission.VerifyAsync(account, session, peer, token),
            "Registered account/session and peer-bound permit authorize the entry");
        AssertEqual(false, await admission.VerifyAsync(account, session, peer, token),
            "Admission rejects replay of a consumed permit");

        await IssueAsync();
        bool[] contenders = await Task.WhenAll(
            admission.VerifyAsync(account, session, peer, token),
            admission.VerifyAsync(account, session, peer, token));
        AssertEqual(1, contenders.Count(accepted => accepted),
            "Concurrent live permit admission has exactly one winner");

        await IssueAsync();
        AssertEqual(false, await admission.VerifyAsync(account, session,
            System.Net.IPAddress.Parse("127.0.0.2"), token),
            "Admission rejects wrong peer address");
        AssertEqual(false, await admission.VerifyAsync(account, session, peer, token),
            "Existing authority invalidates mismatched-IP permits; fresh entry required");

        await IssueAsync();
        AssertEqual(AuthenticationTransportResultCode.Success,
            await login.RevokeWorldPermitAsync(account, session, token), "Live admission permit revoked");
        AssertEqual(false, await admission.VerifyAsync(account, session, peer, token),
            "Admission rejects revoked permit");
        Console.WriteLine("[PASS] Foundation 19.0 live World permit admission, registration, peer identity, cancellation, replay and concurrency.");
    }
    finally
    {
        await login.RevokeWorldPermitAsync(account, session, token);
        await communication.DisconnectAccountAsync(account, session, false, token);
    }
}

// Exercise the additive authority RPC in both real gRPC wire modes.
// No live accounts, credentials or client assets are used.
static async Task RunAtomicWorldAdmissionAcceptanceAsync(
    GrpcGameforgeAuthenticationTransport login, CancellationToken token)
{
    var worldOptions = LoadLiveClientOptions(ClusterNodeRole.World, "World");
    var loginOptions = LoadLiveClientOptions(ClusterNodeRole.Login, "Login");
    using var admission = new WorldPermitAdmissionClient(worldOptions);
    using var world = new NosGm.Communication.Client.GrpcClusterCommunicationTransport(worldOptions);
    using var other = new WorldPermitAdmissionClient(LoadLiveClientOptions(
        ClusterNodeRole.World, "World", "foundation20-other-world"));
    using var wrongOwner = new NosGm.Communication.Client.GrpcClusterCommunicationTransport(
        LoadLiveClientOptions(ClusterNodeRole.World, "World", "foundation20-other-world"));
    using var communication = new NosGm.Communication.Client.GrpcClusterCommunicationTransport(loginOptions);
    Guid leased = Guid.NewGuid();
    await AssertPermissionDeniedAsync(async () =>
    {
        await communication.RegisterLeasedWorldAsync(leased, "127.0.0.1", 16402, 2, "leased", token);
    }, "Login certificate cannot register leased World");
    await AssertPermissionDeniedAsync(async () =>
    {
        await communication.PulseWorldServerAsync(leased, token);
    }, "Login certificate cannot renew leased World");
    AssertEqual(NosGm.Communication.Client.CommunicationTransportResultCode.Success,
        (await world.RegisterLeasedWorldAsync(leased, "127.0.0.1", 16402, 2, "leased", token)).Result,
        "Live leased World registration");
    try
    {
        AssertEqual(NosGm.Communication.Client.CommunicationTransportResultCode.Unauthorized,
            await wrongOwner.PulseWorldServerAsync(leased, token), "Different World cannot renew leased World");
        AssertEqual(NosGm.Communication.Client.CommunicationTransportResultCode.Success,
            await world.PulseWorldServerAsync(leased, token), "Live leased World heartbeat");
    }
    finally
    {
        AssertEqual(NosGm.Communication.Client.CommunicationTransportResultCode.Success,
            await world.UnregisterWorldServerAsync(leased, token), "Live leased World stopped");
    }
    var worldId = Guid.NewGuid();
    const long account = 9100471;
    const int session = 61993;
    var peer = System.Net.IPAddress.Loopback;
    var firstLease = Guid.NewGuid();
    var secondLease = Guid.NewGuid();
    var nextLease = Guid.NewGuid();
    var attemptedLeases = new[] { firstLease, secondLease, nextLease };

    async Task IssueAsync()
    {
        AssertEqual(AuthenticationTransportResultCode.Success,
            await login.IssueWorldPermitAsync(account, session, peer.ToString(), token), "Atomic test issues permit");
    }

    try
    {
        await IssueAsync();
        AssertEqual(NosGm.Communication.Client.CommunicationTransportResultCode.NotFound,
            await admission.AdmitAsync(worldId, account, session, peer, firstLease, token),
            "Unregistered World/account cannot consume permit");
        AssertEqual(NosGm.Communication.Client.CommunicationTransportResultCode.Success,
            (await world.RegisterWorldServerAsync(worldId, peer.ToString(), 16401, 1, "foundation20", token)).Result,
            "World identity registers an isolated channel");
        AssertEqual(NosGm.Communication.Client.CommunicationTransportResultCode.NotFound,
            await admission.AdmitAsync(worldId, account, session, peer, firstLease, token),
            "Registered World without account still cannot consume permit");
        AssertEqual(NosGm.Communication.Client.CommunicationTransportResultCode.Success,
            await communication.RegisterAccountLoginAsync(account, session, peer.ToString(), token),
            "Login registers exact account before atomic admission");

        await AssertPermissionDeniedAsync(async () =>
        {
            await communication.AdmitWorldAccountAsync(worldId, account, session, peer.ToString(), firstLease, token);
        }, "Login certificate cannot invoke atomic World admission");
        AssertEqual(NosGm.Communication.Client.CommunicationTransportResultCode.InvalidRequest,
            await world.AdmitWorldAccountAsync(worldId, account, session, peer.ToString(), Guid.Empty, token),
            "Authority rejects empty admission identifier");
        AssertEqual(NosGm.Communication.Client.CommunicationTransportResultCode.Unauthorized,
            await other.AdmitAsync(worldId, account, session, peer, firstLease, token),
            "Different World instance cannot acquire registered World lease");
        AssertEqual(NosGm.Communication.Client.CommunicationTransportResultCode.NotFound,
            await admission.AdmitAsync(worldId, account, session + 1, peer, firstLease, token),
            "Mismatched session cannot consume permit");
        AssertEqual(NosGm.Communication.Client.CommunicationTransportResultCode.Unauthorized,
            await admission.AdmitAsync(worldId, account, session, System.Net.IPAddress.Parse("127.0.0.2"), firstLease, token),
            "Registered peer mismatch cannot consume permit");

        var outcomes = await Task.WhenAll(
            admission.AdmitAsync(worldId, account, session, peer, firstLease, token),
            admission.AdmitAsync(worldId, account, session, peer, secondLease, token));
        var success = NosGm.Communication.Client.CommunicationTransportResultCode.Success;
        var conflict = NosGm.Communication.Client.CommunicationTransportResultCode.Conflict;
        AssertEqual(1, outcomes.Count(result => result == success), "Exactly one concurrent atomic account binding");
        AssertEqual(1, outcomes.Count(result => result == conflict), "Losing concurrent binding fails closed");
        Guid winner = outcomes[0] == success ? firstLease : secondLease;
        Guid loser = winner == firstLease ? secondLease : firstLease;
        AssertEqual(true, (await world.IsAccountConnectedAsync(account, token)).Value,
            "Authority reports the bound account connected");
        AssertEqual(conflict, await world.ConnectAccountAsync(worldId, account, session, token),
            "Legacy connect cannot adopt a modern bound account");
        AssertEqual(conflict, await world.DisconnectAccountAsync(account, session, true, token),
            "Legacy release cannot clear a modern admission");
        AssertEqual(conflict, await world.ConnectCharacterAsync(worldId, account, session, 9100472, token),
            "Legacy character selection cannot bypass modern lease");
        AssertEqual(conflict, await admission.ReleaseAsync(worldId, account, session, loser, true, token),
            "Losing lease cannot release the winner");
        AssertEqual(NosGm.Communication.Client.CommunicationTransportResultCode.Unauthorized,
            await other.ReleaseAsync(worldId, account, session, winner, true, token),
            "Different World instance cannot release the winner");
        AssertEqual(NosGm.Communication.Client.CommunicationTransportResultCode.Unauthorized,
            await wrongOwner.UnregisterWorldServerAsync(worldId, token),
            "Different World instance cannot unregister a World with active modern lease");

        AssertEqual(conflict, await world.PulseAccountAsync(account, session, token),
            "Legacy heartbeat cannot renew modern admission");
        await AssertPermissionDeniedAsync(async () =>
        {
            await communication.PulseWorldAdmissionAsync(worldId, account, session, winner, token);
        }, "Login certificate cannot pulse World admission");
        await AssertPermissionDeniedAsync(async () =>
        {
            await communication.BindWorldAdmissionCharacterAsync(worldId, account, session, winner, 9100472, token);
        }, "Login certificate cannot bind World character");
        await AssertPermissionDeniedAsync(async () =>
        {
            await communication.BeginWorldTransferAsync(worldId, account, session, winner, Guid.NewGuid(), token);
        }, "Login certificate cannot surrender a World lease");
        AssertEqual(NosGm.Communication.Client.CommunicationTransportResultCode.InvalidRequest,
            await world.PulseWorldAdmissionAsync(worldId, account, session, Guid.Empty, token),
            "Authority rejects empty heartbeat lease");
        AssertEqual(NosGm.Communication.Client.CommunicationTransportResultCode.InvalidRequest,
            await world.BindWorldAdmissionCharacterAsync(worldId, account, session, winner, 0, token),
            "Authority rejects invalid character");
        AssertEqual(NosGm.Communication.Client.CommunicationTransportResultCode.Unauthorized,
            await other.PulseAsync(worldId, account, session, winner, token),
            "Different World instance cannot renew lease");
        AssertEqual(NosGm.Communication.Client.CommunicationTransportResultCode.Unauthorized,
            await other.BindCharacterAsync(worldId, account, session, winner, 9100472, token),
            "Different World instance cannot bind character");
        AssertEqual(conflict, await admission.PulseAsync(worldId, account, session, loser, token),
            "Losing lease cannot renew winner");
        AssertEqual(conflict, await admission.BindCharacterAsync(worldId, account, session, loser, 9100472, token),
            "Losing lease cannot bind character");
        AssertEqual(success, await admission.PulseAsync(worldId, account, session, winner, token), "Exact lease heartbeat");
        var selections = await Task.WhenAll(
            admission.BindCharacterAsync(worldId, account, session, winner, 9100472, token),
            admission.BindCharacterAsync(worldId, account, session, winner, 9100473, token));
        AssertEqual(1, selections.Count(result => result == success), "Exactly one concurrent character reservation");
        AssertEqual(1, selections.Count(result => result == conflict), "Competing character reservation rejected");
        long selected = selections[0] == success ? 9100472 : 9100473;
        AssertEqual(success, await admission.BindCharacterAsync(worldId, account, session, winner, selected, token),
            "Exact character bind is idempotent");

        await IssueAsync();
        AssertEqual(conflict, await admission.AdmitAsync(worldId, account, session, peer, nextLease, token),
            "A new permit cannot replace an active lease");
        AssertEqual(success, await admission.ReleaseAsync(worldId, account, session, winner, true, token),
            "Exact lease release preserves login registration");
        AssertEqual(success, await admission.AdmitAsync(worldId, account, session, peer, nextLease, token),
            "Rejected occupied attempt did not consume the next permit");
        AssertEqual(conflict, await admission.ReleaseAsync(worldId, account, session, winner, false, token),
            "Stale release cannot clear replacement lease");
        AssertEqual(true, (await world.IsAccountConnectedAsync(account, token)).Value,
            "Replacement lease survives stale teardown");
        AssertEqual(conflict, await admission.PulseAsync(worldId, account, session, winner, token),
            "Old heartbeat cannot renew replacement lease");
        AssertEqual(conflict, await admission.BindCharacterAsync(worldId, account, session, winner, selected, token),
            "Old character bind cannot affect replacement lease");
        AssertEqual(success, await admission.BindCharacterAsync(worldId, account, session, nextLease, selected, token),
            "Replacement lease can reserve character after exact release");
        AssertEqual(success, await admission.PulseAsync(worldId, account, session, nextLease, token),
            "Replacement lease has its own heartbeat");
        AssertEqual(success, await admission.ReleaseAsync(worldId, account, session, nextLease, false, token),
            "Exact final release deletes login registration");
        AssertEqual(NosGm.Communication.Client.CommunicationTransportResultCode.NotFound,
            await admission.PulseAsync(worldId, account, session, nextLease, token),
            "Deleted lease cannot be renewed");
        Console.WriteLine("[PASS] Foundation 21.0 live lease-aware renewal and exclusive character reservation.");
        AssertEqual(false, (await communication.IsAccountSessionRegisteredAsync(account, session, token)).Value,
            "Released account registration is absent");
        Console.WriteLine("[PASS] Foundation 20.0 live atomic World permit and account binding, owner scope, concurrent claims and exact lease release.");
    }
    finally
    {
        // Use exact attempted lease ids; never clean up an unrelated newer lease.
        foreach (Guid lease in attemptedLeases)
            await admission.ReleaseAsync(worldId, account, session, lease, false, token);
        await communication.DisconnectAccountAsync(account, session, false, token);
        await login.RevokeWorldPermitAsync(account, session, token);
        await world.UnregisterWorldServerAsync(worldId, token);
    }
}

AssertEqual(
    AuthenticationTransportMode.Scs,
    AuthenticationTransportModeParser.ParseOrDefault(null),
    "SCS remains the default authentication transport");
AssertEqual(
    AuthenticationTransportMode.Grpc,
    AuthenticationTransportModeParser.ParseOrDefault("grpc"),
    "gRPC requires an explicit transport selection");
AssertThrows<InvalidOperationException>(
    () => AuthenticationTransportModeParser.ParseOrDefault("automatic"),
    "Unknown transport values fail closed");
AssertEqual(
    "NOSGM_AUTH_TRANSPORT",
    AuthenticationTransportModeParser.EnvironmentVariableName,
    "All authentication callers share one explicit transport selector");

string absoluteClientCertificate =
    Path.GetFullPath("authentication-client-self-test.pfx");
var clientValues = new Dictionary<string, string>
{
    [AuthenticationGrpcClientOptions.CertificatePathVariable] =
        absoluteClientCertificate,
    [AuthenticationGrpcClientOptions.CallerInstanceIdVariable] =
        "login-self-test-1"
};
AuthenticationGrpcClientOptions clientOptions =
    AuthenticationGrpcClientOptions.Load(
        ClusterNodeRole.Login,
        name => clientValues.TryGetValue(name, out string value)
            ? value
            : null);
AssertEqual(
    new Uri(AuthenticationGrpcClientOptions.DefaultAddress),
    clientOptions.Address,
    "The gRPC caller defaults to the loopback HTTPS origin");
AssertEqual(
    ClusterNodeRole.Login,
    clientOptions.CallerRole,
    "The caller role is fixed by process code");
AssertEqual(
    ClusterProtocolLimits.DefaultDeadlineMilliseconds,
    clientOptions.DeadlineMilliseconds,
    "Every gRPC caller gets a bounded default deadline");
AssertEqual(
    AuthenticationGrpcWireMode.Http2,
    clientOptions.WireMode,
    "Native HTTP/2 remains the default gRPC wire mode");

var grpcWebClientValues =
    new Dictionary<string, string>(clientValues)
    {
        [AuthenticationGrpcClientOptions.WireModeVariable] = "GRPCWEB"
    };
AssertEqual(
    AuthenticationGrpcWireMode.GrpcWeb,
    AuthenticationGrpcClientOptions.Load(
        ClusterNodeRole.Login,
        name => grpcWebClientValues.TryGetValue(name, out string value)
            ? value
            : null).WireMode,
    "gRPC-Web requires an explicit wire-mode selection");
grpcWebClientValues[AuthenticationGrpcClientOptions.WireModeVariable] =
    "automatic";
AssertThrows<InvalidOperationException>(
    () => AuthenticationGrpcClientOptions.Load(
        ClusterNodeRole.Login,
        name => grpcWebClientValues.TryGetValue(name, out string value)
            ? value
            : null),
    "Unknown gRPC wire modes fail closed");

var remoteClientValues =
    new Dictionary<string, string>(clientValues)
    {
        [AuthenticationGrpcClientOptions.AddressVariable] =
            "https://authentication.example.invalid:7443"
    };
AssertThrows<InvalidOperationException>(
    () => AuthenticationGrpcClientOptions.Load(
        ClusterNodeRole.Login,
        name => remoteClientValues.TryGetValue(name, out string value)
            ? value
            : null),
    "Authentication gRPC callers cannot leave loopback");
AssertThrows<InvalidOperationException>(
    () => AuthenticationGrpcClientOptions.Load(
        ClusterNodeRole.Master,
        name => clientValues.TryGetValue(name, out string value)
            ? value
            : null),
    "A Master certificate cannot impersonate an allowed caller role");

var scs = new RecordingTransport();
var grpc = new RecordingTransport();
var scsRouter = new AuthenticationTransportRouter(
    AuthenticationTransportMode.Scs,
    scs,
    grpc);
await scsRouter.RevokeWorldPermitAsync(7, 11, CancellationToken.None);
AssertEqual(1, scs.Calls, "SCS selection dispatches only to SCS");
AssertEqual(0, grpc.Calls, "SCS selection never mirrors to gRPC");

var failingGrpc = new RecordingTransport
{
    Failure = new InvalidOperationException("selected transport failed")
};
var backupScs = new RecordingTransport();
var grpcRouter = new AuthenticationTransportRouter(
    AuthenticationTransportMode.Grpc,
    backupScs,
    failingGrpc);
try
{
    await grpcRouter.RevokeWorldPermitAsync(
        7,
        11,
        CancellationToken.None);
    throw new InvalidOperationException(
        "Selected transport failure was unexpectedly swallowed.");
}
catch (InvalidOperationException exception)
    when (exception.Message == "selected transport failed")
{
    Console.WriteLine(
        "[PASS] gRPC failure is not retried through the stateful SCS path");
}

AssertEqual(
    0,
    backupScs.Calls,
    "No automatic SCS fallback occurs after gRPC dispatch");
AssertThrows<InvalidOperationException>(
    () => new AuthenticationTransportRouter(
        AuthenticationTransportMode.Grpc,
        new RecordingTransport(),
        null),
    "Missing selected transport fails before dispatch");

string authBridgeFingerprint = new('A', 64);
string loginFingerprint = new('B', 64);
string worldFingerprint = new('C', 64);
var configurationValues = new Dictionary<string, string>
{
    [AuthenticationServerOptions.CertificatePathVariable] =
        Path.GetFullPath("authentication-self-test.pfx"),
    [AuthenticationServerOptions.AuthBridgeFingerprintsVariable] =
        authBridgeFingerprint,
    [AuthenticationServerOptions.LoginFingerprintsVariable] =
        loginFingerprint,
    [AuthenticationServerOptions.WorldFingerprintsVariable] =
        worldFingerprint
};
AuthenticationServerOptions options =
    AuthenticationServerOptions.Load(
        new ConfigurationBuilder()
            .AddInMemoryCollection(configurationValues)
            .Build());
AssertEqual(
    AuthenticationServerOptions.DefaultPort,
    options.Port,
    "Authentication runtime uses the bounded default loopback port");
var certificateRoles = new ClientCertificateRoleMap(options);
AssertEqual(
    true,
    certificateRoles.TryResolveFingerprint(
        authBridgeFingerprint,
        out WireNodeRole authBridgeRole),
    "Configured AuthBridge certificate is recognized");
AssertEqual(
    WireNodeRole.AuthBridge,
    authBridgeRole,
    "AuthBridge certificate receives only its intended role");
AssertEqual(
    false,
    certificateRoles.TryResolveFingerprint(
        new string('D', 64),
        out _),
    "Unknown certificate fingerprints fail closed");

var reusedCertificateValues =
    new Dictionary<string, string>(configurationValues)
    {
        [AuthenticationServerOptions.WorldFingerprintsVariable] =
            loginFingerprint
    };
AssertThrows<InvalidOperationException>(
    () => AuthenticationServerOptions.Load(
        new ConfigurationBuilder()
            .AddInMemoryCollection(reusedCertificateValues)
            .Build()),
    "A client certificate cannot be reused across service roles");

var time = new MutableTimeProvider(
    new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));
var state = new GameforgeAuthenticationState(time);
const string authorizationCode =
    "11111111-2222-3333-4444-555555555555";
Guid installationId =
    Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

AssertEqual(
    AuthenticationTransportResultCode.Success,
    state.TryIssueTicket(
        "runtime-test",
        authorizationCode,
        installationId,
        5,
        TimeSpan.FromMinutes(2)),
    "A valid Gameforge ticket is issued");
AssertEqual(
    AuthenticationTransportResultCode.Conflict,
    state.TryIssueTicket(
        "runtime-test",
        authorizationCode,
        installationId,
        5,
        TimeSpan.FromMinutes(2)),
    "Duplicate ticket issue is rejected");

AuthenticationTicketConsumptionResult first =
    state.TryConsumeTicket(
        authorizationCode,
        installationId,
        5,
        50219);
AuthenticationTicketConsumptionResult second =
    state.TryConsumeTicket(
        authorizationCode,
        installationId,
        5,
        99999);
AuthenticationTicketConsumptionResult third =
    state.TryConsumeTicket(
        authorizationCode,
        installationId,
        5,
        77777);
AuthenticationTicketConsumptionResult fourth =
    state.TryConsumeTicket(
        authorizationCode,
        installationId,
        5,
        60000);
AssertEqual(
    AuthenticationTransportResultCode.Success,
    first.Result,
    "First ticket consumption succeeds");
AssertEqual(1, first.ConsumptionNumber, "First consumption is numbered");
AssertEqual(
    first.SessionId,
    second.SessionId,
    "Second consumption preserves the first stable SessionID");
AssertEqual(
    first.SessionId,
    third.SessionId,
    "Third consumption preserves the first stable SessionID");
AssertEqual(
    AuthenticationTransportResultCode.Success,
    fourth.Result,
    "Fourth consumption remains valid inside the active-session lease");
AssertEqual(
    first.SessionId,
    fourth.SessionId,
    "Fourth consumption preserves the first stable SessionID");
AssertEqual(
    4,
    fourth.ConsumptionNumber,
    "Fourth consumption advances the session entry counter");

time.Advance(TimeSpan.FromHours(23));
AuthenticationTicketConsumptionResult fifth =
    state.TryConsumeTicket(
        authorizationCode,
        installationId,
        5,
        61000);
AssertEqual(
    AuthenticationTransportResultCode.Success,
    fifth.Result,
    "Active-session ticket remains valid before its bounded lease expires");
AssertEqual(
    first.SessionId,
    fifth.SessionId,
    "Late active-session consumption preserves the stable SessionID");
AssertEqual(5, fifth.ConsumptionNumber, "Late consumption is numbered");

time.Advance(TimeSpan.FromHours(2));
AssertEqual(
    AuthenticationTransportResultCode.NotFoundOrExpired,
    state.TryConsumeTicket(
        authorizationCode,
        installationId,
        5,
        62000).Result,
    "Active-session ticket expires after its bounded lease");

const string mismatchedAuthorizationCode =
    "22222222-3333-4444-5555-666666666666";
state.TryIssueTicket(
    "mismatch-test",
    mismatchedAuthorizationCode,
    installationId,
    2,
    TimeSpan.FromMinutes(2));
AssertEqual(
    AuthenticationTransportResultCode.NotFoundOrExpired,
    state.TryConsumeTicket(
        mismatchedAuthorizationCode,
        Guid.Parse("bbbbbbbb-cccc-dddd-eeee-ffffffffffff"),
        2,
        50220).Result,
    "Installation mismatch removes the bound ticket");
AssertEqual(
    AuthenticationTransportResultCode.NotFoundOrExpired,
    state.TryConsumeTicket(
        mismatchedAuthorizationCode,
        installationId,
        2,
        50220).Result,
    "Removed mismatched ticket cannot be retried");

AssertEqual(
    AuthenticationTransportResultCode.Success,
    state.TryIssuePermit(
        42,
        50219,
        "127.0.0.1",
        TimeSpan.FromMinutes(2)),
    "Login issues one World permit");
AssertEqual(
    AuthenticationTransportResultCode.NotFoundOrExpired,
    state.TryConsumePermit(42, 50219, "127.0.0.2"),
    "IP mismatch fails the one-use World permit");
AssertEqual(
    AuthenticationTransportResultCode.NotFoundOrExpired,
    state.TryConsumePermit(42, 50219, "127.0.0.1"),
    "Failed IP binding cannot replay the consumed permit");

state.TryIssuePermit(
    43,
    50220,
    string.Empty,
    TimeSpan.FromMinutes(2));
AssertEqual(
    AuthenticationTransportResultCode.Success,
    state.TryConsumePermit(43, 50220, "203.0.113.10"),
    "An intentionally unbound World permit remains compatible");
AssertEqual(
    AuthenticationTransportResultCode.NotFoundOrExpired,
    state.TryConsumePermit(43, 50220, "203.0.113.10"),
    "World permits are consumed exactly once");
AssertEqual(
    AuthenticationTransportResultCode.Success,
    state.TryIssuePermit(
        43,
        50220,
        string.Empty,
        TimeSpan.FromMinutes(2)),
    "Login can issue a fresh permit for character reselection");
AssertEqual(
    AuthenticationTransportResultCode.Success,
    state.TryConsumePermit(43, 50220, "203.0.113.10"),
    "World consumes the fresh character-reselection permit");
AssertEqual(
    AuthenticationTransportResultCode.NotFoundOrExpired,
    state.TryConsumePermit(43, 50220, "203.0.113.10"),
    "The character-reselection permit also remains one-use");

const string expiringAuthorizationCode =
    "33333333-4444-5555-6666-777777777777";
state.TryIssueTicket(
    "expiry-test",
    expiringAuthorizationCode,
    installationId,
    0,
    TimeSpan.FromSeconds(15));
time.Advance(TimeSpan.FromSeconds(16));
AssertEqual(
    AuthenticationTransportResultCode.NotFoundOrExpired,
    state.TryConsumeTicket(
        expiringAuthorizationCode,
        installationId,
        0,
        50221).Result,
    "Expired unused tickets fail closed");

var replayGuard = new AuthenticationRequestReplayGuard();
long now = time.GetUtcNow().ToUnixTimeMilliseconds();
string requestId = Guid.NewGuid().ToString("D");
AssertEqual(
    true,
    replayGuard.TryAccept(
        requestId,
        now + ClusterProtocolLimits.DefaultDeadlineMilliseconds,
        now),
    "First bounded request ID is accepted");
AssertEqual(
    false,
    replayGuard.TryAccept(
        requestId,
        now + ClusterProtocolLimits.DefaultDeadlineMilliseconds,
        now),
    "Duplicate request ID is rejected");

if (args.Contains("--live", StringComparer.Ordinal))
{
    await MasterCertificateRoleSelfTest.RunLiveAsync();
    await CommunicationCallbackLiveSubscriberSelfTest.RunLiveAsync();
    await RunLiveGrpcAcceptanceAsync();
}

Console.WriteLine(
    "Authentication runtime self-test completed successfully.");

internal sealed class MutableTimeProvider : TimeProvider
{
    private DateTimeOffset _utcNow;

    public MutableTimeProvider(DateTimeOffset utcNow)
    {
        _utcNow = utcNow;
    }

    public override DateTimeOffset GetUtcNow()
    {
        return _utcNow;
    }

    public void Advance(TimeSpan duration)
    {
        _utcNow = _utcNow.Add(duration);
    }
}

internal sealed class RecordingTransport
    : IGameforgeAuthenticationTransport
{
    public int Calls { get; private set; }

    public Exception Failure { get; init; }

    public Task<AuthenticationTransportResultCode> IssueAuthTicketAsync(
        string accountName,
        string authorizationCode,
        string installationId,
        uint countryId,
        CancellationToken cancellationToken)
    {
        RecordCall();
        return Task.FromResult(AuthenticationTransportResultCode.Success);
    }

    public Task<AuthenticationTicketConsumptionResult>
        ConsumeAuthTicketAsync(
            string authorizationCode,
            string installationId,
            uint countryId,
            int proposedSessionId,
            CancellationToken cancellationToken)
    {
        RecordCall();
        return Task.FromResult(
            new AuthenticationTicketConsumptionResult
            {
                Result = AuthenticationTransportResultCode.Success
            });
    }

    public Task<AuthenticationTransportResultCode> IssueWorldPermitAsync(
        long accountId,
        int sessionId,
        string ipAddress,
        CancellationToken cancellationToken)
    {
        RecordCall();
        return Task.FromResult(AuthenticationTransportResultCode.Success);
    }

    public Task<AuthenticationTransportResultCode> ConsumeWorldPermitAsync(
        long accountId,
        int sessionId,
        string ipAddress,
        CancellationToken cancellationToken)
    {
        RecordCall();
        return Task.FromResult(AuthenticationTransportResultCode.Success);
    }

    public Task<AuthenticationTransportResultCode> RevokeWorldPermitAsync(
        long accountId,
        int sessionId,
        CancellationToken cancellationToken)
    {
        RecordCall();
        return Task.FromResult(AuthenticationTransportResultCode.Success);
    }

    private void RecordCall()
    {
        Calls++;
        if (Failure != null)
        {
            throw Failure;
        }
    }
}
