using NosGm.Authentication.Client;
using NosGm.Cluster.Contracts.V1;

internal static class LocalIdentity
{
    internal const string GenerationVariable = "NOSGM_LAB_AUTHORITY_GENERATION";

    internal static AuthenticationGrpcClientOptions For(ClusterNodeRole role, string instance = null)
    {
        string prefix = "NOSGM_AUTH_GRPC_LIVE_" + role.ToString().ToUpperInvariant();
        string address = Environment.GetEnvironmentVariable(AuthenticationGrpcClientOptions.AddressVariable);
        string trust = Environment.GetEnvironmentVariable(AuthenticationGrpcClientOptions.TrustedRootCertificatePathVariable);
        string wire = Environment.GetEnvironmentVariable(AuthenticationGrpcClientOptions.WireModeVariable);
        if (!(Uri.TryCreate(address, UriKind.Absolute, out var endpoint) &&
            endpoint.Scheme == Uri.UriSchemeHttps && endpoint.Host == "127.0.0.1" &&
            string.IsNullOrEmpty(endpoint.UserInfo) && endpoint.AbsolutePath == "/" &&
            string.IsNullOrEmpty(endpoint.Query) && string.IsNullOrEmpty(endpoint.Fragment) &&
            !string.IsNullOrWhiteSpace(trust) && (wire == "GRPCWEB" || wire == "HTTP2")))
            throw new InvalidOperationException("Loopback HTTPS and private root required.");
        var options = AuthenticationGrpcClientOptions.Load(role, variable => variable switch
        {
            AuthenticationGrpcClientOptions.AddressVariable => address,
            AuthenticationGrpcClientOptions.TrustedRootCertificatePathVariable => trust,
            AuthenticationGrpcClientOptions.CertificatePathVariable => Environment.GetEnvironmentVariable(prefix + "_CERT_PATH"),
            AuthenticationGrpcClientOptions.CertificatePasswordVariable => Environment.GetEnvironmentVariable(prefix + "_CERT_PASSWORD"),
            AuthenticationGrpcClientOptions.CallerInstanceIdVariable => instance ?? ("local401-" + role.ToString().ToLowerInvariant()),
            AuthenticationGrpcClientOptions.DeadlineVariable => "10000",
            AuthenticationGrpcClientOptions.WireModeVariable => wire,
            _ => null
        });
        string generation = Environment.GetEnvironmentVariable(GenerationVariable);
        return generation == null ? options : options.WithAuthorityGeneration(Guid.ParseExact(generation, "D"));
    }
}
