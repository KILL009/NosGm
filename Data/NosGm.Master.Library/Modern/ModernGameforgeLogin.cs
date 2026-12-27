using System;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using NosGm.Authentication.Client;
using NosGm.Cluster.Contracts.V1;
using NosGm.Communication.Client;
using NosGm.Core;
using NosGm.Core.Networking.Modern;
using NosGm.Master.Library.Interface;
using NosGm.Master.Server;
using Auth = NosGm.Cluster.Contracts.Authentication.Runtime.AuthenticationTransportResultCode;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;

namespace NosGm.Master.Library.Client;

// The host supplies a trusted account lookup. A ticket or client-supplied
// name is never sufficient to authorize an account.
public sealed record LoginAccount(long Id, string Name, byte Characters, bool Allowed);

/// <summary>Isolated first-entry pilot. No SCS proxy, fallback, or public configuration.</summary>
public sealed class ModernGameforgeLogin : IDisposable
{
    private readonly GrpcGameforgeAuthenticationTransport tickets;
    private readonly GrpcClusterCommunicationTransport accounts;
    private readonly Func<string, CancellationToken, ValueTask<LoginAccount>> lookup;
    private readonly Version version;

    public ModernGameforgeLogin(AuthenticationGrpcClientOptions options, Version version,
        Func<string, CancellationToken, ValueTask<LoginAccount>> lookup)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.CallerRole != ClusterNodeRole.Login)
            throw new InvalidOperationException("Login identity required.");
        this.version = version ?? throw new ArgumentNullException(nameof(version));
        this.lookup = lookup ?? throw new ArgumentNullException(nameof(lookup));
        tickets = new GrpcGameforgeAuthenticationTransport(options);
        try { accounts = new GrpcClusterCommunicationTransport(options); }
        catch { tickets.Dispose(); throw; }
    }

    public async ValueTask HandleAsync(ModernTcpConnection connection, GameforgeLoginPayload packet,
        CancellationToken token)
    {
        if (packet.Header is not ("NoS0576" or "NoS0577") || packet.ClientVersion != version ||
            !GameforgeLoginPacketParser.TryGetCulture(packet.CountryId, out _) ||
            !GameforgeLoginPacketParser.TryNormalizeAuthToken(packet.AuthToken, out var code)) return;

        var ticket = await tickets.ConsumeAuthTicketAsync(code, packet.InstallationId.ToString("D"),
            packet.CountryId, RandomNumberGenerator.GetInt32(1_000_000, 99_000_000), token).ConfigureAwait(false);
        // This pilot covers fresh entries only. A repeated ticket must not
        // replace or revoke a previously admitted session or pending permit.
        if (ticket.Result != Auth.Success || ticket.ConsumptionNumber != 1 ||
            ticket.SessionId <= 0 || string.IsNullOrEmpty(ticket.AccountName)) return;
        var account = await lookup(ticket.AccountName, token).ConfigureAwait(false);
        if (account == null || !account.Allowed || account.Id <= 0 || account.Characters > 4 ||
            account.Name != ticket.AccountName || !Field(account.Name)) return;

        var connected = await accounts.IsAccountConnectedAsync(account.Id, token).ConfigureAwait(false);
        if (connected.Result != Result.Success || connected.Value) return;
        var channels = await accounts.ListWorldServersAsync(token).ConfigureAwait(false);
        if (channels.Result != Result.Success || channels.Worlds == null) return;
        // Only the dedicated local World group is eligible in this pilot.
        var visible = channels.Worlds.Where(w => w.EndpointIp == "127.0.0.1" &&
            w.EndpointPort is > 0 and <= 65535 && w.WorldGroup == "local401" &&
            w.AccountLimit > w.ConnectedAccounts && w.ConnectedAccounts >= 0).ToArray();
        int session = ticket.SessionId;
        string list = WorldChannelList.Build(visible, w => w.ChannelId, w => w.WorldGroup,
            w => w.EndpointIp, w => w.EndpointPort, w => w.AccountLimit, w => w.ConnectedAccounts,
            () => account.Characters, account.Name, packet.CountryId, session, out _, out _);
        if (list == null) return;

        // Match the existing modern layout. Keep the four existing slot pairs
        // and padding exactly where the client expects them.
        string prefix = $"NsTeST {packet.CountryId} {account.Name} ";
        if (!list.StartsWith(prefix, StringComparison.Ordinal)) return;
        string reply = $"NsTeST  {packet.CountryId} {account.Name} 2 " + list[prefix.Length..];
        byte[] wire = new LoginCryptography().Encrypt(reply);
        if (wire.Length == 0 || !connection.IsConnected) return;
        string peer = connection.RemoteEndPoint.Address.ToString();
        if (await accounts.RegisterAccountLoginAsync(account.Id, session, peer, token).ConfigureAwait(false)
            != Result.Success) return;
        bool sent = false;
        try
        {
            if (await tickets.IssueWorldPermitAsync(account.Id, session, peer, token).ConfigureAwait(false)
                != Auth.Success) return;
            var current = await accounts.IsAccountSessionRegisteredAsync(account.Id, session, token)
                .ConfigureAwait(false);
            if (current.Result != Result.Success || !current.Value) return;
            sent = await connection.SendCriticalAsync(wire).ConfigureAwait(false);
        }
        finally
        {
            if (!sent) await UndoAsync(account.Id, session).ConfigureAwait(false);
        }
    }

    private async Task UndoAsync(long id, int session)
    {
        // Cancellation of the socket must not cancel compensation. Both calls
        // carry their own bounded gRPC deadlines and target only this tuple.
        try { await tickets.RevokeWorldPermitAsync(id, session, CancellationToken.None).ConfigureAwait(false); }
        finally { await accounts.DisconnectAccountAsync(id, session, false, CancellationToken.None).ConfigureAwait(false); }
    }

    private static bool Field(string value) => value.All(c => c > ' ' && c <= '~' && c != ':');

    public void Dispose()
    {
        accounts.Dispose();
        tickets.Dispose();
    }
}
