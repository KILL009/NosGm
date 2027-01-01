using System;
using System.Threading;
using System.Threading.Channels;
using System.Globalization;
using System.Threading.Tasks;
using NosGm.Core.Networking.Modern;
using NosGm.DAL;
using NosGm.PathFinder;
using NosGm.Master.Library.Client;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;

namespace NosGm.World.Runtime
{
    // Opt in only for maps with mutual visibility. A per-connection host
    // encoder returns one complete wire batch, including protocol framing.
    // Initial lists peers only. Enter/Leave contain exactly one peer.
    public interface IModernWorldMapEncoder
    {
        ReadOnlyMemory<byte> EncodeMapUpdate(WorldMapUpdate update);
    }

    // Explicit opt-in for server-owned navigation entity batches on the same
    // ordered map feed. The trusted host owns one runtime per base map.
    public interface IModernWorldEntityPolicy : IModernWorldMapEncoder
    {
        // Some encoders omit navigation state changes with no visible delta.
        bool SuppressUnchangedEntities => false;
        WorldMapEntityRuntime ResolveEntityRuntime(WorldMapDefinition map);
    }

    // Combat is an additional, explicit wire opt-in. This marker only
    // enables the ordered combat projection, never client attack commands.
    public interface IModernWorldCombatPolicy : IModernWorldEntityPolicy { }

    // Only hosts with an explicit command policy may dispatch combat input.
    public interface IModernCombatInput : IModernWorldCombatPolicy
    {
        bool TryAttack(string orderedFrame);
    }

    public interface IModernChatInput
    {
        ValueTask<bool> ChatAsync(string frame, CancellationToken token);
    }

    public interface IModernInventoryInput
    {
        ValueTask<bool> InventoryAsync(ModernTcpConnection connection, string frame, CancellationToken token);
    }

    // Evaluated on the movement worker for every step. The host must
    // supply a thread-safe, authoritative speed and return zero when frozen.
    public interface IModernWorldMovementPolicy : IModernWorldMapEncoder
    {
        byte MovementSpeed { get; }
    }

    internal readonly record struct WorldWalkTarget(short X, short Y)
    {
        internal long Queued { get; init; }
        internal static bool TryParse(string frame, out WorldWalkTarget target)
        {
            target = default;
            if (string.IsNullOrEmpty(frame) || frame.Length > 48) return false;
            // The ingress already verified the ordered packet sequence.
            var fields = frame.Split(' ');
            static bool Number(string field, out short value) =>
                short.TryParse(field, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
            if (fields.Length != 6 || fields[1] != "walk" ||
                !ushort.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out _) ||
                !Number(fields[2], out var x) || !Number(fields[3], out var y) ||
                !Number(fields[4], out _) || !Number(fields[5], out _)) return false;
            target = new(x, y);
            return true;
        }
    }

    // Optional host extension. Return null for ordinary selection. Extract the command
    // only after validating the ordered frame and enforcing host packet policy.
    public interface IModernJobCreationPolicy
    {
        string ReadJobCommand(ModernTcpConnection connection, string orderedFrame);
        JobStarter ResolveStarter(NosGm.Domain.ClassType target);
        ValueTask CreationCompletedAsync(ModernTcpConnection connection, CreationStatus status,
            byte slot, CancellationToken token);
    }

    // Opt-in gate for hosts that separate selection from entering the map.
    public interface IModernWorldGameStart
    {
        bool AcceptStart(string packet);
        ValueTask InitializeAsync(ModernTcpConnection connection, WorldCharacterBootstrap character,
            CancellationToken token);
    }

    public enum WorldEntryAction { Reject, NeedMore, Admit }

    public readonly record struct WorldEntryDecision(WorldEntryAction Action, string CanonicalAccountName = null);

    /// <summary>
    /// Trusted per-connection application policy, not a protocol parser supplied
    /// by this pilot. Implement the complete authorized entry exchange, canonical
    /// name/region resolution, mode, IP, configuration and packet policy here.
    /// All callbacks must honor cancellation. No default implementation.
    /// Character reservation is NOT gameplay authorization.
    /// </summary>
    public interface IModernWorldAdmissionPolicy
    {
        IModernWorldGameStart GameStart => null;
        ValueTask<bool> AcceptParameterAsync(ModernTcpConnection connection, int sessionId,
            ushort initialPacketId, CancellationToken token);
        ValueTask<WorldEntryDecision> ReadEntryAsync(ModernTcpConnection connection, string orderedFrame,
            CancellationToken token);
        ValueTask AccountReadyAsync(ModernTcpConnection connection, long accountId, CancellationToken token);
        ValueTask<byte?> ReadCharacterSlotAsync(ModernTcpConnection connection, string orderedFrame,
            CancellationToken token);
        ValueTask CharacterPreparedAsync(ModernTcpConnection connection, WorldCharacterBootstrap bootstrap,
            CancellationToken token);
        ValueTask ClosedAsync(ModernTcpConnection connection, TcpCloseReason reason, Result releaseResult);
    }

