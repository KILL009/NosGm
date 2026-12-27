using System.Net;
using Microsoft.Data.SqlClient;
using NosGm.DAL;
using NosGm.DAL.EF;
using NosGm.Cluster.Contracts.V1;
using NosGm.Core.Networking.Modern;
using NosGm.Master.Library.Client;
using NosGM.PacketInspector;

// The isolated Login child gets only its own role certificate. The
// account and character lookup is confined to the private World database.
internal static class PrivateLoginHost
{
    internal static async Task<int> RunAsync(string run)
    {
        if (!OperatingSystem.IsWindows() || !Console.IsInputRedirected || !Console.IsOutputRedirected ||
            !Guid.TryParseExact(run, "N", out var id) || id == Guid.Empty ||
            Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k =>
                k.StartsWith("NOSGM_AUTH_GRPC_LIVE_", StringComparison.OrdinalIgnoreCase) &&
                !k.StartsWith("NOSGM_AUTH_GRPC_LIVE_LOGIN_", StringComparison.OrdinalIgnoreCase))) return 2;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));
            // Only the disposable instance created by start-local-world for this run.
            // No connection string, account names or IDs are accepted over the pipe.
            var sql = new SqlConnectionStringBuilder(
                $@"Data Source=(localdb)\NosGM401_{id:N};Initial Catalog=NosGM401_{id:N};" +
                "Integrated Security=True;Pooling=False;Connect Timeout=10;Encrypt=True;TrustServerCertificate=True");
            using var scope = new RuntimePersistenceScope(() => new NosGmContext(new SqlConnection(sql.ConnectionString)));
            async ValueTask<LoginAccount> Lookup(string name, CancellationToken token)
            {
                if (!name.StartsWith("Lab" + run[..8], StringComparison.Ordinal)) return null;
                var result = await scope.WorldEntryIdentity.ResolveLoginAsync(name, maintenance: false, token);
                return result.Status == WorldEntryIdentityStatus.Success
                    ? new LoginAccount(result.AccountId, result.Name, result.ActiveCharacters, true)
                    : null;
            }
            var options = LocalIdentity.For(ClusterNodeRole.Login, "local411-login");
            using var login = new ModernGameforgeLogin(options, new Version(0, 9, 3, 3256), Lookup);
            var window = TimeSpan.FromSeconds(20);
            await using var report = PacketReport.Start(InspectorHost.Login);
            await using var server = new ModernTcpServer(new IPEndPoint(IPAddress.Loopback, 0),
                false, 8, 2, 8192, window, _ => new ModernLoginSession(window, login.HandleAsync), report?.Trace);
            Console.WriteLine($"LOGIN {server.LocalEndPoint.Port}");
            Console.Out.Flush();
            if (await Console.In.ReadLineAsync(deadline.Token) != "stop") return 2;
            await server.StopAsync();
            return server.ActiveConnections == 0 ? 0 : 1;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Private Login failed ({error.GetType().Name}).");
            return 1;
        }
    }
}
