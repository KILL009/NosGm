using System;
using System.Threading;
using System.Threading.Tasks;
using NosGm.Communication.Client;
using NosGm.Core.Networking.Modern;
using NosGm.DAL;
using NosGm.Master.Library.Client;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;

namespace NosGm.World.Runtime
{
    public readonly record struct WorldSessionAdmissionResult(
        CommunicationTransportResultCode Status, long AccountId = 0, long CharacterId = 0,
        WorldCharacterBootstrap Bootstrap = null);

    // Only the production TCP/gRPC adapter is publicly constructible through
    // this assembly. The internal port exists for deterministic lifecycle tests.
    internal interface IWorldSessionLeasePort
    {
        bool IsReady { get; }
        void Disconnect();
        Task<Result> AdmitAsync(long accountId, Guid lease, CancellationToken token);
        Task<Result> PulseAsync(long accountId, Guid lease, CancellationToken token);
        Task<Result> ConfirmCheckpointAsync(long accountId, Guid lease, CancellationToken token) =>
            PulseAsync(accountId, lease, token);
        Task<Result> BindAsync(long accountId, Guid lease, long characterId, CancellationToken token);
        Task<Result> ReleaseAsync(long accountId, Guid lease);
        async Task<Result> TransferReleaseAsync(long accountId, Guid lease, Guid destination)
        {
            await ReleaseAsync(accountId, lease).ConfigureAwait(false);
            return Result.Unavailable;
        }
    }

    /// <summary>
    /// One coordinator per modern TCP connection. The trusted World host must
    /// complete multipart entry, canonical name resolution, independent account
    /// mode, IP and configuration policy before calling AdmitAsync. This object
    /// does not expose a listener, gameplay dispatcher, full character hydration, callback
    /// routes, automatic heartbeat scheduler, or SCS fallback.
    /// The supplied persistence scope and permit bridge belong to the host; drain
    /// coordinators with CloseAsync before disposing either dependency.
    /// </summary>
    public sealed class ModernWorldSessionAdmission
    {
        private readonly WorldCharacterCreationService _creation;
        // Configure once before accepting sockets. Each private catalog has its own budget.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RuntimePersistenceScope, PeriodicBudget> Budgets = new();
        public static void EnableLabCheckpointPacing(RuntimePersistenceScope scope) =>
            Budgets.Add(scope, new PeriodicBudget());

        internal sealed class PeriodicBudget
        {
            internal const int Capacity = 6;
            private readonly SemaphoreSlim _slots = new(Capacity, Capacity);
            private readonly SemaphoreSlim _starter = new(1, 1);
            private long _lastStart;

            internal async Task<bool> RunAsync(Func<Task<bool>> write)
            {
                long queued = WorldTiming.Now();
                await _slots.WaitAsync().ConfigureAwait(false);
                try
                {
                    // Space starts even after a stall. Never hold the starter during SQL.
                    await _starter.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        if (_lastStart != 0)
                        {
                            double left = 8 - System.Diagnostics.Stopwatch.GetElapsedTime(_lastStart).TotalMilliseconds;
                            if (left > 0) await Task.Delay((int)Math.Ceiling(left)).ConfigureAwait(false);
                        }
                        _lastStart = System.Diagnostics.Stopwatch.GetTimestamp();
                    }
                    finally { _starter.Release(); }
                    WorldTiming.End(WorldTiming.Stage.CheckpointQueue, queued);
                    return await write().ConfigureAwait(false);
                }
                finally { _slots.Release(); }
            }
        }