    /// <summary>Explicit host operational limits, not client/gameplay values.
    /// The configured authority TTL must be supplied by the trusted host.</summary>
    public sealed class WorldAdmissionIngressOptions
    {
        public int MaximumEntryFrames { get; }
        public TimeSpan EntryTimeout { get; }
        public TimeSpan HeartbeatInterval { get; }

        public WorldAdmissionIngressOptions(int maximumEntryFrames, TimeSpan entryTimeout,
            TimeSpan heartbeatInterval, TimeSpan authoritySessionTtl)
        {
            if (maximumEntryFrames <= 0) throw new ArgumentOutOfRangeException(nameof(maximumEntryFrames));
            if (!ValidDelay(entryTimeout)) throw new ArgumentOutOfRangeException(nameof(entryTimeout));
            if (!ValidDelay(authoritySessionTtl)) throw new ArgumentOutOfRangeException(nameof(authoritySessionTtl));
            if (!ValidDelay(heartbeatInterval) || heartbeatInterval.Ticks > authoritySessionTtl.Ticks / 2)
                throw new ArgumentOutOfRangeException(nameof(heartbeatInterval));
            MaximumEntryFrames = maximumEntryFrames;
            EntryTimeout = entryTimeout;
            HeartbeatInterval = heartbeatInterval;
        }

        private static bool ValidDelay(TimeSpan value) =>
            value.TotalMilliseconds >= 1 && value.TotalMilliseconds <= int.MaxValue;
    }

    /// <summary>
    /// Connect the real ordered World ingress to the exact-lease coordinator.
    /// One instance and one trusted policy per connection. Only opt-in loopback
    /// admission/selection is supported; after reservation no gameplay packet
    /// is dispatched. Existing production listener and protocol stay unchanged.
    /// </summary>
    internal sealed class ModernWorldAdmissionIngress : IModernWorldIngress
    {
        private const int Negotiating = 0, Collecting = 1, AccountReady = 2, Reserved = 3, Closing = 4, AwaitStart = 5;
        private WorldCharacterBootstrap _selected;
        private Task _startTimer = Task.CompletedTask;
        private readonly ModernTcpConnection _connection;
        private readonly ModernWorldSessionAdmission _admission;
        private readonly IModernWorldAdmissionPolicy _policy;
        private readonly WorldAdmissionIngressOptions _options;
        private readonly CancellationTokenSource _stop = new();
        private readonly CancellationTokenSource _entryDone = new();
        private Task _entryTimer = Task.CompletedTask;
        private Channel<WorldWalkTarget> _targets;
        private Task _movement = Task.CompletedTask;
        private Task _mapWriter = Task.CompletedTask;
        private Task _heartbeat = Task.CompletedTask;
        private int _stage, _entryFrames, _closed;

