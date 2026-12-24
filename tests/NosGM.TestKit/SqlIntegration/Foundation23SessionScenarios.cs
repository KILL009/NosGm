#if NET11_0_OR_GREATER
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NosGm.DAL;
using NosGm.Domain;
using NosGm.World.Runtime;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;

internal static partial class TradeSqlIntegration
{
    private static async Task CheckWorldPresenceAsync(RuntimePersistenceScope scope, long id, CancellationToken token)
    {
        var world = Guid.NewGuid();
        var presence = WorldMapPresence.For(scope);
        WorldMapSnapshot ReadMap() => presence.Read(world, DefinitionKey);
        var before = ReadMap();
        var ports = new[] { new SessionTestPort(), new SessionTestPort() };
        var sessions = ports.Select(port => new ModernWorldSessionAdmission(scope, port, world)).ToArray();
        foreach (var session in sessions)
            Equal(Result.Success, (await session.AdmitAsync(EntryOwner, token)).Status, "synthetic competing admission");
        Equal(0, ReadMap().Occupants.Count, "admission alone never enters map");
        var attempts = await Task.WhenAll(sessions.Select(session => session.SelectCharacterAsync(0, token)));
        int winner = Array.FindIndex(attempts, r => r.Status == Result.Success);
        Check(winner >= 0 && attempts[1 - winner] == new WorldSessionAdmissionResult(Result.Conflict),
            "only one simultaneous selection publishes the character");
        Equal(1, ports[1 - winner].Releases, "loser immediately releases its own lease");
        var active = ReadMap();
        var selected = attempts[winner].Bootstrap;
        Equal(new WorldMapOccupant(id, selected.MapX, selected.MapY), active.Occupants.Single(),
            "map uses validated SQL coordinates");
        Check(active.Revision > before.Revision && before.Occupants.Count == 0, "detached pre-entry view");
        Equal(0, presence.Read(Guid.NewGuid(), DefinitionKey).Occupants.Count, "world isolation");
        Equal(0, presence.Read(world, DefinitionExtraKey).Occupants.Count, "map isolation");
        var oldLease = ports[winner].Lease;
        ports[winner].PulseResult = Result.Conflict;
        ports[winner].ThrowRelease = true;
        Equal(Result.Conflict, await sessions[winner].PulseAsync(token), "lost heartbeat ends membership");
        Equal(Result.Unavailable, await sessions[winner].CloseAsync(), "uncertain release stays visible");
        Check(ReadMap().Occupants.Count == 0 && active.Occupants.Count == 1 &&
            ReadMap().Revision > active.Revision, "local removal even on failed remote cleanup");

        var fresh = new ModernWorldSessionAdmission(scope, new SessionTestPort(), world);
        Equal(Result.Success, (await fresh.AdmitAsync(EntryOwner, token)).Status, "fresh permit");
        Equal(Result.Success, (await fresh.SelectCharacterAsync(0, token)).Status, "fresh entry");
        var revision = ReadMap().Revision;
        presence.Leave(world, id, oldLease);
        Check(ReadMap().Revision == revision && ReadMap().Occupants.Single().CharacterId == id,
            "stale leave cannot evict replacement");
        await Task.WhenAll(fresh.CloseAsync(), fresh.CloseAsync());
        Check(ReadMap().Occupants.Count == 0 && ReadMap().Revision == revision + 1, "one departure");
        Pass("Foundation 30 World map presence, competing selection, stale cleanup and reconnect");
    }

    private static void RunFoundation23SessionScenarios() =>
        RunFoundation23SessionScenariosAsync().GetAwaiter().GetResult();

