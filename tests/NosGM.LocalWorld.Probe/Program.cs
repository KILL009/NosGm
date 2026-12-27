using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using NosGm.Authentication.Client;
using NosGm.Cluster.Contracts.Authentication.Runtime;
using NosGm.Cluster.Contracts.V1;
using NosGm.Communication.Client;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;
using Auth = NosGm.Cluster.Contracts.Authentication.Runtime.AuthenticationTransportResultCode;
using static SyntheticWorldFrames;

if (args is ["--isolated-login", var lab]) return await PrivateLoginHost.RunAsync(lab);
if (args.Length != 4 || !Guid.TryParseExact(args[0], "N", out Guid run) || run == Guid.Empty ||
    !int.TryParse(args[1], out int limit) || limit is < 2 or > 252 ||
    args[2] is not ("check" or "login" or "transfer" or "handoff" or "authority" or "hold" or "load") || args[3] != "--private") return 2;

if (args[2] == "login" && limit != 3) return 2;
bool handoff = args[2] == "handoff";
bool restart = args[2] == "authority";
bool wave = restart && (limit is 10 or 50 or 252);
if (((handoff || restart) && !wave && limit != 6) || (!wave && limit > 250)) return 2;
if (restart && (!Console.IsInputRedirected || !Console.IsOutputRedirected ||
    !Guid.TryParseExact(Environment.GetEnvironmentVariable(LocalIdentity.GenerationVariable), "D", out _))) return 2;
bool load = args[2] == "load";
bool soak = load && Environment.GetEnvironmentVariable("NOSGM_LOAD_SECONDS") == "1800";
if (soak && (limit != 84 || Environment.GetEnvironmentVariable("NOSGM_LAB_CHANNELS") != "3")) return 2;
if (load && limit is not (10 or 50 or 84 or 100)) return 2;
string stage = "start";
void Require(bool ok, string label)
{
    if (ok) return;
    stage = label;
    throw new InvalidOperationException();
}

var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "World", "NosGm.World.LocalHost.exe"))
{
    RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false
};
foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("NOSGM_AUTH_GRPC_LIVE_",
    StringComparison.OrdinalIgnoreCase) && !k.StartsWith("NOSGM_AUTH_GRPC_LIVE_WORLD_",
    StringComparison.OrdinalIgnoreCase)).ToArray()) start.Environment.Remove(key);
