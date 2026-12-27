using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using NosGm.Authentication.Server;
using NosGm.Authentication.Server.Security;
using NosGm.Authentication.Server.Services;
using NosGm.Authentication.Server.State;
using NosGm.Cluster.Contracts.V1;
using WireV1 = global::NosGm.Cluster.Wire.V1;

// Isolated, single-machine pilot. Keep the named kernel object alive until
// this host exits. A different port must not bypass ownership of the same run.
string scopeText = Environment.GetEnvironmentVariable("NOSGM_LAB_AUTHORITY_SCOPE");
bool recovery = scopeText != null;
using var singleton = AcquireRecoveryScope(scopeText);
if (recovery && singleton == null)
{
    Console.Error.WriteLine("Recovery scope is already active.");
    Environment.ExitCode = 4;
    return;
}

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
AuthenticationServerOptions options =
    AuthenticationServerOptions.Load(builder.Configuration);
CommunicationRuntimeOptions communicationOptions =
    CommunicationRuntimeOptions.Load(builder.Configuration);
ConfigurationRuntimeControlOptions configurationRuntimeControlOptions =
    ConfigurationRuntimeControlOptions.Load(builder.Configuration);
if (!options.AllowedFingerprints.TryGetValue(
        WireV1.ClusterNodeRole.Master,
        out IReadOnlyCollection<string> masterFingerprints) ||
    masterFingerprints.Count == 0)
{
    throw new InvalidOperationException(
        "Authoritative Configuration requires at least one Master mTLS certificate fingerprint for cold-boot seeding.");
}
var roleMap = new ClientCertificateRoleMap(options);
var serverCertificate = options.LoadServerCertificate();
var trustedRootCertificate = options.LoadTrustedRootCertificate();

builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.Limits.Http2.MaxStreamsPerConnection =
        ClusterProtocolLimits.MaxConcurrentCallsPerConnection;
    kestrel.Listen(
        IPAddress.Loopback,
        options.Port,
        listen =>
        {
            listen.Protocols = HttpProtocols.Http1AndHttp2;
            listen.UseHttps(https =>
            {
                https.ServerCertificate = serverCertificate;
                https.ClientCertificateMode =
                    ClientCertificateMode.RequireCertificate;
                https.ClientCertificateValidation =
                    (certificate, chain, errors) =>
                        ValidateClientCertificate(
                            certificate,
                            errors,
                            trustedRootCertificate) &&
                        roleMap.IsKnownCertificate(certificate);
            });
        });
});

builder.Services.AddSingleton(options);
builder.Services.AddSingleton(communicationOptions);
builder.Services.AddSingleton(configurationRuntimeControlOptions);
builder.Services.AddSingleton(roleMap);
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
builder.Services.AddSingleton<CommunicationCallbackRuntimeIdentity>(sp =>
    new CommunicationCallbackRuntimeIdentity(sp.GetRequiredService<TimeProvider>(), recovery));
builder.Services.AddSingleton<GameforgeAuthenticationState>();
builder.Services.AddSingleton<ClusterCommunicationState>();
builder.Services.AddHostedService<WorldLeaseMonitor>();
builder.Services.AddSingleton<ConfigurationRuntimeController>();
builder.Services.AddSingleton<CommunicationCallbackHub>();
builder.Services.AddSingleton<CommunicationCallbackShadowWorldRegistry>();
builder.Services.AddSingleton<AuthenticationRequestReplayGuard>();
builder.Services.AddSingleton<AuthenticationDispatchGate>();
builder.Services.AddGrpc(grpc =>
{
    grpc.EnableDetailedErrors = false;
    grpc.MaxReceiveMessageSize =
        ClusterProtocolLimits.MaxInboundMessageBytes;
    grpc.MaxSendMessageSize =
        ClusterProtocolLimits.MaxOutboundMessageBytes;
});

WebApplication app = builder.Build();
app.UseGrpcWeb();
app.MapGrpcService<GameforgeAuthenticationService>().EnableGrpcWeb();
app.MapGrpcService<ClusterCommunicationService>().EnableGrpcWeb();
app.MapGrpcService<ClusterCommunicationCallbackService>().EnableGrpcWeb();
app.MapGrpcService<ClusterConfigurationService>().EnableGrpcWeb();
app.Lifetime.ApplicationStopped.Register(serverCertificate.Dispose);
if (trustedRootCertificate != null)
{
    app.Lifetime.ApplicationStopped.Register(
        trustedRootCertificate.Dispose);
}

CommunicationCallbackRuntimeIdentity callbackRuntimeIdentity =
    app.Services.GetRequiredService<CommunicationCallbackRuntimeIdentity>();
ConfigurationRuntimeStatus configurationRuntime =
    app.Services.GetRequiredService<ConfigurationRuntimeController>()
        .GetStatus();
app.Logger.LogInformation(
    "NosGM internal cluster runtime {InstanceId} callback generation {CallbackGenerationId} Configuration generation {ConfigurationGenerationId} control enabled {ConfigurationRuntimeControlEnabled} listening on loopback port {Port}; authentication, communication state, callbacks and authoritative Configuration gRPC services enabled.",
    options.InstanceId,
    callbackRuntimeIdentity.GenerationId,
    configurationRuntime.RuntimeGenerationId,
    configurationRuntime.ControlEnabled,
    options.Port);
if (recovery)
{
    // Advertise only after Kestrel has acquired the listener. The supervisor
    // reads this boot identity from the redirected output of its own child.
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        Console.WriteLine($"AUTHORITY_READY {callbackRuntimeIdentity.GenerationId:D}");
        Console.Out.Flush();
    });
}
app.Run();

static Mutex AcquireRecoveryScope(string value)
{
    if (value == null) return null;
    if (!OperatingSystem.IsWindows() || !Console.IsOutputRedirected ||
        !Guid.TryParseExact(value, "N", out var run) || run == Guid.Empty)
        throw new InvalidOperationException("Invalid isolated authority configuration.");
    var handle = new Mutex(false, $@"Global\NosGM403_{run:N}", out bool created);
    if (created) return handle;
    handle.Dispose();
    return null;
}

static bool ValidateClientCertificate(
    X509Certificate2 certificate,
    SslPolicyErrors errors,
    X509Certificate2 trustedRootCertificate)
{
    if (certificate == null)
    {
        return false;
    }
    if (trustedRootCertificate == null)
    {
        return errors == SslPolicyErrors.None;
    }
    if ((errors & ~SslPolicyErrors.RemoteCertificateChainErrors) !=
        SslPolicyErrors.None)
    {
        return false;
    }

    using var chain = new X509Chain();
    chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
    chain.ChainPolicy.CustomTrustStore.Add(trustedRootCertificate);
    chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
    chain.ChainPolicy.DisableCertificateDownloads = true;
    bool trusted = chain.Build(certificate);
    if (!trusted)
    {
        Console.Error.WriteLine(
            "[TLS] Client certificate chain rejected: " +
            string.Join(
                ",",
                chain.ChainStatus.Select(
                    status => status.Status.ToString())));
    }
    return trusted;
}
