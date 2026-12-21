using System;
using System.Threading;
using System.Threading.Tasks;
using NosGm.Authentication.Client;
using NosGm.Core.Networking.Modern;

namespace NosGm.Master.Library.Client
{
    /// <summary>
    /// Host-owned .NET 11 bridge from the World TCP ingress to the real
    /// authenticated cluster services. Invoke only after complete entry
    /// assembly and trusted account resolution, never from OnParameterAsync.
    /// The session owner must enforce configuration, account state, account
    /// binding, authority and cleanup; this is not a gameplay dispatcher.
    /// </summary>
    public sealed class ModernWorldPermitAdmission : IDisposable
    {
        private readonly WorldPermitAdmissionClient _client;

        public ModernWorldPermitAdmission(AuthenticationGrpcClientOptions options)
        {
            _client = new WorldPermitAdmissionClient(options);
        }

        public async Task<bool> VerifyAsync(ModernTcpConnection connection,
            long resolvedAccountId, CancellationToken cancellationToken)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            cancellationToken.ThrowIfCancellationRequested();
            int negotiatedSessionId = connection.NegotiatedWorldSessionId;
            if (!connection.IsConnected || negotiatedSessionId <= 0) return false;
            bool permitted = await _client.VerifyAsync(resolvedAccountId, negotiatedSessionId,
                connection.RemoteEndPoint.Address, cancellationToken).ConfigureAwait(false);
            // A consumed permit must never resurrect a closed connection.
            cancellationToken.ThrowIfCancellationRequested();
            return permitted && connection.IsConnected;
        }

        public void Dispose() => _client.Dispose();
    }
}