start.Environment["NOSGM_MEASURE_WORLD"] = load ? "1" : "0";
start.Environment["NOSGM_LAB_SQL_LOGIN"] = args[2] == "login" ? "1" : "0";
start.Environment["NOSGM_LAB_TRANSFER"] = args[2] == "transfer" ? "1" : "0";
if (handoff) start.Environment["NOSGM_LAB_HANDOFF"] = "source";
if (restart) start.Environment["NOSGM_LAB_HANDOFF"] = "catalog";
start.ArgumentList.Add("--isolated");
start.ArgumentList.Add(run.ToString("N"));
if (wave) start.Environment["NOSGM_LAB_RECOVERY_PLAYERS"] = limit.ToString();
start.ArgumentList.Add((wave ? (limit + 2) / 3 : limit).ToString());
using var child = Process.Start(start);
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(soak ? 35 : load ? 10 : 4));
var ct = timeout.Token;
try
{
    var rows = new List<(string Name, long Id)>();
    bool catalog = false;
    int port = 0, sqlPid = 0;
    Guid sourceId = Guid.Empty;
    var characters = new Dictionary<long, long>();
    while (await child.StandardOutput.ReadLineAsync(ct) is string line)
    {
        if (restart && line == "CATALOG") { catalog = true; break; }
        var parts = line.Split(' ');
        if (parts is ["WORLD", var world]) sourceId = Guid.ParseExact(world, "D");
        if (parts is ["SQLPID", var pid]) sqlPid = int.Parse(pid);
        if (parts is ["CHAR", var account, var hero]) characters.Add(long.Parse(account), long.Parse(hero));
        if (parts is ["ROW", var name, var id]) rows.Add((name, long.Parse(id)));
        if (parts is ["READY", var number]) { port = int.Parse(number); break; }
    }
    Require((restart ? catalog : port > 0) && rows.Count == limit &&
        rows.Select(r => r.Id).Distinct().Count() == limit, "host readiness");
    if (!restart) Console.WriteLine($"Local World on 127.0.0.1:{port}, limit {limit}");
    using var issuer = new GrpcGameforgeAuthenticationTransport(LocalIdentity.For(ClusterNodeRole.AuthBridge));
    var options = LocalIdentity.For(ClusterNodeRole.Login);
    using var login = new GrpcGameforgeAuthenticationTransport(options);
    using var registry = new GrpcClusterCommunicationTransport(options);
    int channelIndex = int.Parse(Environment.GetEnvironmentVariable("NOSGM_LAB_CHANNEL") ?? "0");
    Require(channelIndex is >= 0 and <= 2, "channel range");
    var used = new System.Collections.Concurrent.ConcurrentDictionary<int, byte>();
    int NextSession()
    {
        int id;
        do { id = RandomNumberGenerator.GetInt32(1000000, 34000000) + channelIndex * 33000000; } while (!used.TryAdd(id, 0));
        return id;
    }
    Task Register(int index, int session) => RegisterOn(registry, index, session);
    async Task RegisterOn(GrpcClusterCommunicationTransport accounts, int index, int session)
    {
        Require(await accounts.RegisterAccountLoginAsync(rows[index].Id, session, "127.0.0.1", ct) == Result.Success,
            "login registration");
    }
    async Task Permit(int index, int session)
    {
        Require(await login.IssueWorldPermitAsync(rows[index].Id, session, "127.0.0.1", ct) == Auth.Success, "permit issue");
    }
    Task<int> Authenticate(int index) => AuthenticateOn(index, issuer, login, registry);
    async Task<int> AuthenticateOn(int index, GrpcGameforgeAuthenticationTransport bridge,
        GrpcGameforgeAuthenticationTransport signIn, GrpcClusterCommunicationTransport accounts)
    {
        string code = Guid.NewGuid().ToString("D"), installation = Guid.NewGuid().ToString("D");
        int session = NextSession();
        Require(await bridge.IssueAuthTicketAsync(rows[index].Name, code, installation, 5, ct) == Auth.Success, "ticket issue");
        var accepted = await signIn.ConsumeAuthTicketAsync(code, installation, 5, session, ct);
        Require(accepted.Result == Auth.Success && accepted.AccountName == rows[index].Name &&
            accepted.SessionId == session && accepted.ConsumptionNumber == 1, "ticket binding");
        var again = await signIn.ConsumeAuthTicketAsync(code, installation, 5, NextSession(), ct);
        Require(again.Result == Auth.Success && again.SessionId == session && again.ConsumptionNumber == 2,
            "active ticket retains original session");
        await RegisterOn(accounts, index, session);
        return session;
    }
    Task Connect(TcpClient client, int index, int session) => ConnectAt(client, index, session, port);
    Task ConnectAt(TcpClient client, int index, int session, int endpointPort) =>
        ConnectSlot(client, index, session, endpointPort, 0);
    async Task ConnectSlot(TcpClient client, int index, int session, int endpointPort, byte slot)
    {
        await client.ConnectAsync(IPAddress.Loopback, endpointPort, ct);
        await client.GetStream().WriteAsync(ParameterFrame($"65535 {session}")
            .Concat(PacketFrame("0 enter " + rows[index].Name, session))
            .Concat(PacketFrame($"1 select {slot}", session)).ToArray(), ct);
    }
    async Task Denied(int session, string label)
    {
        stage = label;
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await Connect(client, 0, session);
        try { Require(await client.GetStream().ReadAsync(new byte[1], ct) == 0, label); }
        catch (IOException ex) when (ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset }) { }
        var state = await registry.IsAccountSessionRegisteredAsync(rows[0].Id, session, ct);
        Require(state.Result == Result.Success && state.Value, label + " preserves registration");
        Console.WriteLine("[PASS] " + label);
    }
    async Task Released(int index, int session)
    {
        stage = "exact release";
        while (true)
        {
            var state = await registry.IsAccountSessionRegisteredAsync(rows[index].Id, session, ct);
            Require(state.Result == Result.Success, "registration query");
            if (!state.Value) return;
            await Task.Delay(handoff ? 250 : 40, ct);
        }
    }
    if (args[2] == "login")
    {
        stage = "private TCP Login";
        rows.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        await LoginRoute.RunAsync(run, rows, issuer, registry, port, ConnectSlot, Released, child, ct);
        return 0;
    }
    if (restart)
    {
        stage = "authority recovery";
        await AuthorityRecovery.Execute(start, child, sqlPid, rows, issuer, login, registry,
            AuthenticateOn, ConnectAt, NextSession, ct);
        return 0;
    }
    if (load)
    {
        stage = "load";
        await LoadRun.Execute(child, sqlPid, rows.Select(r => (r.Id, characters[r.Id])).ToArray(),
            Authenticate, Permit, Connect, Released, ct);
        return 0;
    }
    if (handoff)
    {
        stage = "process handoff";
        await ProcessHandoff.Execute(start, child, sourceId, port, rows.Select(r => r.Id).ToArray(),
            Authenticate, Permit, ConnectAt, Released, registry, ct);
        return 0;
    }
    if (args[2] == "transfer")
    {
        int session = await Authenticate(0);
        await Permit(0, session);
        using var source = new TcpClient(AddressFamily.InterNetwork);
        await Connect(source, 0, session);
        using var from = new StreamReader(source.GetStream());
        Require(await from.ReadLineAsync(ct) == "Initial|", "source admission");
        await source.GetStream().WriteAsync(PacketFrame("2 walk 1 0 0 10", session), ct);
        string step = await from.ReadLineAsync(ct);
        Require(step != null && step.EndsWith(",1,0", StringComparison.Ordinal), "source move");
        await child.StandardInput.WriteLineAsync("transfer");
        await child.StandardInput.FlushAsync(ct);
        stage = "transfer checkpoint";
        if ((await child.StandardOutput.ReadLineAsync(ct))?.Split(' ') is not ["TARGET", var endpoint, var transferred] ||
            step != $"Move|{transferred},1,0" || int.Parse(endpoint) == port) throw new InvalidOperationException();
        await Denied(session, "sealed source preserves Login");
        port = int.Parse(endpoint);
        await Permit(0, session);
        using var target = new TcpClient(AddressFamily.InterNetwork);
        await Connect(target, 0, session);
        using var to = new StreamReader(target.GetStream());
        Require(await to.ReadLineAsync(ct) == "Initial|", "destination admission");
        await Denied(session, "destination replay");
        await target.GetStream().WriteAsync(PacketFrame("2 walk 2 0 0 10", session), ct);
        Require(await to.ReadLineAsync(ct) == $"Move|{transferred},2,0", "destination move after replay");
        await child.StandardInput.WriteLineAsync("stop");
        await child.StandardInput.FlushAsync(ct);
        string output = await child.StandardOutput.ReadToEndAsync(ct);
        await child.WaitForExitAsync(ct);
        Require(child.ExitCode == 0 && output.Split('\n').Any(x => x.Trim() == $"SAVED {rows[0].Id} 2 0"),
            "destination SQL and drain");
        await Released(0, session);
        Console.WriteLine("[PASS] Foundation 40.3-A two Worlds, one Login, SQL handoff, replay denial and drain");
        return 0;
    }
    var unknown = await login.ConsumeAuthTicketAsync(Guid.NewGuid().ToString("D"),
        Guid.NewGuid().ToString("D"), 5, NextSession(), ct);
    Require(unknown.Result == Auth.NotFoundOrExpired, "unknown Login ticket");
    int a = await Authenticate(0);
    await Denied(a, "missing World permit");
    await Permit(0, a);
    await Task.Delay(TimeSpan.FromSeconds(17), ct);
    await Denied(a, "expired World permit");
    await Permit(0, a);
    using var first = new TcpClient(AddressFamily.InterNetwork);
    await Connect(first, 0, a);
    using var one = new StreamReader(first.GetStream());
    Require(await one.ReadLineAsync(ct) == "Initial|", "first admission");
    int b = await Authenticate(1);
    await Permit(1, b);
    using var second = new TcpClient(AddressFamily.InterNetwork);
    await Connect(second, 1, b);
    using var two = new StreamReader(second.GetStream());
    string initial = await two.ReadLineAsync(ct);
    Require(initial != null && initial.StartsWith("Initial|", StringComparison.Ordinal) &&
        initial.EndsWith(",0,0", StringComparison.Ordinal) &&
        (await one.ReadLineAsync(ct))?.StartsWith("Enter|", StringComparison.Ordinal) == true, "two peers");
    await first.GetStream().WriteAsync(PacketFrame("2 walk 1 0 0 10", a), ct);
    string move = await one.ReadLineAsync(ct);
    Require(move == $"Move|{initial[8..].Split(',')[0]},1,0" && move == await two.ReadLineAsync(ct), "ordered move");
    first.Client.LingerState = new LingerOption(true, 0);
    first.Close();
    Require((await two.ReadLineAsync(ct))?.StartsWith("Leave|", StringComparison.Ordinal) == true, "reset");
    await Released(0, a);
    await Register(0, a);
    await Denied(a, "spent World permit after re-registration");
    await Permit(0, a);
    using var reconnect = new TcpClient(AddressFamily.InterNetwork);
    await Connect(reconnect, 0, a);
    using var back = new StreamReader(reconnect.GetStream());
    Require((await back.ReadLineAsync(ct))?.StartsWith("Initial|", StringComparison.Ordinal) == true &&
        await two.ReadLineAsync(ct) == "Enter|" + move[5..], "fresh permit and saved position");
    if (args[2] == "hold")
    {
        timeout.CancelAfter(Timeout.InfiniteTimeSpan);
        Console.WriteLine("Two lab sessions active. Press Enter to drain.");
        Console.ReadLine();
        timeout.CancelAfter(TimeSpan.FromMinutes(1));
    }
    await child.StandardInput.WriteLineAsync("stop");
    await child.StandardInput.FlushAsync(ct);
    string saved = await child.StandardOutput.ReadToEndAsync(ct);
    await child.WaitForExitAsync(ct);
    Require(child.ExitCode == 0 && saved.Split('\n').Any(x => x.Trim() == $"SAVED {rows[0].Id} 1 0"), "SQL checkpoint");
    await Released(0, a);
    await Released(1, b);
    Console.WriteLine("[PASS] Foundation 40.1 local host, real ticket binding, two peers, reconnect, SQL and drain");
    return 0;
}
catch (Exception e)
{
    Console.Error.WriteLine($"Local probe failed near {(load ? "load (see phase in summary)" : stage)} ({e.GetType().Name}).");
    return 1;
}
finally
{
    if (!child.HasExited)
    {
        child.StandardInput.Close();
        if (!child.WaitForExit(45000)) { child.Kill(true); await child.WaitForExitAsync(); }
    }
}
