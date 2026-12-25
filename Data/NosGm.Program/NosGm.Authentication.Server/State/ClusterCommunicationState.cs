using NosGm.Cluster.Wire.V1;
using NosGm.Cluster.Contracts.Authentication.Runtime;

namespace NosGm.Authentication.Server.State;

public sealed class ClusterCommunicationState
{
    private sealed class AccountRegistration
    {
        public required long AccountId { get; init; }

        public required int SessionId { get; init; }

        public required string IpAddress { get; init; }

        public Guid? ConnectedWorldId { get; set; }

        public long CharacterId { get; set; }

        public Guid? AdmissionId { get; set; }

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
                    existing.LastPulse = now;
                    return CommunicationResultCode.Success;
                }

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
                   !account.ConnectedWorldId.HasValue;
        }
    }

    public bool IsAccountConnected(long accountId)
    {
        lock (_syncRoot)
        {
            RemoveExpiredAccounts(_timeProvider.GetUtcNow());
            return _accounts.TryGetValue(accountId, out AccountRegistration account) &&
                   account.ConnectedWorldId.HasValue;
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

            if (account.AdmissionId.HasValue || (account.ConnectedWorldId.HasValue &&
                account.ConnectedWorldId.Value != worldId))
            {
                return CommunicationResultCode.Conflict;
            }

            account.ConnectedWorldId = worldId;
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
            AuthenticationTransportResultCode permit = authentication.TryConsumePermit(accountId, sessionId, peerAddress);
            if (permit != AuthenticationTransportResultCode.Success)
                return permit == AuthenticationTransportResultCode.InvalidRequest
                    ? CommunicationResultCode.InvalidRequest : CommunicationResultCode.NotFound;

            account.ConnectedWorldId = worldId;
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
            if (account.AdmissionId.HasValue || (sessionId > 0 && account.SessionId != sessionId))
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

            if (account.AdmissionId.HasValue) return CommunicationResultCode.Conflict;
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
        string? admissionOwner)
    {
        lock (_syncRoot)
        {
            if (_worlds.TryGetValue(worldId, out WorldRegistration existing))
            {
                bool sameRegistration =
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

            if (_worlds.Count >= _options.MaximumWorlds)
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

    public CommunicationResultCode UnregisterWorldServer(Guid worldId, string admissionOwner = null)
    {
        lock (_syncRoot)
        {
            if (!_worlds.TryGetValue(worldId, out WorldRegistration world))
                return CommunicationResultCode.NotFound;
            // Do not let a different World instance tear down an active
            // modern lease. Keep legacy-only registrations compatible.
            if (_accounts.Values.Any(a => a.ConnectedWorldId == worldId && a.AdmissionId.HasValue) &&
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
        DateTimeOffset threshold =
            now.AddSeconds(-_options.SessionTtlSeconds);
        long[] expired = _accounts
            .Where(pair => pair.Value.LastPulse <= threshold)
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
