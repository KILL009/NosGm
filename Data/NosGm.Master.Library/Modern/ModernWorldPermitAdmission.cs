using System;
using System.Threading;
using System.Threading.Tasks;
using NosGm.Authentication.Client;
using NosGm.Communication.Client;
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

        /// <summary>
        /// Use instead of VerifyAsync for the account-only modern path. The
        /// trusted host retains the attempted lease id (including RPC failures)
        /// and must release it on disconnect, even when the socket closes during
        /// the RPC. Success reports binding, not that the socket is still alive.
        /// </summary>
        public Task<CommunicationTransportResultCode> AdmitAsync(ModernTcpConnection connection, Guid worldId,
            long resolvedAccountId, Guid admissionId, CancellationToken cancellationToken)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            cancellationToken.ThrowIfCancellationRequested();
            int sessionId = connection.NegotiatedWorldSessionId;
            if (!connection.IsConnected || sessionId <= 0)
                return Task.FromResult(CommunicationTransportResultCode.InvalidRequest);
            return _client.AdmitAsync(worldId, resolvedAccountId, sessionId,
                connection.RemoteEndPoint.Address, admissionId, cancellationToken);
        }

        public Task<CommunicationTransportResultCode> BeginTransferAsync(ModernTcpConnection connection,
            Guid worldId, long resolvedAccountId, Guid admissionId, Guid destination, CancellationToken cancellationToken)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            return _client.BeginTransferAsync(worldId, resolvedAccountId, connection.NegotiatedWorldSessionId,
                admissionId, destination, cancellationToken);
        }

        public Task<CommunicationTransportResultCode> ReleaseAsync(ModernTcpConnection connection, Guid worldId,
            long resolvedAccountId, Guid admissionId, bool preserveSessionRegistration, CancellationToken cancellationToken)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            // A closed socket retains its negotiated session for exact cleanup.
            return _client.ReleaseAsync(worldId, resolvedAccountId, connection.NegotiatedWorldSessionId,
                admissionId, preserveSessionRegistration, cancellationToken);
        }

        public Task<CommunicationTransportResultCode> PulseAsync(ModernTcpConnection connection, Guid worldId,
            long resolvedAccountId, Guid admissionId, CancellationToken cancellationToken)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            cancellationToken.ThrowIfCancellationRequested();
            if (!connection.IsConnected)
                return Task.FromResult(CommunicationTransportResultCode.InvalidRequest);
            return _client.PulseAsync(worldId, resolvedAccountId, connection.NegotiatedWorldSessionId,
                admissionId, cancellationToken);
        }

        /// <summary>
        /// Trusted position checkpoint only. A closing socket retains the
        /// negotiated tuple. The authority still requires its exact live lease;
        /// this cannot admit a new session or bind a different character.
        /// </summary>
        public Task<CommunicationTransportResultCode> ConfirmPositionCheckpointAsync(ModernTcpConnection connection,
            Guid worldId, long resolvedAccountId, Guid admissionId, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(connection);
            cancellationToken.ThrowIfCancellationRequested();
            if (connection.NegotiatedWorldSessionId <= 0)
                return Task.FromResult(CommunicationTransportResultCode.InvalidRequest);
            return _client.PulseAsync(worldId, resolvedAccountId, connection.NegotiatedWorldSessionId,
                admissionId, cancellationToken);
        }

        /// <summary>Use only after trusted account/character persistence checks.
        /// The host must still recheck socket liveness and enforce all entry gates.</summary>
        public Task<CommunicationTransportResultCode> BindCharacterAsync(ModernTcpConnection connection, Guid worldId,
            long resolvedAccountId, Guid admissionId, long authorizedCharacterId, CancellationToken cancellationToken)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            cancellationToken.ThrowIfCancellationRequested();
            if (!connection.IsConnected)
                return Task.FromResult(CommunicationTransportResultCode.InvalidRequest);
            return _client.BindCharacterAsync(worldId, resolvedAccountId, connection.NegotiatedWorldSessionId,
                admissionId, authorizedCharacterId, cancellationToken);
        }

        public void Dispose() => _client.Dispose();
    }
}