        internal ModernWorldAdmissionIngress(ModernTcpConnection connection, ModernWorldSessionAdmission admission,
            IModernWorldAdmissionPolicy policy, WorldAdmissionIngressOptions options)
        {
            _connection = connection ?? throw new ArgumentNullException(nameof(connection));
            _admission = admission ?? throw new ArgumentNullException(nameof(admission));
            _policy = policy ?? throw new ArgumentNullException(nameof(policy));
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        private bool Live(int stage, CancellationToken token) =>
            Volatile.Read(ref _stage) == stage && _connection.IsConnected && !token.IsCancellationRequested;

        public async ValueTask<bool> OnParameterAsync(ModernTcpConnection connection, int sessionId,
            ushort initialPacketId, CancellationToken token)
        {
            if (!ReferenceEquals(connection, _connection) || sessionId <= 0 || !connection.IsConnected ||
                token.IsCancellationRequested ||
                Interlocked.CompareExchange(ref _stage, Collecting, Negotiating) != Negotiating)
                return false;
            // Unlike the initial transport handshake timeout, this bound covers
            // the complete application entry and its asynchronous admission.
            _entryTimer = ExpireEntryAsync();
            return await _policy.AcceptParameterAsync(connection, sessionId, initialPacketId, token)
                .ConfigureAwait(false) && Live(Collecting, token);
        }

        public async ValueTask OnPacketAsync(ModernTcpConnection connection, string packet, CancellationToken token)
        {
            if (!ReferenceEquals(connection, _connection) || connection.NegotiatedWorldSessionId <= 0 ||
                !connection.IsConnected || token.IsCancellationRequested)
            {
                Disconnect();
                return;
            }

            if (Live(Collecting, token))
            {
                if (++_entryFrames > _options.MaximumEntryFrames) { Disconnect(); return; }
                var decision = await _policy.ReadEntryAsync(connection, packet, token).ConfigureAwait(false);
                if (!Live(Collecting, token)) { Disconnect(); return; }
                if (decision.Action == WorldEntryAction.NeedMore)
                {
                    if (_entryFrames == _options.MaximumEntryFrames) Disconnect();
                    return;
                }
                if (decision.Action != WorldEntryAction.Admit || string.IsNullOrWhiteSpace(decision.CanonicalAccountName))
                {
                    Disconnect();
                    return;
                }

                var result = await _admission.AdmitAsync(decision.CanonicalAccountName, token).ConfigureAwait(false);
                if (result.Status != Result.Success || !Live(Collecting, token) ||
                    Interlocked.CompareExchange(ref _stage, AccountReady, Collecting) != Collecting)
                {
                    Disconnect();
                    return;
                }
                _entryDone.Cancel();
                if (!Live(AccountReady, token)) { Disconnect(); return; }
                _heartbeat = HeartbeatAsync();
                await _policy.AccountReadyAsync(connection, result.AccountId, token).ConfigureAwait(false);
                if (!Live(AccountReady, token)) Disconnect();
                return;
            }

            if (Live(AccountReady, token))
            {
                if (_policy is IModernJobCreationPolicy jobs &&
                    jobs.ReadJobCommand(connection, packet) is string command)
                {
                    if (!JobCreation.TryParse(command, out var request)) { Disconnect(); return; }
                    var starter = jobs.ResolveStarter(request.Target);
                    if (!Live(AccountReady, token)) { Disconnect(); return; }
                    var status = await _admission.CreateJobAsync(request, starter, token).ConfigureAwait(false);
                    if (!Live(AccountReady, token) || status == CreationStatus.Unavailable) { Disconnect(); return; }
                    await jobs.CreationCompletedAsync(connection, status, request.Slot, token).ConfigureAwait(false);
                    if (!Live(AccountReady, token)) Disconnect();
                    return;
                }
                byte? slot = await _policy.ReadCharacterSlotAsync(connection, packet, token).ConfigureAwait(false);
                if (!slot.HasValue || !Live(AccountReady, token)) { Disconnect(); return; }
                bool deferred = _policy.GameStart != null;
                var result = await _admission.SelectCharacterAsync(slot.Value, token, deferred).ConfigureAwait(false);
                if (result.Status != Result.Success || result.Bootstrap == null || !Live(AccountReady, token) ||
                    Interlocked.CompareExchange(ref _stage, Reserved, AccountReady) != AccountReady)
                {
                    Disconnect();
                    return;
                }
                if (!Live(Reserved, token)) { Disconnect(); return; }
                await _policy.CharacterPreparedAsync(connection, result.Bootstrap, token)
                    .ConfigureAwait(false);
                if (!Live(Reserved, token)) { Disconnect(); return; }
                if (deferred)
                {
                    if (_policy is not IModernWorldMapEncoder ||
                        Interlocked.CompareExchange(ref _stage, AwaitStart, Reserved) != Reserved)
                    {
                        Disconnect();
                        return;
                    }
                    _selected = result.Bootstrap;
                    _startTimer = ExpireStartAsync();
                    return;
                }
                await EnterMapAsync(result.Bootstrap, token).ConfigureAwait(false);
                return;
            }

            if (Live(AwaitStart, token))
            {
                if (!_policy.GameStart.AcceptStart(packet) ||
                    Interlocked.CompareExchange(ref _stage, Reserved, AwaitStart) != AwaitStart)
                {
                    Disconnect();
                    return;
                }
                var selected = _selected;
                _selected = null;
                await EnterMapAsync(selected, token).ConfigureAwait(false);
                return;
            }

            if (Live(Reserved, token) && _targets != null &&
                WorldWalkTarget.TryParse(packet, out var target) && _targets.Writer.TryWrite(target with { Queued = WorldTiming.Now() })) return;

            if (Live(Reserved, token) && _targets != null && _policy is IModernCombatInput combat &&
                packet.Length <= 48 && combat.TryAttack(packet)) return;

            int split = packet.IndexOf(' ');
            if (Live(Reserved, token) && _targets != null && _policy is IModernChatInput chat &&
                packet.Length <= 128 && split > 0 &&
                packet.AsSpan(split + 1).StartsWith("lab_chat ", StringComparison.Ordinal) &&
                await chat.ChatAsync(packet, token).ConfigureAwait(false)) return;

            if (Live(Reserved, token) && _targets != null && _policy is IModernInventoryInput inventory &&
                packet.Length <= 64 && await inventory.InventoryAsync(connection, packet, token).ConfigureAwait(false)) return;

            // Reservation is not gameplay readiness. No packet can fall through
            // to an unported handler or implicitly change a selected character.
            Disconnect();
        }

        private async Task ExpireStartAsync()
        {
            try
            {
                await Task.Delay(_options.EntryTimeout, _stop.Token).ConfigureAwait(false);
                if (Interlocked.CompareExchange(ref _stage, Closing, AwaitStart) == AwaitStart)
                    _connection.Disconnect();
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        }

        private async Task EnterMapAsync(WorldCharacterBootstrap character, CancellationToken token)
        {
            if (_policy is IModernWorldMapEncoder encoder)
            {
                var entities = (encoder as IModernWorldEntityPolicy)?.ResolveEntityRuntime(character.Map);
                if (encoder is IModernWorldEntityPolicy && entities == null) { Disconnect(); return; }
                var reader = await _admission.SubscribeMapAsync(token, entities, character, encoder is IModernWorldCombatPolicy).ConfigureAwait(false);
                if (reader == null || !Live(Reserved, token)) { Disconnect(); return; }
                if (_policy.GameStart is { } start)
                {
                    await start.InitializeAsync(_connection, character, token).ConfigureAwait(false);
                    if (!Live(Reserved, token)) { Disconnect(); return; }
                }
                _mapWriter = PumpMapAsync(reader, encoder, _stop.Token);
                if (encoder is IModernWorldMovementPolicy movement)
                {
                    _targets = Channel.CreateBounded<WorldWalkTarget>(new BoundedChannelOptions(1)
                    {
                        SingleReader = true, SingleWriter = true,
                        FullMode = BoundedChannelFullMode.DropOldest
                    });
                    _movement = WalkAsync(_targets.Reader, movement, character.Map, _stop.Token);
                }
            }
        }

        private async Task WalkAsync(ChannelReader<WorldWalkTarget> reader, IModernWorldMovementPolicy policy,
            WorldMapDefinition map, CancellationToken token)
        {
            try
            {
                while (await reader.WaitToReadAsync(token).ConfigureAwait(false))
                {
                    if (!reader.TryRead(out var target)) continue;
                    while (Live(Reserved, token))
                    {
                        WorldTiming.End(WorldTiming.Stage.InputQueue, target.Queued);
                        byte speed = policy.MovementSpeed;
                        bool more = false;
                        var route = speed == 0 ? null :
                            await _admission.PlanRouteAsync(map, target.X, target.Y, token).ConfigureAwait(false);
                        if (route is { Status: RouteStatus.Found } found)
                        {
                            // Advance along a single plan until retargeting, failure, or arrival.
                            for (int n = 0; n < found.Steps.Count && Live(Reserved, token); n++)
                            {
                                speed = policy.MovementSpeed;
                                var next = found.Steps[n];
                                var advanced = await _admission.StepAsync(map, next.X, next.Y, speed != 0, token)
                                    .ConfigureAwait(false);
                                await Task.Delay(Math.Max(25, 200 - 5 * speed), token).ConfigureAwait(false);
                                if (reader.TryRead(out var replacement))
                                {
                                    target = replacement;
                                    more = true;
                                    break;
                                }
                                if (!advanced) break;
                            }
                            // Identical destinations must still pay the cooldown.
                            if (found.Steps.Count == 0)
                                await Task.Delay(Math.Max(25, 200 - 5 * speed), token).ConfigureAwait(false);
                        }
                        else
                        {
                            await _admission.StepAsync(map, target.X, target.Y, false, token).ConfigureAwait(false);
                            await Task.Delay(Math.Max(25, 200 - 5 * speed), token).ConfigureAwait(false);
                        }

                        if (reader.TryRead(out var latest))
                        {
                            target = latest;
                            more = true;
                        }
                        if (!more) break;
                    }
                    if (!Live(Reserved, token)) return;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception) { Disconnect(); }
        }

        private async Task PumpMapAsync(System.Threading.Channels.ChannelReader<WorldMapUpdate> reader,
            IModernWorldMapEncoder encoder, CancellationToken token)
        {
            try
            {
                await foreach (var update in reader.ReadAllAsync(token).ConfigureAwait(false))
                {
                    if (!Live(Reserved, token)) return;
                    WorldTiming.End(WorldTiming.Stage.FeedQueue, update.Queued);
                    long encodeStart = WorldTiming.Now();
                    var bytes = encoder.EncodeMapUpdate(update);
                    WorldTiming.End(WorldTiming.Stage.Encode, encodeStart);
                    if (!Live(Reserved, token)) return;
                    if (bytes.IsEmpty && update.Change == WorldMapChange.Entities &&
                        update.Entities?.Change == WorldEntityChange.Upsert &&
                        encoder is IModernWorldEntityPolicy { SuppressUnchangedEntities: true }) continue;
                    // A private stat change may have no public representation.
                    if (bytes.IsEmpty && update.Change == WorldMapChange.Combat &&
                        encoder is IModernCombatInput) continue;
                    if (bytes.IsEmpty || _connection.TryQueue(bytes) != TcpQueueResult.Queued) break;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception) { /* Fail closed on encoder or feed failure. */ }
            if (!token.IsCancellationRequested) Disconnect();
        }

        private async Task ExpireEntryAsync()
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, _entryDone.Token);
            try
            {
                await Task.Delay(_options.EntryTimeout, linked.Token).ConfigureAwait(false);
                if (Interlocked.CompareExchange(ref _stage, Closing, Collecting) == Collecting)
                    _connection.Disconnect();
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
        }

        private async Task HeartbeatAsync()
        {
            try
            {
                using var timer = new PeriodicTimer(_options.HeartbeatInterval);
                while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
                {
                    int stage = Volatile.Read(ref _stage);
                    if ((stage != AccountReady && stage != Reserved && stage != AwaitStart) || !_connection.IsConnected) return;
                    if (await _admission.PulseAsync(_stop.Token).ConfigureAwait(false) != Result.Success)
                    {
                        Disconnect();
                        return;
                    }
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (Exception) { Disconnect(); } // Never report raw packet/RPC data.
        }

        private void Disconnect()
        {
            Interlocked.Exchange(ref _stage, Closing);
            _connection.Disconnect();
        }

        public async ValueTask OnClosedAsync(ModernTcpConnection connection, TcpCloseReason reason)
        {
            if (!ReferenceEquals(connection, _connection) || Interlocked.Exchange(ref _closed, 1) != 0) return;
            Interlocked.Exchange(ref _stage, Closing);
            try
            {
                // Stop scheduling before exact release. The coordinator handles
                // active RPCs and never reuses the canceled connection token.
                try { _stop.Cancel(); }
                catch (AggregateException) { /* Cleanup must still run. */ }
                var release = await _admission.CloseAsync().ConfigureAwait(false);
                await Task.WhenAll(_entryTimer, _startTimer, _heartbeat, _mapWriter, _movement).ConfigureAwait(false);
                await _policy.ClosedAsync(connection, reason, release).ConfigureAwait(false);
            }
            finally
            {
                _entryDone.Dispose();
                _stop.Dispose();
            }
        }
    }

    /// <summary>Factory for the existing loopback ModernTcpServer session
    /// callback. Shared authority and persistence are owned by the host and
    /// drained after server stop. A fresh policy is mandatory for each socket.</summary>
    public static class ModernWorldAdmissionSessions
    {
        public static IModernTcpSession Create(ModernTcpConnection connection, Guid worldId,
            RuntimePersistenceScope persistence, ModernWorldPermitAdmission authority,
            IModernWorldAdmissionPolicy policy, WorldAdmissionIngressOptions options) =>
            Create(connection, worldId, persistence, authority, policy, options, out _);

        public static IModernTcpSession Create(ModernTcpConnection connection, Guid worldId,
            RuntimePersistenceScope persistence, ModernWorldPermitAdmission authority,
            IModernWorldAdmissionPolicy policy, WorldAdmissionIngressOptions options,
            out ModernWorldSessionAdmission admission)
        {
            admission = new ModernWorldSessionAdmission(connection, worldId, persistence, authority);
            return new ModernWorldIngressSession(new ModernWorldAdmissionIngress(connection, admission, policy, options));
        }
    }
}
