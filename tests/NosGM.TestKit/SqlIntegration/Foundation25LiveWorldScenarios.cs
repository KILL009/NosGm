#if NET11_0_OR_GREATER
using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NosGm.Authentication.Client;
using NosGm.Cluster.Contracts.Authentication.Runtime;
using NosGm.Cluster.Contracts.V1;
using NosGm.Communication.Client;
using NosGm.Core.Networking.Modern;
using NosGm.DAL;
using NosGm.Master.Library.Client;
using NosGm.World.Runtime;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;
using static SyntheticWorldFrames;

internal static partial class TradeSqlIntegration
{
    private static void RunFoundation25LiveWorldScenarios()
    {
        ReadIds();
        FinalState();
        RunFoundation25LiveWorldScenariosAsync().GetAwaiter().GetResult();
        VerifyFoundation22IdentityScenarios();
        VerifyFoundation26BootstrapScenarios();
        FinalState();
        Pass("Foundation 25 combined real loopback TCP, recovered SQL and mTLS World authority (" +
            Environment.GetEnvironmentVariable(AuthenticationGrpcClientOptions.WireModeVariable) + ")");
    }

    private static AuthenticationGrpcClientOptions Foundation25Client(ClusterNodeRole role)
    {
        string prefix = "NOSGM_AUTH_GRPC_LIVE_" + role.ToString().ToUpperInvariant();
        string address = Environment.GetEnvironmentVariable(AuthenticationGrpcClientOptions.AddressVariable);
        string trust = Environment.GetEnvironmentVariable(AuthenticationGrpcClientOptions.TrustedRootCertificatePathVariable);
        string wire = Environment.GetEnvironmentVariable(AuthenticationGrpcClientOptions.WireModeVariable);
        Check(Uri.TryCreate(address, UriKind.Absolute, out var endpoint) &&
            endpoint.Scheme == Uri.UriSchemeHttps && endpoint.Host == "127.0.0.1" &&
            string.IsNullOrEmpty(endpoint.UserInfo) && endpoint.AbsolutePath == "/" &&
            string.IsNullOrEmpty(endpoint.Query) && string.IsNullOrEmpty(endpoint.Fragment) &&
            !string.IsNullOrWhiteSpace(trust) && (wire == "GRPCWEB" || wire == "HTTP2"),
            "combined acceptance requires loopback HTTPS and explicit private-root wire mode");
        return AuthenticationGrpcClientOptions.Load(role, variable => variable switch
        {
            AuthenticationGrpcClientOptions.AddressVariable => address,
            AuthenticationGrpcClientOptions.TrustedRootCertificatePathVariable => trust,
            AuthenticationGrpcClientOptions.CertificatePathVariable => Environment.GetEnvironmentVariable(prefix + "_CERT_PATH"),
            AuthenticationGrpcClientOptions.CertificatePasswordVariable => Environment.GetEnvironmentVariable(prefix + "_CERT_PASSWORD"),
            AuthenticationGrpcClientOptions.CallerInstanceIdVariable => "foundation25-" + role.ToString().ToLowerInvariant(),
            AuthenticationGrpcClientOptions.DeadlineVariable => "10000",
            AuthenticationGrpcClientOptions.WireModeVariable => wire,
            _ => null
        });
    }