        private readonly PeriodicBudget _budget;
        private readonly WorldPositionCheckpointWriter _checkpoint;
        private short _mapId, _savedX, _savedY, _liveX, _liveY;
        private long _lastCheckpoint;
        // At most one periodic save. Assigned under _gate; the task itself
        // never takes _gate, so release may safely await it while holding it.
        private Task<bool> _saving;
        internal TimeSpan CheckpointInterval { get; init; } = TimeSpan.FromSeconds(5);
        private volatile bool _positionFailure;
        private bool _skipFinalCheckpoint;
        private bool PositionDirty => _characterId != 0 && (_liveX != _savedX || _liveY != _savedY);
        private readonly WorldEntryIdentityReader _identity;
        private readonly WorldCharacterBootstrapReader _bootstrap;
        private readonly IWorldSessionLeasePort _port;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly WorldMapPresence _presence;
        private readonly Guid _worldId;
        private long _accountId;
        private long _characterId;
        private WorldCharacterBootstrap _pendingStart;
        private Guid _lease;
        private bool _admitted;
        private int _closing;
        private bool _releaseAttempted;
        private Result _releaseResult = Result.NotFound;

        public ModernWorldSessionAdmission(ModernTcpConnection connection, Guid worldId,
            RuntimePersistenceScope persistence, ModernWorldPermitAdmission authority)
            : this(persistence, new TcpLeasePort(connection, worldId, authority), worldId)
        {
        }

        internal ModernWorldSessionAdmission(RuntimePersistenceScope persistence, IWorldSessionLeasePort port, Guid? worldId = null)
        {
            ArgumentNullException.ThrowIfNull(persistence);
            _presence = WorldMapPresence.For(persistence);
            _worldId = worldId ?? Guid.NewGuid();
            _creation = persistence.CharacterCreation;
            Budgets.TryGetValue(persistence, out _budget);
            _checkpoint = persistence.WorldPositionCheckpoint;
            _identity = persistence.WorldEntryIdentity;
            _bootstrap = persistence.WorldCharacterBootstrap;
            _port = port ?? throw new ArgumentNullException(nameof(port));
        }

