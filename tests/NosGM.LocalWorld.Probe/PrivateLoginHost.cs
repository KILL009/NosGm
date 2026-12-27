using System.Net;
using NosGm.Cluster.Contracts.V1;
using NosGm.Core.Networking.Modern;
using NosGm.Master.Library.Client;
using NosGM.PacketInspector;

// The isolated Login child gets only its own role certificate. The three
// fixture identities come from the supervisor's World catalog, never the socket.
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
            var catalog = new Dictionary<string, LoginAccount>(StringComparer.Ordinal);
            for (int i = 0; i < 3; i++)
            {
                var row = await Console.In.ReadLineAsync(deadline.Token);
                if (row?.Split(' ') is not [var name, var value] ||
                    !name.StartsWith("Lab" + run[..8], StringComparison.Ordinal) ||
                    !long.TryParse(value, out var account) || account <= 0) return 2;
                // The third fixture is explicitly denied by the lab account policy.
                catalog.Add(name, new LoginAccount(account, name, 1, i != 2));
            }
            if (catalog.Values.Select(x => x.Id).Distinct().Count() != 3) return 2;
            var options = LocalIdentity.For(ClusterNodeRole.Login, "local410-login");
            using var login = new ModernGameforgeLogin(options, new Version(0, 9, 3, 3256),
                (name, _) => ValueTask.FromResult(catalog.GetValueOrDefault(name)));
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
