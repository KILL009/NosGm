using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using NosGm.Cluster.Contracts.Authentication.Runtime;
using NosGm.Cluster.Contracts.V1;
using NosGm.Communication.Client;

namespace NosGm.Authentication.Client
{
    /// <summary>
    /// Explicit World-role authentication boundary for passwordless admission.
    /// VerifyAsync is the previous verification-only seam and must not precede
    /// AdmitAsync. AdmitAsync atomically consumes the permit and binds an
    /// account-only lease at the authority. The host owns heartbeat scheduling,
    /// trusted character authorization, handler policy and cleanup. No fallback.
    /// </summary>
    public sealed class WorldPermitAdmissionClient : IDisposable
    {
        private readonly GrpcClusterCommunicationTransport _communication;
        private readonly GrpcGameforgeAuthenticationTransport _authentication;
        private int _disposed;

        public WorldPermitAdmissionClient(AuthenticationGrpcClientOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (options.CallerRole != ClusterNodeRole.World)
                throw new InvalidOperationException("World admission requires the World gRPC identity.");

            _communication = new GrpcClusterCommunicationTransport(options);
            try
            {
                _authentication = new GrpcGameforgeAuthenticationTransport(options);
            }
            catch
            {
                _communication.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Checks the authoritative login registration before consuming its
        /// permit and rechecks it afterward. This deliberately does not retry a
        /// permit consumption: cancellation, RPC failure or a changed registration
        /// after consumption requires a fresh entry. The separate RPCs are not
        /// atomic; successful account binding is still mandatory.
        /// </summary>
        public async Task<bool> VerifyAsync(long accountId, int sessionId,
            IPAddress remoteAddress, CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(WorldPermitAdmissionClient));
            cancellationToken.ThrowIfCancellationRequested();
            // The caller supplies the socket peer address, never a client packet
            // or forwarded header. An unspecified address cannot identify it.
            if (accountId <= 0 || sessionId <= 0 || remoteAddress == null ||
                remoteAddress.Equals(IPAddress.Any) || remoteAddress.Equals(IPAddress.IPv6Any) ||
                remoteAddress.Equals(IPAddress.None))
                return false;

            if (!await IsRegisteredAndPermittedAsync(accountId, sessionId, cancellationToken)
                .ConfigureAwait(false))
                return false;

            cancellationToken.ThrowIfCancellationRequested();
            AuthenticationTransportResultCode result = await _authentication.ConsumeWorldPermitAsync(
                accountId, sessionId, remoteAddress.ToString(), cancellationToken)
                .ConfigureAwait(false);
            if (result != AuthenticationTransportResultCode.Success)
                return false;

            cancellationToken.ThrowIfCancellationRequested();
            bool permitted = await IsRegisteredAndPermittedAsync(accountId, sessionId, cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return permitted;
        }

        /// <summary>
        /// Atomic account-only binding. Generate and retain a fresh nonempty
        /// admissionId before calling. Never retry as a new lease after an
        /// ambiguous RPC response; release the exact attempted lease or wait for
        /// authority expiry. Do not call VerifyAsync first (it consumes the permit).
        /// </summary>
        public Task<CommunicationTransportResultCode> AdmitAsync(Guid worldId, long accountId,
            int sessionId, IPAddress remoteAddress, Guid admissionId, CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(WorldPermitAdmissionClient));
            cancellationToken.ThrowIfCancellationRequested();
            if (worldId == Guid.Empty || accountId <= 0 || sessionId <= 0 || admissionId == Guid.Empty ||
                remoteAddress == null || remoteAddress.Equals(IPAddress.Any) ||
                remoteAddress.Equals(IPAddress.IPv6Any) || remoteAddress.Equals(IPAddress.None))
                return Task.FromResult(CommunicationTransportResultCode.InvalidRequest);
            return _communication.AdmitWorldAccountAsync(worldId, accountId, sessionId,
                remoteAddress.ToString(), admissionId, cancellationToken);
        }

        public Task<CommunicationTransportResultCode> BeginTransferAsync(Guid worldId, long accountId,
            int sessionId, Guid admissionId, Guid destination, CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(WorldPermitAdmissionClient));
            cancellationToken.ThrowIfCancellationRequested();
            if (worldId == Guid.Empty || destination == Guid.Empty || destination == worldId ||
                accountId <= 0 || sessionId <= 0 || admissionId == Guid.Empty)
                return Task.FromResult(CommunicationTransportResultCode.InvalidRequest);
            return _communication.BeginWorldTransferAsync(worldId, accountId, sessionId,
                admissionId, destination, cancellationToken);
        }

        public Task<CommunicationTransportResultCode> ReleaseAsync(Guid worldId, long accountId,
            int sessionId, Guid admissionId, bool preserveSessionRegistration, CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(WorldPermitAdmissionClient));
            cancellationToken.ThrowIfCancellationRequested();
            if (worldId == Guid.Empty || accountId <= 0 || sessionId <= 0 || admissionId == Guid.Empty)
                return Task.FromResult(CommunicationTransportResultCode.InvalidRequest);
            return _communication.ReleaseWorldAccountAsync(worldId, accountId, sessionId,
                admissionId, preserveSessionRegistration, cancellationToken);
        }

        public Task<CommunicationTransportResultCode> PulseAsync(Guid worldId, long accountId,
            int sessionId, Guid admissionId, CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(WorldPermitAdmissionClient));
            cancellationToken.ThrowIfCancellationRequested();
            if (worldId == Guid.Empty || accountId <= 0 || sessionId <= 0 || admissionId == Guid.Empty)
                return Task.FromResult(CommunicationTransportResultCode.InvalidRequest);
            return _communication.PulseWorldAdmissionAsync(worldId, accountId, sessionId,
                admissionId, cancellationToken);
        }

        /// <summary>Pass only a character resolved and authorized against trusted
        /// persistence for this account. This reserves the identity, not gameplay.</summary>
        public Task<CommunicationTransportResultCode> BindCharacterAsync(Guid worldId, long accountId,
            int sessionId, Guid admissionId, long authorizedCharacterId, CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(WorldPermitAdmissionClient));
            cancellationToken.ThrowIfCancellationRequested();
            if (worldId == Guid.Empty || accountId <= 0 || sessionId <= 0 || admissionId == Guid.Empty ||
                authorizedCharacterId <= 0)
                return Task.FromResult(CommunicationTransportResultCode.InvalidRequest);
            return _communication.BindWorldAdmissionCharacterAsync(worldId, accountId, sessionId,
                admissionId, authorizedCharacterId, cancellationToken);
        }

        private async Task<bool> IsRegisteredAndPermittedAsync(long accountId, int sessionId,
            CancellationToken cancellationToken)
        {
            CommunicationBooleanResult response = await _communication.IsLoginPermittedAsync(
                accountId, sessionId, cancellationToken).ConfigureAwait(false);
            return response != null && response.Result == CommunicationTransportResultCode.Success &&
                response.Value;
        }

        /// <summary>Drain active entry callers before disposing host-owned transports.</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { _authentication.Dispose(); }
            finally { _communication.Dispose(); }
        }
    }
}