        internal async Task<System.Threading.Channels.ChannelReader<WorldMapUpdate>> SubscribeMapAsync(
            CancellationToken token, WorldMapEntityRuntime entities = null, WorldCharacterBootstrap bootstrap = null, bool combat = false)
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (!Alive || _characterId == 0 || token.IsCancellationRequested) return null;
                if (_pendingStart is { } pending)
                {
                    if (!ReferenceEquals(bootstrap, pending) ||
                        await _port.PulseAsync(_accountId, _lease, token).ConfigureAwait(false) != Result.Success)
                        return null;
                    var identity = _identity.ResolveCharacterBySlot(_accountId, pending.Slot);
                    if (!Alive || token.IsCancellationRequested || identity.Status != WorldEntryIdentityStatus.Success ||
                        identity.CharacterId != _characterId || !_presence.TryEnter(_worldId, _lease, pending))
                        return null;
                    _pendingStart = null;
                }
                if (entities == null) return _presence.Subscribe(_worldId, _characterId, _lease);
                if (bootstrap == null || bootstrap.AccountId != _accountId ||
                    bootstrap.CharacterId != _characterId || bootstrap.MapId != _mapId) return null;
                var reader = await entities.SubscribeAsync(_presence, _worldId, _lease, bootstrap, token, combat)
                    .ConfigureAwait(false);
                return Alive && !token.IsCancellationRequested ? reader : null;
            }
            finally { _gate.Release(); }
        }

        internal async Task<NosGm.PathFinder.RouteResult?> PlanRouteAsync(WorldMapDefinition map,
            short x, short y, CancellationToken token)
        {
            long waiting = WorldTiming.Now();
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                WorldTiming.End(WorldTiming.Stage.RouteGate, waiting);
                long route = WorldTiming.Now();
                NosGm.PathFinder.RouteResult? result = Alive && _characterId != 0 && !token.IsCancellationRequested
                    ? await _presence.PlanAsync(_worldId, _characterId, _lease, map, new(x, y), token)
                        .ConfigureAwait(false)
                    : null;
                WorldTiming.End(WorldTiming.Stage.Route, route);
                return result;
            }
            finally { _gate.Release(); }
        }

        internal async Task<bool> StepAsync(WorldMapDefinition map, short x, short y, bool canMove, CancellationToken token)
        {
            long waiting = WorldTiming.Now();
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                WorldTiming.End(WorldTiming.Stage.StepGate, waiting);
                if (!Alive || token.IsCancellationRequested || _characterId == 0 ||
                    !_presence.Step(_worldId, _characterId, _lease, map, x, y, canMove)) return false;
                _liveX = x;
                _liveY = y;
                return true;
            }
            finally { _gate.Release(); }
        }

        private bool Alive => !_positionFailure && Volatile.Read(ref _closing) == 0 && _port.IsReady;

        public async Task<WorldSessionAdmissionResult> AdmitAsync(string canonicalAccountName, CancellationToken token)
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (!Alive || token.IsCancellationRequested)
                    return await FailAsync(Result.Unavailable).ConfigureAwait(false);
                if (_lease != Guid.Empty) return new(Result.Conflict);

                var identity = _identity.ResolveAccountByName(canonicalAccountName);
                var status = Map(identity.Status);
                if (status != Result.Success || identity.AccountId <= 0)
                    return await FailAsync(status == Result.Success ? Result.InvalidRequest : status).ConfigureAwait(false);
                if (!Alive || token.IsCancellationRequested)
                    return await FailAsync(Result.Unavailable).ConfigureAwait(false);

                // Retain the exact attempted tuple BEFORE an RPC can take effect.
                _accountId = identity.AccountId;
                _lease = Guid.NewGuid();
                var admitted = await _port.AdmitAsync(_accountId, _lease, token).ConfigureAwait(false);
                if (admitted != Result.Success)
                    return await FailAsync(admitted).ConfigureAwait(false);
                if (!Alive || token.IsCancellationRequested)
                    return await FailAsync(Result.Unavailable).ConfigureAwait(false);

                var rechecked = _identity.RecheckAccount(_accountId);
                if (rechecked.Status != WorldEntryIdentityStatus.Success || rechecked.AccountId != _accountId)
                    return await FailAsync(rechecked.Status == WorldEntryIdentityStatus.Success ?
                        Result.Unauthorized : Map(rechecked.Status)).ConfigureAwait(false);
                if (!Alive || token.IsCancellationRequested)
                    return await FailAsync(Result.Unavailable).ConfigureAwait(false);
                _admitted = true;
                return new(Result.Success, _accountId);
            }
            catch (Exception)
            {
                // Fixed result; never log connection strings, entry contents or RPC exceptions.
                return await FailAsync(Result.Unavailable).ConfigureAwait(false);
            }
            finally { _gate.Release(); }
        }

        public Task<WorldSessionAdmissionResult> SelectCharacterAsync(byte slot, CancellationToken token) =>
            SelectCharacterAsync(slot, token, false);

        internal async Task<WorldSessionAdmissionResult> SelectCharacterAsync(byte slot, CancellationToken token,
            bool deferPresence)
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (!Alive || token.IsCancellationRequested)
                    return await FailAsync(Result.Unavailable).ConfigureAwait(false);
                if (!_admitted || _characterId != 0) return new(Result.Conflict);

                var identity = _identity.ResolveCharacterBySlot(_accountId, slot);
                if (identity.Status != WorldEntryIdentityStatus.Success ||
                    identity.AccountId != _accountId || identity.CharacterId <= 0)
                    return await FailAsync(identity.Status == WorldEntryIdentityStatus.Success ?
                        Result.Unauthorized : Map(identity.Status)).ConfigureAwait(false);
                if (!Alive || token.IsCancellationRequested)
                    return await FailAsync(Result.Unavailable).ConfigureAwait(false);

                var bound = await _port.BindAsync(_accountId, _lease, identity.CharacterId, token).ConfigureAwait(false);
                if (bound != Result.Success)
                    return await FailAsync(bound).ConfigureAwait(false);
                if (!Alive || token.IsCancellationRequested)
                    return await FailAsync(Result.Unavailable).ConfigureAwait(false);

                // Recheck the exact reserved slot inside the same read transaction
                // that loads the initialization manifest. No partial publication.
                var loaded = await _bootstrap.ReadAsync(_accountId, slot, identity.CharacterId, token)
                    .ConfigureAwait(false);
                if (loaded.Status != WorldEntryIdentityStatus.Success || loaded.Snapshot == null ||
                    loaded.Snapshot.AccountId != _accountId || loaded.Snapshot.CharacterId != identity.CharacterId ||
                    loaded.Snapshot.Slot != slot)
                    return await FailAsync(loaded.Status == WorldEntryIdentityStatus.Success ?
                        Result.Unauthorized : Map(loaded.Status)).ConfigureAwait(false);
                if (!Alive || token.IsCancellationRequested)
                    return await FailAsync(Result.Unavailable).ConfigureAwait(false);
                if (deferPresence) _pendingStart = loaded.Snapshot;
                else if (!_presence.TryEnter(_worldId, _lease, loaded.Snapshot))
                    return await FailAsync(Result.Conflict).ConfigureAwait(false);
                _characterId = identity.CharacterId;
                _mapId = loaded.Snapshot.MapId;
                _savedX = _liveX = loaded.Snapshot.MapX;
                _savedY = _liveY = loaded.Snapshot.MapY;
                _lastCheckpoint = System.Diagnostics.Stopwatch.GetTimestamp();
                if (!Alive || token.IsCancellationRequested)
                    return await FailAsync(Result.Unavailable).ConfigureAwait(false);
                return new(Result.Success, _accountId, _characterId, loaded.Snapshot);
            }
            catch (Exception)
            {
                return await FailAsync(Result.Unavailable).ConfigureAwait(false);
            }
            finally { _gate.Release(); }
        }

        public async Task<CreationStatus> CreateJobAsync(JobCreation request, JobStarter starter, CancellationToken token)
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (!Alive || !_admitted || _characterId != 0) return CreationStatus.Ineligible;
                var pulse = await _port.PulseAsync(_accountId, _lease, token).ConfigureAwait(false);
                if (pulse == Result.Success && Alive && !token.IsCancellationRequested)
                {
                    var status = await _creation.CreateAsync(_accountId, request, starter, token).ConfigureAwait(false);
                    if (Alive && status != CreationStatus.Unavailable) return status;
                }
                await FailAsync(Result.Unavailable).ConfigureAwait(false);
                return CreationStatus.Unavailable;
            }
            catch (Exception)
            {
                // Never expose SQL diagnostics or retry an ambiguous commit on this lease.
                await FailAsync(Result.Unavailable).ConfigureAwait(false);
                return CreationStatus.Unavailable;
            }
            finally { _gate.Release(); }
        }

        /// <summary>Host schedules calls using the established lease policy.
        /// A failure closes and releases the exact lease, not a fresh login.</summary>
        public async Task<Result> PulseAsync(CancellationToken token)
        {
            Task<bool> save;
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (!Alive || token.IsCancellationRequested)
                    return (await FailAsync(Result.Unavailable, skipFinalCheckpoint: Alive && !token.IsCancellationRequested).ConfigureAwait(false)).Status;
                if (!_admitted) return Result.Conflict;
                long heartbeat = WorldTiming.Now();
                var result = await _port.PulseAsync(_accountId, _lease, token).ConfigureAwait(false);
                WorldTiming.End(WorldTiming.Stage.Heartbeat, heartbeat);
                if (result != Result.Success)
                    return (await FailAsync(result,
                        skipFinalCheckpoint: result == Result.Conflict || Alive && !token.IsCancellationRequested)
                        .ConfigureAwait(false)).Status;
                if (!Alive || token.IsCancellationRequested)
                    return (await FailAsync(Result.Unavailable, skipFinalCheckpoint: Alive && !token.IsCancellationRequested).ConfigureAwait(false)).Status;
                if (_saving is { IsCompleted: false }) return Result.Success;
                if (_positionFailure)
                    return (await FailAsync(Result.Unavailable).ConfigureAwait(false)).Status;
                if (!PositionDirty || System.Diagnostics.Stopwatch.GetElapsedTime(_lastCheckpoint) < CheckpointInterval)
                    return Result.Success;
                // Coordinates are captured under the gate; SQL runs outside it.
                short x = _liveX, y = _liveY;
                save = _saving = _budget == null
                    ? SavePositionAsync(x, y, CancellationToken.None)
                    : _budget.RunAsync(() => SavePositionAsync(x, y, CancellationToken.None));
            }
            catch (Exception)
            {
                return (await FailAsync(Result.Unavailable, skipFinalCheckpoint: Alive && !token.IsCancellationRequested).ConfigureAwait(false)).Status;
            }
            finally { _gate.Release(); }

            // Movement keeps using the gate while this exact save is pending.
            if (await save.ConfigureAwait(false)) return Result.Success;
            await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                return (await FailAsync(Result.Unavailable, skipFinalCheckpoint: Alive && !token.IsCancellationRequested)
                    .ConfigureAwait(false)).Status;
            }
            finally { _gate.Release(); }
        }

        // Only a live selected session may surrender its lease while keeping Login.
        // The caller must still obtain a fresh permit for the next admission.
        public async Task<WorldSessionAdmissionResult> CloseForTransferAsync(Guid destination)
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (destination == Guid.Empty || destination == _worldId || !Alive || !_admitted ||
                    _characterId == 0 || _skipFinalCheckpoint || _releaseAttempted ||
                    Interlocked.CompareExchange(ref _closing, 1, 0) != 0) return new(Result.Conflict);
                long character = _characterId;
                _port.Disconnect();
                var status = await ReleaseOnceAsync(destination).ConfigureAwait(false);
                return new(status, _accountId, character);
            }
            finally { _gate.Release(); }
        }

        /// <summary>Signal closure before waiting for an in-flight mutation.
        /// No caller cancellation can skip cleanup. An ambiguous/failed release
        /// is returned explicitly; existing authority expiry is the backstop.
        /// Normal logout deletes the login registration on exact release;
        /// reselection must establish a fresh login/permit.</summary>
        public async Task<Result> CloseAsync()
        {
            Stop();
            await _gate.WaitAsync().ConfigureAwait(false);
            try { return await ReleaseOnceAsync().ConfigureAwait(false); }
            finally { _gate.Release(); }
        }

        private void Stop()
        {
            if (Interlocked.Exchange(ref _closing, 1) == 0) _port.Disconnect();
        }

        private async Task<WorldSessionAdmissionResult> FailAsync(Result status, bool skipFinalCheckpoint = true)
        {
            _skipFinalCheckpoint |= skipFinalCheckpoint;
            Stop();
            await ReleaseOnceAsync().ConfigureAwait(false);
            return new(status == Result.Success || status == Result.Unspecified ? Result.Unavailable : status);
        }

        private async Task<bool> SavePositionAsync(short x, short y, CancellationToken token)
        {
            // Never run the synchronous part of EF setup on the gate holder.
            await Task.Yield();
            if (_positionFailure) return false;
            if (x == _savedX && y == _savedY) return true;
            long save = WorldTiming.Now();
            long confirming = 0;
            bool committed = await _checkpoint.SaveAsync(_accountId, _characterId, _mapId,
                _savedX, _savedY, x, y, async ct =>
                {
                    long started = WorldTiming.Now();
                    var confirmed = await _port.ConfirmCheckpointAsync(_accountId, _lease, ct).ConfigureAwait(false);
                    if (started != 0) confirming = System.Diagnostics.Stopwatch.GetTimestamp() - started;
                    WorldTiming.End(WorldTiming.Stage.CheckpointConfirm, started);
                    return confirmed == Result.Success;
                },
                token, (phase, started) =>
                {
                    if (save != 0) WorldTiming.End(phase == 0 ? WorldTiming.Stage.CheckpointOpen
                        : WorldTiming.Stage.CheckpointCommit, started);
                }).ConfigureAwait(false);
            WorldTiming.EndCheckpoint(save, confirming);
            if (!committed)
            {
                _positionFailure = true;
                return false;
            }
            if (save != 0) WorldTiming.Saved(_characterId);
            _savedX = x;
            _savedY = y;
            _lastCheckpoint = System.Diagnostics.Stopwatch.GetTimestamp();
            return true;
        }

        // Called with the per-session gate. No legacy disconnect or new lease
        // retry; even an ambiguous admission gets one exact-release attempt.
        private async Task<Result> ReleaseOnceAsync(Guid destination = default)
        {
            _admitted = false;
            // Detach before any slow or ambiguous remote release.
            if (_characterId != 0 && _pendingStart == null) _presence.Leave(_worldId, _characterId, _lease);
            _pendingStart = null;
            if (_lease == Guid.Empty || _releaseAttempted) return _releaseResult;
            // Keep the lease until an in-flight save has committed or rolled back.
            if (_saving != null) await _saving.ConfigureAwait(false);
            if (!_skipFinalCheckpoint && PositionDirty)
                await SavePositionAsync(_liveX, _liveY, CancellationToken.None).ConfigureAwait(false);
            _characterId = 0;
            _releaseAttempted = true;
            try
            {
                _releaseResult = destination != Guid.Empty && !_positionFailure && !_skipFinalCheckpoint
                    ? await _port.TransferReleaseAsync(_accountId, _lease, destination).ConfigureAwait(false)
                    : await _port.ReleaseAsync(_accountId, _lease).ConfigureAwait(false);
                if (_releaseResult == Result.Unspecified) _releaseResult = Result.Unavailable;
            }
            catch (Exception) { _releaseResult = Result.Unavailable; }
            if (_positionFailure && _releaseResult == Result.Success) _releaseResult = Result.Unavailable;
            return _releaseResult;
        }

        private static Result Map(WorldEntryIdentityStatus status) => status switch
        {
            WorldEntryIdentityStatus.Success => Result.Success,
            WorldEntryIdentityStatus.NotFound => Result.NotFound,
            WorldEntryIdentityStatus.Ineligible => Result.Unauthorized,
            WorldEntryIdentityStatus.Ambiguous => Result.Conflict,
            WorldEntryIdentityStatus.InvalidRequest => Result.InvalidRequest,
            _ => Result.Unavailable
        };

        private sealed class TcpLeasePort : IWorldSessionLeasePort
        {
            private readonly ModernTcpConnection _connection;
            private readonly Guid _worldId;
            private readonly ModernWorldPermitAdmission _authority;

            public TcpLeasePort(ModernTcpConnection connection, Guid worldId, ModernWorldPermitAdmission authority)
            {
                _connection = connection ?? throw new ArgumentNullException(nameof(connection));
                _authority = authority ?? throw new ArgumentNullException(nameof(authority));
                if (worldId == Guid.Empty) throw new ArgumentException("World identity is required.", nameof(worldId));
                _worldId = worldId;
            }

            public bool IsReady => _connection.IsConnected && _connection.NegotiatedWorldSessionId > 0;
            public void Disconnect() => _connection.Disconnect();
            public Task<Result> AdmitAsync(long accountId, Guid lease, CancellationToken token) =>
                _authority.AdmitAsync(_connection, _worldId, accountId, lease, token);
            public Task<Result> PulseAsync(long accountId, Guid lease, CancellationToken token) =>
                _authority.PulseAsync(_connection, _worldId, accountId, lease, token);
            public Task<Result> ConfirmCheckpointAsync(long accountId, Guid lease, CancellationToken token) =>
                _authority.ConfirmPositionCheckpointAsync(_connection, _worldId, accountId, lease, token);
            public Task<Result> BindAsync(long accountId, Guid lease, long characterId, CancellationToken token) =>
                _authority.BindCharacterAsync(_connection, _worldId, accountId, lease, characterId, token);
            // The gRPC client applies its existing configured deadline; do not
            // pass the closed socket's canceled admission/heartbeat token.
            public Task<Result> TransferReleaseAsync(long accountId, Guid lease, Guid destination) =>
                _authority.BeginTransferAsync(_connection, _worldId, accountId, lease, destination, CancellationToken.None);

            public Task<Result> ReleaseAsync(long accountId, Guid lease) =>
                _authority.ReleaseAsync(_connection, _worldId, accountId, lease, false, CancellationToken.None);
        }
    }
}