    private static async Task RunFoundation23SessionScenariosAsync()
    {
        using var scope = new RuntimePersistenceScope(CreateSecondaryDefinitionContext);
        var identity = scope.WorldEntryIdentity;
        var owner = identity.ResolveAccountByName(EntryOwner);
        var character = identity.ResolveCharacterBySlot(owner.AccountId, 0);
        Check(owner.Status == WorldEntryIdentityStatus.Success &&
            character.Status == WorldEntryIdentityStatus.Success, "existing isolated identity fixture");
        Equal("NosGm.World.Runtime", typeof(ModernWorldSessionAdmission).Assembly.GetName().Name,
            "production coordinator assembly");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var token = timeout.Token;

        // No stub database. Only the socket/authority port is controlled to
        // deterministically exercise ambiguous completion and close races.
        var deniedPort = new SessionTestPort();
        var denied = new ModernWorldSessionAdmission(scope, deniedPort);
        Equal(Result.Unauthorized, (await denied.AdmitAsync(EntryBanned, token)).Status,
            "persisted denied account never invokes admission");
        Equal(0, deniedPort.Admissions, "no permit attempt for banned account");
        Equal(0, deniedPort.Releases, "no release without attempted lease");

        var successfulPort = new SessionTestPort();
        var session = new ModernWorldSessionAdmission(scope, successfulPort);
        Equal(Result.Conflict, (await session.SelectCharacterAsync(0, token)).Status,
            "character selection cannot precede account admission");
        Equal(new WorldSessionAdmissionResult(Result.Success, owner.AccountId),
            await session.AdmitAsync(EntryOwner, token), "actual SQL identity passed to exact-lease port");
        Check(successfulPort.Lease != Guid.Empty && successfulPort.Account == owner.AccountId,
            "one generated lease bound to persisted account");
        Equal(Result.Conflict, (await session.AdmitAsync(EntryOther, token)).Status,
            "second admission cannot replace first account");
        Equal(1, successfulPort.Admissions, "duplicate entry never consumes a second permit");
        var selected = await session.SelectCharacterAsync(0, token);
        Equal(Result.Success, selected.Status, "select via persisted owned slot");
        Equal((owner.AccountId, character.CharacterId), (selected.AccountId, selected.CharacterId),
            "selection returns exact resolved identity");
        AssertFoundation26Bootstrap(selected.Bootstrap, owner.AccountId, character.CharacterId);
        Equal(character.CharacterId, successfulPort.Character, "authority receives resolved character rather than supplied ID");
        Equal(Result.Conflict, (await session.SelectCharacterAsync(1, token)).Status,
            "same admission never replaces character");
        Equal(1, successfulPort.Binds, "one character reservation");
        Equal(Result.Success, await session.PulseAsync(token), "heartbeat on exact lease");
        Equal(Result.Success, await session.CloseAsync(), "close releases exact attempted lease");
        Equal(Result.Success, await session.CloseAsync(), "repeated close returns original cleanup result");
        Equal(1, successfulPort.Releases, "one release despite repeated close");
        Equal(1, successfulPort.Disconnects, "one disconnect despite repeated close");
        Equal(Result.Unavailable, (await session.AdmitAsync(EntryOwner, token)).Status, "closed session does not reopen");

        var badSlotPort = new SessionTestPort();
        var badSlot = new ModernWorldSessionAdmission(scope, badSlotPort);
        Equal(Result.Success, (await badSlot.AdmitAsync(EntryOwner, token)).Status, "account admitted for slot denial");
        Equal(Result.NotFound, (await badSlot.SelectCharacterAsync(1, token)).Status,
            "inactive own slot cannot select other account's active character");
        Equal(0, badSlotPort.Binds, "no authority mutation for unowned character");
        Equal(1, badSlotPort.Releases, "invalid selection releases account lease");

        var duplicatePort = new SessionTestPort();
        var duplicate = new ModernWorldSessionAdmission(scope, duplicatePort);
        Equal(Result.Success, (await duplicate.AdmitAsync(EntryOwner, token)).Status, "account admitted for duplicate denial");
        Equal(Result.Conflict, (await duplicate.SelectCharacterAsync(2, token)).Status,
            "ambiguous persisted active slot cannot bind");
        Equal(0, duplicatePort.Binds, "duplicate slot fails before authority");
        Equal(1, duplicatePort.Releases, "duplicate slot releases account lease");

        var ambiguousPort = new SessionTestPort { ThrowAdmission = true, ThrowRelease = true };
        var ambiguous = new ModernWorldSessionAdmission(scope, ambiguousPort);
        Equal(Result.Unavailable, (await ambiguous.AdmitAsync(EntryOwner, token)).Status,
            "uncertain admission cannot publish identity");
        Equal(1, ambiguousPort.Releases, "exact attempted lease cleaned up after uncertain admission");
        Equal(Result.Unavailable, await ambiguous.CloseAsync(), "uncertain release explicitly reported");
        Equal(1, ambiguousPort.Releases, "no blind retry or unrelated cleanup");

        var pulsePort = new SessionTestPort { PulseResult = Result.Conflict };
        var pulse = new ModernWorldSessionAdmission(scope, pulsePort);
        Equal(Result.Success, (await pulse.AdmitAsync(EntryOwner, token)).Status, "account admitted for stale heartbeat");
        Equal(Result.Conflict, await pulse.PulseAsync(token), "authority heartbeat rejection closes session");
        Equal(1, pulsePort.Releases, "heartbeat rejection releases attempted lease");
        Equal(Result.Unavailable, (await pulse.SelectCharacterAsync(0, token)).Status,
            "failed heartbeat never enables character selection");

        var racePort = new SessionTestPort { AdmissionBarrier = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var race = new ModernWorldSessionAdmission(scope, racePort);
        var pending = race.AdmitAsync(EntryOwner, token);
        await racePort.AdmissionStarted.Task.WaitAsync(token);
        var closing = race.CloseAsync();
        racePort.AdmissionBarrier.SetResult(true);
        Equal(Result.Unavailable, (await pending).Status, "late successful RPC cannot resurrect a closing socket");
        Equal(Result.Success, await closing.WaitAsync(token), "close waits for exact cleanup of in-flight lease");
        Equal(1, racePort.Releases, "admission/close race has one release");

        var cancelPort = new SessionTestPort { AdmissionBarrier = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var canceled = new ModernWorldSessionAdmission(scope, cancelPort);
        using (var cancel = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            var inFlight = canceled.AdmitAsync(EntryOwner, cancel.Token);
            await cancelPort.AdmissionStarted.Task.WaitAsync(token);
            cancel.Cancel();
            cancelPort.AdmissionBarrier.SetResult(true);
            Equal(Result.Unavailable, (await inFlight).Status, "canceled admission cannot publish a late successful result");
        }
        Equal(1, cancelPort.Releases, "cleanup does not reuse canceled caller token");

        var changedPort = new SessionTestPort
        {
            AdmissionCompleted = () =>
            {
                using var db = CreateSecondaryDefinitionContext();
                db.Account.Single(a => a.AccountId == owner.AccountId).Authority = AuthorityType.Closed;
                db.SaveChanges();
            }
        };
        try
        {
            var changed = new ModernWorldSessionAdmission(scope, changedPort);
            Equal(Result.Unauthorized, (await changed.AdmitAsync(EntryOwner, token)).Status,
                "account eligibility changed during RPC and is rechecked");
            Equal(1, changedPort.Releases, "changed account releases attempted lease");
        }
        finally
        {
            using var db = CreateSecondaryDefinitionContext();
            db.Account.Single(a => a.AccountId == owner.AccountId).Authority = AuthorityType.User;
            db.SaveChanges();
        }

        var changedSlotPort = new SessionTestPort
        {
            BindCompleted = () =>
            {
                using var db = CreateSecondaryDefinitionContext();
                db.Character.Single(c => c.CharacterId == character.CharacterId).State = (byte)CharacterState.Inactive;
                db.SaveChanges();
            }
        };
        try
        {
            var changedSlot = new ModernWorldSessionAdmission(scope, changedSlotPort);
            Equal(Result.Success, (await changedSlot.AdmitAsync(EntryOwner, token)).Status, "account admitted for slot recheck");
            Equal(Result.NotFound, (await changedSlot.SelectCharacterAsync(0, token)).Status,
                "character deactivated during reservation is rechecked");
            Equal(1, changedSlotPort.Releases, "changed character releases account and reservation");
        }
        finally
        {
            using var db = CreateSecondaryDefinitionContext();
            db.Character.Single(c => c.CharacterId == character.CharacterId).State = (byte)CharacterState.Active;
            db.SaveChanges();
        }
        await CheckWorldPresenceAsync(scope, character.CharacterId, token);
        VerifyFoundation22IdentityScenarios();
        Pass("Foundation 23 real isolated SQL identity and deterministic admission/selection/heartbeat/close coordination");
    }

    private sealed class SessionTestPort : IWorldSessionLeasePort
    {
        private int _open = 1;
        public bool IsReady => Volatile.Read(ref _open) == 1;
        public int Admissions, Binds, Releases, Disconnects;
        public long Account, Character;
        public Guid Lease;
        public bool ThrowAdmission, ThrowRelease;
        public Result PulseResult = Result.Success;
        public TaskCompletionSource<bool> AdmissionBarrier;
        public TaskCompletionSource<bool> PulseBarrier;
        public int CheckpointCalls;
        public TaskCompletionSource<bool> CheckpointBarrier;
        public readonly TaskCompletionSource<bool> CheckpointStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> PulseStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> AdmissionStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Action AdmissionCompleted, BindCompleted;

        public void Disconnect()
        {
            Interlocked.Exchange(ref _open, 0);
            Interlocked.Increment(ref Disconnects);
        }

        public async Task<Result> AdmitAsync(long accountId, Guid lease, CancellationToken token)
        {
            Admissions++;
            Account = accountId;
            Lease = lease;
            AdmissionStarted.TrySetResult(true);
            if (AdmissionBarrier != null) await AdmissionBarrier.Task.ConfigureAwait(false);
            if (ThrowAdmission) throw new InvalidOperationException("synthetic uncertain authority response");
            AdmissionCompleted?.Invoke();
            return Result.Success;
        }

        private void Exact(long accountId, Guid lease)
        {
            Check(accountId == Account && lease == Lease && lease != Guid.Empty, "exact original authority tuple");
        }

        public async Task<Result> PulseAsync(long accountId, Guid lease, CancellationToken token)
        {
            Exact(accountId, lease);
            PulseStarted.TrySetResult(true);
            if (PulseBarrier != null) await PulseBarrier.Task.ConfigureAwait(false);
            return PulseResult;
        }

        public async Task<Result> ConfirmCheckpointAsync(long accountId, Guid lease, CancellationToken token)
        {
            Exact(accountId, lease);
            Interlocked.Increment(ref CheckpointCalls);
            CheckpointStarted.TrySetResult(true);
            if (CheckpointBarrier != null && !await CheckpointBarrier.Task.WaitAsync(token).ConfigureAwait(false))
                return Result.Conflict;
            return PulseResult;
        }

        public Task<Result> BindAsync(long accountId, Guid lease, long characterId, CancellationToken token)
        {
            Exact(accountId, lease);
            Character = characterId;
            Binds++;
            BindCompleted?.Invoke();
            return Task.FromResult(Result.Success);
        }

        public Task<Result> ReleaseAsync(long accountId, Guid lease)
        {
            Exact(accountId, lease);
            Releases++;
            if (ThrowRelease) throw new InvalidOperationException("synthetic unavailable cleanup");
            return Task.FromResult(Result.Success);
        }
    }
}
#endif
