using NosGm.Cluster.Wire.V1;
using NosGm.Cluster.Contracts.Authentication.Runtime;

namespace NosGm.Authentication.Server.State;

public sealed class ClusterCommunicationState
{
    // Keep the exact registration, not only the numerical channel or reusable World id.
    private sealed record Handoff(WorldRegistration Destination, Guid Id, DateTimeOffset Deadline);

    private sealed class AccountRegistration
    {
        public required long AccountId { get; init; }

        public required int SessionId { get; init; }

        public required string IpAddress { get; init; }

        public Guid? ConnectedWorldId { get; set; }

        public long CharacterId { get; set; }

        public Guid? AdmissionId { get; set; }

        public Handoff Pending { get; set; }

        public DateTimeOffset LastPulse { get; set; }
    }

    private sealed class WorldRegistration
    {
        public required Guid WorldId { get; init; }

        public required string EndpointIp { get; init; }

        public required int EndpointPort { get; init; }

        public required int AccountLimit { get; init; }

        public required string WorldGroup { get; init; }

        public required int ChannelId { get; init; }

        public string? AdmissionOwner { get; init; }
    }

    public sealed class RegisterWorldResult
    {
        public CommunicationResultCode Result { get; init; }

        public int ChannelId { get; init; }
    }

    public sealed class WorldSnapshot
    {
        public Guid WorldId { get; init; }

        public string EndpointIp { get; init; }

        public int EndpointPort { get; init; }

        public int AccountLimit { get; init; }

        public int ConnectedAccounts { get; init; }

        public int ChannelId { get; init; }

        public string WorldGroup { get; init; }
    }

    private readonly Dictionary<long, AccountRegistration> _accounts = new();
    private readonly CommunicationRuntimeOptions _options;
    private readonly object _syncRoot = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<Guid, WorldRegistration> _worlds = new();

    // A leased World ID is a single boot generation, including after a clean stop.
    // Bound history and fail closed instead of evicting fences for delayed calls.
    private const int MaxLeasedGenerations = 65536;
    private static readonly TimeSpan WorldLifetime = TimeSpan.FromSeconds(8);
    private readonly HashSet<Guid> _generations = new();
    private readonly Dictionary<Guid, long> _heartbeats = new();
    private long _oldestPulse;

    public ClusterCommunicationState(
        CommunicationRuntimeOptions options,
        TimeProvider timeProvider)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _timeProvider =
            timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public int AccountCount
    {
        get
        {
            lock (_syncRoot)
            {
                RemoveExpiredAccounts(_timeProvider.GetUtcNow());
                return _accounts.Count;
            }
        }
    }

    public int WorldCount
    {
        get
        {
            lock (_syncRoot)
            {
                ExpireWorlds();
                return _worlds.Count;
            }
        }
    }