    private static async Task RunFoundation25LiveWorldScenariosAsync()
    {
        using var scope = new RuntimePersistenceScope(CreateSecondaryDefinitionContext);
        var owner = scope.WorldEntryIdentity.ResolveAccountByName(EntryOwner);
        var character = scope.WorldEntryIdentity.ResolveCharacterBySlot(owner.AccountId, 0);
        Check(owner.Status == WorldEntryIdentityStatus.Success && character.Status == WorldEntryIdentityStatus.Success,
            "recovered SQL identity fixture");
        var loginOptions = Foundation25Client(ClusterNodeRole.Login);
        var worldOptions = Foundation25Client(ClusterNodeRole.World);
        using var login = new GrpcGameforgeAuthenticationTransport(loginOptions);
        using var registration = new GrpcClusterCommunicationTransport(loginOptions);
        using var world = new GrpcClusterCommunicationTransport(worldOptions);
        using var authority = new ModernWorldPermitAdmission(worldOptions);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        const int session = 1; // Existing synthetic fixture, not a real client session.
        string peer = IPAddress.Loopback.ToString();
        long account = owner.AccountId;

        async Task CheckConnectedAsync(bool expected, string label)
        {
            var result = await world.IsAccountConnectedAsync(account, token);
            Equal(Result.Success, result.Result, label + " (RPC status)");
            Equal(expected, result.Value, label);
        }

        async Task CheckRegisteredAsync(bool expected, string label)
        {
            var result = await registration.IsAccountSessionRegisteredAsync(account, session, token);
            Equal(Result.Success, result.Result, label + " (RPC status)");
            Equal(expected, result.Value, label);
        }

        async Task RegisterLoginAsync()
        {
            Equal(Result.Success, await registration.RegisterAccountLoginAsync(account, session, peer, token),
                "isolated Login registers SQL-resolved account");
        }

        async Task ExerciseAsync(bool allowed)
        {
            var worldId = Guid.NewGuid();
            var presence = WorldMapPresence.For(scope);
            IngressPolicy policy = allowed ? new MapTestPolicy() : new IngressPolicy();
            var timing = new WorldAdmissionIngressOptions(2, TimeSpan.FromSeconds(30),
                TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(300)); // Authority default TTL.
            await using var server = new ModernTcpServer(new IPEndPoint(IPAddress.Loopback, 0), true,
                1, 8, 8192, TimeSpan.FromSeconds(30), connection =>
                    ModernWorldAdmissionSessions.Create(connection, worldId, scope, authority, policy, timing));
            try
            {
                Equal(Result.Success, (await world.RegisterWorldServerAsync(worldId, peer,
                    server.LocalEndPoint.Port, 1, "foundation25", token)).Result,
                    "real World role registers actual isolated listener");
                using var client = new TcpClient(AddressFamily.InterNetwork);
                await client.ConnectAsync(server.LocalEndPoint.Address, server.LocalEndPoint.Port, token);
                await client.GetStream().WriteAsync(ParameterFrame("65535 1")
                    .Concat(PacketFrame("0 fixture-entry-one", 1)).ToArray(), token);
                await policy.FirstEntry.Task.WaitAsync(token);
                await CheckConnectedAsync(false, "partial entry cannot bind account at the live authority");
                await client.GetStream().WriteAsync(PacketFrame("1 fixture-entry-two", 1)
                    .Concat(PacketFrame("2 fixture-select", 1)).ToArray(), token);

                if (allowed)
                {
                    Equal(account, await policy.Account.Task.WaitAsync(token), "live authority admits SQL identity");
                    Equal((account, character.CharacterId), await policy.Character.Task.WaitAsync(token),
                        "live authority reserves SQL-owned character");
                    AssertFoundation26Bootstrap(await policy.Bootstrap.Task.WaitAsync(token), account, character.CharacterId);
                    Equal(character.CharacterId, presence.Read(worldId, DefinitionKey).Occupants.Single().CharacterId,
                        "live TCP selection enters the correct World map");
                    await CheckConnectedAsync(true, "independent live authority reports account bound");
                    Equal(Result.Conflict, await world.ConnectCharacterAsync(worldId, account, session,
                        character.CharacterId, token), "legacy mutation cannot bypass active modern lease");
                    using var reader = new System.IO.StreamReader(client.GetStream());
                    Equal("Initial|", await reader.ReadLineAsync(token), "live map subscription");
                    var original = await policy.Bootstrap.Task.WaitAsync(token);
                    short destination = original.MapX == 0 ? (short)1 : (short)0;
                    await client.GetStream().WriteAsync(PacketFrame($"3 walk {destination} {original.MapY} 0 32767", 1), token);
                    Equal($"Move|{character.CharacterId}|{destination}|{original.MapY}", await reader.ReadLineAsync(token),
                        "live authority movement queued");
                    client.Close();
                    Equal(Result.Success, await policy.Closed.Task.WaitAsync(token),
                        "actual TCP EOF releases exact live lease");
                    await CheckRegisteredAsync(false, "exact live release deletes login registration");
                    var saved = await scope.WorldCharacterBootstrap.ReadAsync(account, original.Slot, character.CharacterId, token);
                    Check(saved.Status == WorldEntryIdentityStatus.Success && saved.Snapshot.MapX == destination &&
                        saved.Snapshot.MapY == original.MapY, "live exact authority confirms EOF checkpoint");
                    using (var db = CreateSecondaryDefinitionContext())
                    {
                        var row = db.Character.Single(c => c.CharacterId == character.CharacterId);
                        row.MapX = original.MapX;
                        row.MapY = original.MapY;
                        db.SaveChanges();
                    }
                }
                else
                {
                    Equal(Result.Conflict, await policy.Closed.Task.WaitAsync(token),
                        "live authority rejects release of never-acquired lease");
                    Check(!policy.Account.Task.IsCompleted && !policy.Character.Task.IsCompleted && !policy.Bootstrap.Task.IsCompleted,
                        "missing or spent permit never publishes account or character");
                    Equal(0, policy.SelectionFrames, "denied socket never dispatches selection");
                    await CheckRegisteredAsync(true, "failed admission preserves unbound login registration");
                }

                Equal(0, presence.Read(worldId, DefinitionKey).Occupants.Count,
                    "EOF or denied permit leaves map empty before close notification completes");
                await CheckConnectedAsync(false, "closed socket leaves no connected live account");
                await server.StopAsync().WaitAsync(token);
                Equal(0, server.ActiveConnections, "real listener drains all sockets");
                Equal(1, policy.CloseCount, "exactly one end-of-session notification");
            }
            finally
            {
                // Server drain precedes unregister, including assertion failures.
                await server.StopAsync();
                await world.UnregisterWorldServerAsync(worldId, CancellationToken.None);
            }
        }

        try
        {
            await RegisterLoginAsync();
            await ExerciseAsync(false); // No permit.
            Equal(AuthenticationTransportResultCode.Success,
                await login.IssueWorldPermitAsync(account, session, peer, token), "real Login issues one-use permit");
            await ExerciseAsync(true);
            await RegisterLoginAsync();
            await ExerciseAsync(false); // The previously spent permit cannot be replayed even after fresh registration.
        }
        finally
        {
            await login.RevokeWorldPermitAsync(account, session, CancellationToken.None);
            await registration.DisconnectAccountAsync(account, session, false, CancellationToken.None);
        }
    }
}
#endif