    public CommunicationResultCode RegisterAccountLogin(
        long accountId,
        int sessionId,
        string ipAddress)
    {
        lock (_syncRoot)
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();
            RemoveExpiredAccounts(now);

            if (_accounts.TryGetValue(accountId, out AccountRegistration existing))
            {
                if (existing.SessionId == sessionId &&
                    string.Equals(
                        existing.IpAddress,
                        ipAddress,
                        StringComparison.Ordinal))
                {
                    if (existing.Pending == null && !existing.AdmissionId.HasValue)
                        existing.LastPulse = now;
                    return CommunicationResultCode.Success;
                }

                // A replacement login must not steal a live modern lease or a handoff.
                if (existing.Pending != null || existing.AdmissionId.HasValue)
                    return CommunicationResultCode.Conflict;
                _accounts.Remove(accountId);
            }

            if (_accounts.Count >= _options.MaximumAccounts)
            {
                return CommunicationResultCode.CapacityExceeded;
            }

            _accounts.Add(
                accountId,
                new AccountRegistration
                {
                    AccountId = accountId,
                    SessionId = sessionId,
                    IpAddress = ipAddress,
                    LastPulse = now
                });
            return CommunicationResultCode.Success;
        }
    }

    public bool IsAccountSessionRegistered(long accountId, int sessionId)
    {
        lock (_syncRoot)
        {
            RemoveExpiredAccounts(_timeProvider.GetUtcNow());
            return TryGetExactAccount(accountId, sessionId, out _);
        }
    }

    public bool IsLoginPermitted(long accountId, int sessionId)
    {
        lock (_syncRoot)
        {
            RemoveExpiredAccounts(_timeProvider.GetUtcNow());
            return TryGetExactAccount(
                       accountId,
                       sessionId,
                       out AccountRegistration account) &&
                   account.Pending == null && !account.ConnectedWorldId.HasValue;
        }
    }

    public bool IsAccountConnected(long accountId)
    {
        lock (_syncRoot)
        {
            RemoveExpiredAccounts(_timeProvider.GetUtcNow());
            return _accounts.TryGetValue(accountId, out AccountRegistration account) &&
                   account.ConnectedWorldId is Guid id && _worlds.ContainsKey(id);
        }
    }

    public CommunicationResultCode ConnectAccount(
        Guid worldId,
        long accountId,
        int sessionId)
    {
        lock (_syncRoot)
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();
            RemoveExpiredAccounts(now);
            if (!_worlds.ContainsKey(worldId) ||
                !TryGetExactAccount(
                    accountId,
                    sessionId,
                    out AccountRegistration account))
            {
                return CommunicationResultCode.NotFound;
            }

            // The legacy path carries no lease and cannot join a heartbeat-only host.
            if (_heartbeats.ContainsKey(worldId)) return CommunicationResultCode.Conflict;
            if (account.Pending != null || account.AdmissionId.HasValue || (account.ConnectedWorldId.HasValue &&
                account.ConnectedWorldId.Value != worldId))
            {
                return CommunicationResultCode.Conflict;
            }

            account.ConnectedWorldId = worldId;
            account.LastPulse = now;
            return CommunicationResultCode.Success;
        }
    }

    // Login still issues the permit. A transfer binds that permit to one
    // reservation under the same lock as BeginWorldTransfer and admission.
    public AuthenticationTransportResultCode IssueWorldPermit(GameforgeAuthenticationState authentication,
        long accountId, int sessionId, string peer, TimeSpan lifetime)
    {
        lock (_syncRoot)
        {
            ExpireWorlds();
            Guid? scope = null;
            if (TryGetExactAccount(accountId, sessionId, out var account) && account.Pending is { } pending)
            {
                if (!_worlds.TryGetValue(pending.Destination.WorldId, out var target) ||
                    !ReferenceEquals(target, pending.Destination)) return AuthenticationTransportResultCode.NotFoundOrExpired;
                TimeSpan remaining = pending.Deadline - _timeProvider.GetUtcNow();
                if (remaining <= TimeSpan.Zero) return AuthenticationTransportResultCode.NotFoundOrExpired;
                if (remaining < lifetime) lifetime = remaining;
                scope = pending.Id;
            }
            return authentication.TryIssuePermitIdempotent(accountId, sessionId, peer, lifetime, scope);
        }
    }

    // Only the exact selected source can surrender its lease. Retain CharacterId
    // throughout the gap so both legacy and modern duplicate checks still apply.
    public CommunicationResultCode BeginWorldTransfer(Guid worldId, long accountId, int sessionId,
        Guid admissionId, string admissionOwner, Guid destination, GameforgeAuthenticationState authentication)
    {
        if (worldId == Guid.Empty || destination == Guid.Empty || worldId == destination ||
            accountId <= 0 || sessionId <= 0 || admissionId == Guid.Empty ||
            string.IsNullOrWhiteSpace(admissionOwner) || authentication == null)
            return CommunicationResultCode.InvalidRequest;
        lock (_syncRoot)
        {
            var now = _timeProvider.GetUtcNow();
            RemoveExpiredAccounts(now);
            if (!_worlds.TryGetValue(worldId, out var source) || !_worlds.TryGetValue(destination, out var target) ||
                !TryGetExactAccount(accountId, sessionId, out var account))
                return CommunicationResultCode.NotFound;
            if (source.AdmissionOwner != admissionOwner || string.IsNullOrWhiteSpace(target.AdmissionOwner) ||
                source.WorldGroup != target.WorldGroup) return CommunicationResultCode.Unauthorized;
            if (account.ConnectedWorldId != worldId || account.AdmissionId != admissionId || account.CharacterId <= 0)
                return CommunicationResultCode.Conflict;

            authentication.RevokePermit(accountId, sessionId);
            account.Pending = new Handoff(target, Guid.NewGuid(), now.AddSeconds(15));
            account.ConnectedWorldId = null;
            account.AdmissionId = null;
            account.LastPulse = now;
            return CommunicationResultCode.Success;
        }
    }

    // The communication lock covers validation, one-time permit consumption,
    // and connection binding. Permit state never acquires this lock in reverse.
    // No asynchronous work or network call occurs inside the lock.
    public CommunicationResultCode AdmitWorldAccount(Guid worldId, long accountId, int sessionId,
        string peerAddress, Guid admissionId, string admissionOwner, GameforgeAuthenticationState authentication)
    {
        if (worldId == Guid.Empty || accountId <= 0 || sessionId <= 0 || admissionId == Guid.Empty ||
            string.IsNullOrWhiteSpace(peerAddress) || string.IsNullOrWhiteSpace(admissionOwner) || authentication == null)
            return CommunicationResultCode.InvalidRequest;
        lock (_syncRoot)
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();
            RemoveExpiredAccounts(now);
            if (!_worlds.TryGetValue(worldId, out WorldRegistration world) ||
                !TryGetExactAccount(accountId, sessionId, out AccountRegistration account))
                return CommunicationResultCode.NotFound;
            if (!string.Equals(world.AdmissionOwner, admissionOwner, StringComparison.Ordinal))
                return CommunicationResultCode.Unauthorized;
            if (account.ConnectedWorldId.HasValue || account.AdmissionId.HasValue)
                return CommunicationResultCode.Conflict;
            if (account.Pending is { } pending && !ReferenceEquals(pending.Destination, world))
                return CommunicationResultCode.Conflict;
            // Registration IP and permit IP both constrain the modern path.
            // Validate before consuming a permit, including legacy blank-IP permits.
            if (!System.Net.IPAddress.TryParse(account.IpAddress, out var registeredPeer) ||
                !System.Net.IPAddress.TryParse(peerAddress, out var attemptedPeer) ||
                !registeredPeer.Equals(attemptedPeer) ||
                attemptedPeer.Equals(System.Net.IPAddress.Any) ||
                attemptedPeer.Equals(System.Net.IPAddress.IPv6Any) ||
                attemptedPeer.Equals(System.Net.IPAddress.None))
                return CommunicationResultCode.Unauthorized;
            if (_accounts.Values.Count(a => a.ConnectedWorldId == worldId) >= world.AccountLimit)
                return CommunicationResultCode.CapacityExceeded;

            // Preserve the original one-time/peer/expiry policy. An unregistered,
            // occupied or full world never consumes a permit.
            AuthenticationTransportResultCode permit = authentication.TryConsumePermit(
                accountId, sessionId, peerAddress, account.Pending?.Id);
            if (permit != AuthenticationTransportResultCode.Success)
                return permit == AuthenticationTransportResultCode.InvalidRequest
                    ? CommunicationResultCode.InvalidRequest : CommunicationResultCode.NotFound;

            account.ConnectedWorldId = worldId;
            account.Pending = null;
            account.AdmissionId = admissionId;
            account.LastPulse = now;
            return CommunicationResultCode.Success;
        }
    }

    public CommunicationResultCode ReleaseWorldAccount(Guid worldId, long accountId, int sessionId,
        Guid admissionId, string admissionOwner, bool preserveSessionRegistration)
    {
        if (worldId == Guid.Empty || accountId <= 0 || sessionId <= 0 || admissionId == Guid.Empty ||
            string.IsNullOrWhiteSpace(admissionOwner))
            return CommunicationResultCode.InvalidRequest;
        lock (_syncRoot)
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();
            RemoveExpiredAccounts(now);
            if (!_worlds.TryGetValue(worldId, out WorldRegistration world) ||
                !TryGetExactAccount(accountId, sessionId, out AccountRegistration account))
                return CommunicationResultCode.NotFound;
            if (!string.Equals(world.AdmissionOwner, admissionOwner, StringComparison.Ordinal))
                return CommunicationResultCode.Unauthorized;
            if (account.ConnectedWorldId != worldId || account.AdmissionId != admissionId)
                return CommunicationResultCode.Conflict;
            if (preserveSessionRegistration)
            {
                account.CharacterId = 0;
                account.ConnectedWorldId = null;
                account.AdmissionId = null;
                account.LastPulse = now;
            }
            else
            {
                _accounts.Remove(accountId);
            }
            return CommunicationResultCode.Success;
        }
    }

    public CommunicationResultCode PulseWorldAdmission(Guid worldId, long accountId, int sessionId,
        Guid admissionId, string admissionOwner) =>
        UpdateWorldAdmission(worldId, accountId, sessionId, admissionId, admissionOwner, null);

    // Character ownership must already have been resolved from trusted World
    // persistence. This reserves the identity in authority state, not routing
    // callbacks or authorizing gameplay. Reselection requires exact release and
    // a fresh admission; an older delayed bind cannot replace the selection.
    public CommunicationResultCode BindWorldAdmissionCharacter(Guid worldId, long accountId, int sessionId,
        Guid admissionId, string admissionOwner, long characterId) =>
        UpdateWorldAdmission(worldId, accountId, sessionId, admissionId, admissionOwner, characterId);

    private CommunicationResultCode UpdateWorldAdmission(Guid worldId, long accountId, int sessionId,
        Guid admissionId, string admissionOwner, long? characterId)
    {
        if (worldId == Guid.Empty || accountId <= 0 || sessionId <= 0 || admissionId == Guid.Empty ||
            string.IsNullOrWhiteSpace(admissionOwner) || (characterId.HasValue && characterId.Value <= 0))
            return CommunicationResultCode.InvalidRequest;
        lock (_syncRoot)
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();
            RemoveExpiredAccounts(now);
            if (!_worlds.TryGetValue(worldId, out WorldRegistration world) ||
                !TryGetExactAccount(accountId, sessionId, out AccountRegistration account))
                return CommunicationResultCode.NotFound;
            if (!string.Equals(world.AdmissionOwner, admissionOwner, StringComparison.Ordinal))
                return CommunicationResultCode.Unauthorized;
            if (account.ConnectedWorldId != worldId || account.AdmissionId != admissionId)
                return CommunicationResultCode.Conflict;
            if (characterId.HasValue)
            {
                long selected = characterId.Value;
                if ((account.CharacterId != 0 && account.CharacterId != selected) ||
                    _accounts.Values.Any(candidate =>
                        candidate.AccountId != accountId && candidate.CharacterId == selected))
                    return CommunicationResultCode.Conflict;
                account.CharacterId = selected;
            }
            account.LastPulse = now;
            return CommunicationResultCode.Success;
        }
    }

    public CommunicationResultCode DisconnectAccount(
        long accountId,
        int sessionId,
        bool preserveSessionRegistration)
    {
        lock (_syncRoot)
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();
            RemoveExpiredAccounts(now);
            if (!_accounts.TryGetValue(
                    accountId,
                    out AccountRegistration account))
            {
                return CommunicationResultCode.NotFound;
            }

            // Modern admissions require their exact lease for release.
            if (account.Pending != null || account.AdmissionId.HasValue || (sessionId > 0 && account.SessionId != sessionId))
            {
                return CommunicationResultCode.Conflict;
            }

            if (preserveSessionRegistration)
            {
                account.CharacterId = 0;
                account.ConnectedWorldId = null;
                account.LastPulse = now;
                return CommunicationResultCode.Success;
            }

            _accounts.Remove(accountId);
            return CommunicationResultCode.Success;
        }
    }

    public CommunicationResultCode PulseAccount(long accountId, int sessionId)
    {
        lock (_syncRoot)
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();
            RemoveExpiredAccounts(now);
            if (!TryGetExactAccount(
                    accountId,
                    sessionId,
                    out AccountRegistration account))
            {
                return CommunicationResultCode.NotFound;
            }

            if (account.Pending != null || account.AdmissionId.HasValue) return CommunicationResultCode.Conflict;
            account.LastPulse = now;
            return CommunicationResultCode.Success;
        }
    }

    public CommunicationResultCode ConnectCharacter(
        Guid worldId,
        long accountId,
        int sessionId,
        long characterId)
    {
        lock (_syncRoot)
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();
            RemoveExpiredAccounts(now);
            if (!TryGetExactAccount(
                    accountId,
                    sessionId,
                    out AccountRegistration account) ||
                account.ConnectedWorldId != worldId ||
                !_worlds.ContainsKey(worldId))
            {
                return CommunicationResultCode.NotFound;
            }

            if (account.AdmissionId.HasValue) return CommunicationResultCode.Conflict;
            if (_accounts.Values.Any(candidate =>
                    candidate.AccountId != accountId &&
                    candidate.CharacterId == characterId))
            {
                return CommunicationResultCode.Conflict;
            }

            account.CharacterId = characterId;
            account.LastPulse = now;
            return CommunicationResultCode.Success;
        }
    }

    public CommunicationResultCode DisconnectCharacter(
        Guid worldId,
        long accountId,
        int sessionId,
        long characterId)
    {
        lock (_syncRoot)
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();
            RemoveExpiredAccounts(now);
            if (!TryGetExactAccount(
                    accountId,
                    sessionId,
                    out AccountRegistration account) ||
                account.ConnectedWorldId != worldId ||
                account.CharacterId != characterId)
            {
                return CommunicationResultCode.NotFound;
            }

            if (account.AdmissionId.HasValue) return CommunicationResultCode.Conflict;
            account.CharacterId = 0;
            account.ConnectedWorldId = null;
            account.LastPulse = now;
            return CommunicationResultCode.Success;
        }
    }

    public RegisterWorldResult RegisterWorldServer(Guid worldId, string endpointIp,
        int endpointPort, int accountLimit, string worldGroup) =>
        RegisterWorldServer(worldId, endpointIp, endpointPort, accountLimit, worldGroup, null);

    public RegisterWorldResult RegisterWorldServer(
        Guid worldId,
        string endpointIp,
        int endpointPort,
        int accountLimit,
        string worldGroup,
        string? admissionOwner,
        bool leased = false)
    {
        lock (_syncRoot)
        {
            ExpireWorlds();
            if (leased && (worldId == Guid.Empty || string.IsNullOrWhiteSpace(admissionOwner)))
                return new RegisterWorldResult { Result = CommunicationResultCode.InvalidRequest };
            if (_worlds.TryGetValue(worldId, out WorldRegistration existing))
            {
                // Even an exact registration retry is not a heartbeat.
                bool sameRegistration =
                    leased == _heartbeats.ContainsKey(worldId) &&
                    (!leased || existing.AdmissionOwner == admissionOwner) &&
                    string.Equals(
                        existing.EndpointIp,
                        endpointIp,
                        StringComparison.Ordinal) &&
                    existing.EndpointPort == endpointPort &&
                    existing.AccountLimit == accountLimit &&
                    string.Equals(
                        existing.WorldGroup,
                        worldGroup,
                        StringComparison.Ordinal);
                return new RegisterWorldResult
                {
                    Result = sameRegistration
                        ? CommunicationResultCode.Success
                        : CommunicationResultCode.Conflict,
                    ChannelId = sameRegistration ? existing.ChannelId : 0
                };
            }

            if (_generations.Contains(worldId) || _worlds.Values.Any(w =>
                (leased || _heartbeats.ContainsKey(w.WorldId)) &&
                w.EndpointPort == endpointPort && w.EndpointIp == endpointIp))
                return new RegisterWorldResult { Result = CommunicationResultCode.Conflict };
            if (_worlds.Count >= _options.MaximumWorlds || (leased && _generations.Count >= MaxLeasedGenerations))
            {
                return new RegisterWorldResult
                {
                    Result = CommunicationResultCode.CapacityExceeded
                };
            }

            int channelId = endpointPort == _options.GlacernonPort
                ? CommunicationRuntimeOptions.GlacernonChannelId
                : FindAvailableChannel(worldGroup);
            if (channelId <= 0)
            {
                return new RegisterWorldResult
                {
                    Result = CommunicationResultCode.CapacityExceeded
                };
            }

            if (leased)
            {
                long stamp = _timeProvider.GetTimestamp();
                if (_heartbeats.Count == 0) _oldestPulse = stamp;
                _heartbeats.Add(worldId, stamp);
                _generations.Add(worldId);
            }
            _worlds.Add(
                worldId,
                new WorldRegistration
                {
                    WorldId = worldId,
                    EndpointIp = endpointIp,
                    EndpointPort = endpointPort,
                    AccountLimit = accountLimit,
                    WorldGroup = worldGroup,
                    ChannelId = channelId,
                    AdmissionOwner = admissionOwner
                });
            return new RegisterWorldResult
            {
                Result = CommunicationResultCode.Success,
                ChannelId = channelId
            };
        }
    }

    public CommunicationResultCode PulseWorldServer(Guid worldId, string admissionOwner)
    {
        lock (_syncRoot)
        {
            long now = _timeProvider.GetTimestamp();
            ExpireWorlds(now);
            if (!_heartbeats.ContainsKey(worldId)) return CommunicationResultCode.NotFound;
            if (_worlds[worldId].AdmissionOwner != admissionOwner) return CommunicationResultCode.Unauthorized;
            _heartbeats[worldId] = now;
            return CommunicationResultCode.Success;
        }
    }

    // Both the timer and authority operations enforce the inclusive deadline.
    // Keep existing session and in-flight transfer fences until their own TTLs.
    // An absent World cannot pulse, save, release or admit against those records.
    internal void SweepWorlds()
    {
        lock (_syncRoot) ExpireWorlds();
    }

    private void ExpireWorlds()
    {
        if (_heartbeats.Count != 0) ExpireWorlds(_timeProvider.GetTimestamp());
    }

    private void ExpireWorlds(long now)
    {
        if (_heartbeats.Count == 0 || _timeProvider.GetElapsedTime(_oldestPulse, now) < WorldLifetime)
            return;
        _oldestPulse = now;
        foreach (var pair in _heartbeats)
        {
            if (_timeProvider.GetElapsedTime(pair.Value, now) >= WorldLifetime)
            {
                // Dictionary.Remove during enumeration is supported on modern .NET.
                _heartbeats.Remove(pair.Key);
                _worlds.Remove(pair.Key);
            }
            else if (pair.Value < _oldestPulse) _oldestPulse = pair.Value;
        }
    }

    public CommunicationResultCode UnregisterWorldServer(Guid worldId, string admissionOwner = null)
    {
        lock (_syncRoot)
        {
            ExpireWorlds();
            if (!_worlds.TryGetValue(worldId, out WorldRegistration world))
                return CommunicationResultCode.NotFound;
            if (_heartbeats.ContainsKey(worldId))
            {
                if (world.AdmissionOwner != admissionOwner) return CommunicationResultCode.Unauthorized;
                _heartbeats.Remove(worldId);
                _worlds.Remove(worldId);
                return CommunicationResultCode.Success;
            }
            // Do not let a different World instance tear down an active
            // modern lease. Keep legacy-only registrations compatible.
            if (_accounts.Values.Any(a => (a.ConnectedWorldId == worldId && a.AdmissionId.HasValue) ||
                    ReferenceEquals(a.Pending?.Destination, world)) &&
                !string.Equals(world.AdmissionOwner, admissionOwner, StringComparison.Ordinal))
                return CommunicationResultCode.Unauthorized;
            _worlds.Remove(worldId);

            DateTimeOffset now = _timeProvider.GetUtcNow();
            foreach (AccountRegistration account in _accounts.Values)
            {
                if (account.ConnectedWorldId == worldId)
                {
                    account.CharacterId = 0;
                    account.ConnectedWorldId = null;
                    account.AdmissionId = null;
                    account.LastPulse = now;
                }
            }

            return CommunicationResultCode.Success;
        }
    }

    public IReadOnlyList<WorldSnapshot> ListVisibleWorldServers()
    {
        lock (_syncRoot)
        {
            RemoveExpiredAccounts(_timeProvider.GetUtcNow());
            return _worlds.Values
                .Where(world =>
                    world.ChannelId !=
                    CommunicationRuntimeOptions.GlacernonChannelId)
                .OrderBy(world => world.WorldGroup, StringComparer.Ordinal)
                .ThenBy(world => world.ChannelId)
                .Select(world => new WorldSnapshot
                {
                    WorldId = world.WorldId,
                    EndpointIp = world.EndpointIp,
                    EndpointPort = world.EndpointPort,
                    AccountLimit = world.AccountLimit,
                    ConnectedAccounts = _accounts.Values.Count(account =>
                        account.ConnectedWorldId == world.WorldId),
                    ChannelId = world.ChannelId,
                    WorldGroup = world.WorldGroup
                })
                .ToArray();
        }
    }

    private int FindAvailableChannel(string worldGroup)
    {
        var usedChannels = _worlds.Values
            .Where(world =>
                world.ChannelId !=
                    CommunicationRuntimeOptions.GlacernonChannelId &&
                string.Equals(
                    world.WorldGroup,
                    worldGroup,
                    StringComparison.Ordinal))
            .Select(world => world.ChannelId)
            .ToHashSet();
        for (int channelId = 1;
             channelId <= CommunicationRuntimeOptions.MaximumChannelsPerGroup;
             channelId++)
        {
            if (!usedChannels.Contains(channelId))
            {
                return channelId;
            }
        }

        return 0;
    }

    private void RemoveExpiredAccounts(DateTimeOffset now)
    {
        ExpireWorlds();
        DateTimeOffset threshold =
            now.AddSeconds(-_options.SessionTtlSeconds);
        long[] expired = _accounts
            .Where(pair => pair.Value.LastPulse <= threshold || pair.Value.Pending?.Deadline <= now)
            .Select(pair => pair.Key)
            .ToArray();
        foreach (long accountId in expired)
        {
            _accounts.Remove(accountId);
        }
    }

    private bool TryGetExactAccount(
        long accountId,
        int sessionId,
        out AccountRegistration account)
    {
        return _accounts.TryGetValue(accountId, out account) &&
               account.SessionId == sessionId;
    }
}
