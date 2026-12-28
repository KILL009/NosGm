using System;
using System.Collections.Generic;
using System.Linq;
using NosGm.Data.Management;
using NosGm.Domain;

namespace NosGm.DAL.Management
{
    public enum ManagementReadTargetScope
    {
        CapabilityOnly, LowerAuthorityOrSelf
    }

    /// <summary>
    /// Read-only game-data boundary. Every admitted access is audited before
    /// data is read and before a result is returned.
    /// </summary>
    public sealed class ManagementReadService
    {
        public const int MaximumPageSize = 100;
        public const int MaximumOffset = 10000;

        private readonly IManagementActorContext _actor;
        private readonly IManagementReadStore _store;
        private readonly IManagementReadAuditSink _audit;
        private readonly ManagementReadConcurrencyGate _gate;
        private readonly ManagementReadTargetScope _targetScope;

        public ManagementReadService(IManagementActorContext actor, IManagementReadStore store,
            IManagementReadAuditSink audit, ManagementReadConcurrencyGate gate,
            ManagementReadTargetScope targetScope = ManagementReadTargetScope.CapabilityOnly)
        {
            _actor = actor ?? throw new ArgumentNullException(nameof(actor));
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _audit = audit ?? throw new ArgumentNullException(nameof(audit));
            _gate = gate ?? throw new ArgumentNullException(nameof(gate));
            if (!Enum.IsDefined(typeof(ManagementReadTargetScope), targetScope))
                throw new ArgumentOutOfRangeException(nameof(targetScope));
            _targetScope = targetScope;
        }

        public ManagementReadResult<ManagementSessionEligibility> CheckSessionEligibility() =>
            Execute(ManagementReadOperation.SessionEligibility, 0, StaffPermission.None, true,
                () => new ManagementSessionEligibility());

        public ManagementReadResult<ManagementStaffAccess> ReviewAccess(long target) =>
            Execute(ManagementReadOperation.PermissionReview, target, StaffPermission.Security,
                target > 0 && _targetScope == ManagementReadTargetScope.LowerAuthorityOrSelf,
                () => GetAccess(target, StaffPermission.None) ??
                    new ManagementStaffAccess(AuthorityType.User, false, StaffPermission.None));

        public ManagementReadResult<ManagementAccount> AccountByName(string name) =>
            ByName(name, ManagementReadOperation.Account, _store.FindAccount, a => a.Name);

        public ManagementReadResult<ManagementCharacter> CharacterByName(string name) =>
            ByName(name, ManagementReadOperation.Character, _store.FindCharacter, c => c.Name);

        private ManagementReadResult<T> ByName<T>(string name, ManagementReadOperation operation,
            Func<long, T> find, Func<T, string> getName) where T : class
        {
            long id = 0;
            var resolved = Execute<object>(operation, 0, StaffPermission.Investigation,
                _targetScope == ManagementReadTargetScope.LowerAuthorityOrSelf &&
                !string.IsNullOrWhiteSpace(name) && name.Length <= 64 && !name.Any(char.IsControl),
                () => id,
                () => id = ((IManagementNameLookup)_store).ResolveName(name, operation == ManagementReadOperation.Character));
            if (resolved.Status != ManagementReadStatus.Ok)
                return ManagementReadResult<T>.Failure(resolved.Status);

            // A second audited pair carries the resolved ID and repeats the ownership checks.
            return Execute(operation, id, StaffPermission.Investigation, id > 0,
                () =>
                {
                    var row = find(id);
                    return row != null && string.Equals(getName(row), name, StringComparison.OrdinalIgnoreCase)
                        ? row : null;
                });
        }

        public ManagementReadResult<ManagementAccount> GetAccount(long accountId) =>
            Execute(ManagementReadOperation.Account, accountId, StaffPermission.Investigation, accountId > 0,
                () => _store.FindAccount(accountId));

        public ManagementReadResult<ManagementCharacter> GetCharacter(long characterId) =>
            Execute(ManagementReadOperation.Character, characterId, StaffPermission.Investigation, characterId > 0,
                () => _store.FindCharacter(characterId));

        public ManagementReadResult<ManagementPage<ManagementCharacter>> GetCharacters(long accountId, int offset, int size) =>
            Execute(ManagementReadOperation.AccountCharacters, accountId, StaffPermission.Investigation,
                accountId > 0 && ValidPage(offset, size),
                () => _store.FindAccount(accountId) == null ? null :
                    Page(_store.ListCharacters(accountId, offset, size + 1), size));

        public ManagementReadResult<ManagementPage<ManagementInventoryItem>> GetInventory(
            long characterId, InventoryType type, int offset, int size) =>
            Execute(ManagementReadOperation.Inventory, characterId, StaffPermission.Investigation | StaffPermission.Economy,
                characterId > 0 && Enum.IsDefined(typeof(InventoryType), type) && ValidPage(offset, size),
                () => _store.FindCharacter(characterId) == null ? null :
                    Page(_store.ListInventory(characterId, type, offset, size + 1), size));

        public ManagementReadResult<CharacterSheet> Sheet(long id) =>
            Execute(ManagementReadOperation.Character, id,
                StaffPermission.Investigation | StaffPermission.Economy | StaffPermission.Security,
                id > 0 && _targetScope == ManagementReadTargetScope.LowerAuthorityOrSelf,
                () => ((IManagementDetails)_store).Sheet(id));

        public ManagementReadResult<ManagementPage<EquipmentRow>> Equipment(long id, InventoryType type, int offset, int size) =>
            Execute(ManagementReadOperation.Inventory, id, StaffPermission.Investigation | StaffPermission.Economy,
                id > 0 && _targetScope == ManagementReadTargetScope.LowerAuthorityOrSelf &&
                Enum.IsDefined(typeof(InventoryType), type) && ValidPage(offset, size),
                () => _store.FindCharacter(id) == null ? null :
                    Page(((IManagementDetails)_store).Equipment(id, type, offset, size + 1), size));

        public ManagementReadResult<ManagementPage<EconomyEntry>> EconomyHistory(long characterId, int offset, int size) =>
            Execute(ManagementReadOperation.EconomyHistory, characterId,
                StaffPermission.Investigation | StaffPermission.Economy | StaffPermission.Security,
                characterId > 0 && ValidPage(offset, size) && _targetScope == ManagementReadTargetScope.LowerAuthorityOrSelf,
                () => Page(((IEconomyHistoryStore)_store).EconomyHistory(characterId, offset, size + 1), size));

        public ManagementReadResult<ManagementPage<ManagementAuditEntry>> GetAudit(long accountId, int offset, int size) =>
            Execute(ManagementReadOperation.CommandAudit, accountId, StaffPermission.Security,
                accountId > 0 && ValidPage(offset, size),
                () => Page(_store.ListAudit(accountId, offset, size + 1), size));

        private ManagementReadResult<T> Execute<T>(ManagementReadOperation operation, long target,
            StaffPermission required, bool valid, Func<T> query, Func<long> resolve = null) where T : class
        {
            long? actorId = null;
            bool identityUnavailable = false;
            try
            {
                if (_actor.TryGetAuthenticatedAccountId(out long id) && id > 0) actorId = id;
            }
            catch (Exception)
            {
                identityUnavailable = true;
            }

            if (!_gate.TryEnter(actorId, out IDisposable lease))
                return ManagementReadResult<T>.Failure(ManagementReadStatus.Unavailable);

            using (lease)
            {
                var requestId = Guid.NewGuid();
                long? targetId = actorId.HasValue && target > 0 ? (long?)target : null;
                try
                {
                    // No authorization or target SQL is accessed until the durable start is acknowledged.
                    _audit.Append(new ManagementReadAuditEvent(requestId, ManagementReadAuditStage.Started,
                        DateTime.UtcNow, actorId, targetId, operation, null));

                    ManagementReadResult<T> result = Evaluate(actorId, identityUnavailable, required, valid, operation, target, query, resolve);

                    // A result, including a denial, is released only after its outcome is acknowledged.
                    _audit.Append(new ManagementReadAuditEvent(requestId, ManagementReadAuditStage.Completed,
                        DateTime.UtcNow, actorId, targetId, operation, result.Status));
                    return result;
                }
                catch (Exception)
                {
                    // Audit failure or uncertain commit cannot release previously fetched data.
                    return ManagementReadResult<T>.Failure(ManagementReadStatus.Unavailable);
                }
            }
        }

        private ManagementReadResult<T> Evaluate<T>(long? actorId, bool identityUnavailable,
            StaffPermission required, bool valid, ManagementReadOperation operation, long target, Func<T> query, Func<long> resolve) where T : class
        {
            try
            {
                if (identityUnavailable) return ManagementReadResult<T>.Failure(ManagementReadStatus.Unavailable);
                if (!actorId.HasValue) return ManagementReadResult<T>.Failure(ManagementReadStatus.Unauthorized);

                ManagementStaffAccess access = GetAccess(actorId.Value, required);
                if (access == null)
                    return ManagementReadResult<T>.Failure(ManagementReadStatus.Forbidden);

                if (!valid) return ManagementReadResult<T>.Failure(ManagementReadStatus.InvalidRequest);

                if (resolve != null)
                {
                    target = resolve();
                    if (target <= 0) return ManagementReadResult<T>.Failure(ManagementReadStatus.NotFound);
                }
                long ownerId = 0;
                if (_targetScope == ManagementReadTargetScope.LowerAuthorityOrSelf)
                {
                    var decision = CheckTarget(operation, target, actorId.Value, access.Authority);
                    if (decision.Status != ManagementReadStatus.Ok)
                        return ManagementReadResult<T>.Failure(decision.Status);
                    ownerId = decision.OwnerId;
                }

                T value = query();

                // Re-evaluate persisted access before releasing a target result, including NotFound.
                // This narrows but does not eliminate the in-flight revocation window.
                access = GetAccess(actorId.Value, required);
                if (access == null)
                    return ManagementReadResult<T>.Failure(ManagementReadStatus.Forbidden);
                if (_targetScope == ManagementReadTargetScope.LowerAuthorityOrSelf)
                {
                    var decision = CheckTarget(operation, target, actorId.Value, access.Authority);
                    if (decision.Status != ManagementReadStatus.Ok || decision.OwnerId != ownerId ||
                        (value is CharacterSheet sheet && (sheet.CharacterId != target || sheet.AccountId != ownerId)) ||
                        (value is ManagementPage<EquipmentRow> equipment && equipment.Items.Any(i => i.CharacterId != target)) ||
                        (value is ManagementCharacter character && character.AccountId != ownerId) ||
                        (value is ManagementPage<ManagementCharacter> characters &&
                            characters.Items.Any(c => c.AccountId != ownerId)))
                        return ManagementReadResult<T>.Failure(ManagementReadStatus.Forbidden);
                }

                return value == null ? ManagementReadResult<T>.Failure(ManagementReadStatus.NotFound) :
                    ManagementReadResult<T>.Success(value);
            }
            catch (Exception)
            {
                return ManagementReadResult<T>.Failure(ManagementReadStatus.Unavailable);
            }
        }

        private ManagementStaffAccess GetAccess(long actorId, StaffPermission required)
        {
            ManagementStaffAccess access = _store.LoadStaffAccess(actorId);
            return access != null && access.ProfileEnabled && IsStaff(access.Authority) &&
                access.Permissions != StaffPermission.None && (access.Permissions & ~StaffPermission.All) == 0 &&
                (access.Permissions & required) == required ? access : null;
        }

        private (ManagementReadStatus Status, long OwnerId) CheckTarget(ManagementReadOperation operation,
            long target, long actorId, AuthorityType actorAuthority)
        {
            long ownerId = operation == ManagementReadOperation.SessionEligibility ? actorId : target;
            if (operation == ManagementReadOperation.Character || operation == ManagementReadOperation.Inventory || operation == ManagementReadOperation.EconomyHistory)
            {
                ManagementCharacter character = _store.FindCharacter(target);
                if (character == null) return (ManagementReadStatus.NotFound, 0);
                if (character.CharacterId != target || character.AccountId <= 0)
                    return (ManagementReadStatus.Unavailable, 0);
                ownerId = character.AccountId;
            }

            ManagementAccount owner = _store.FindAccount(ownerId);
            if (owner == null) return (ManagementReadStatus.NotFound, 0);
            if (owner.AccountId != ownerId || !Enum.IsDefined(typeof(AuthorityType), owner.Authority))
                return (ManagementReadStatus.Forbidden, 0);
            // Self is allowed subject to capability checks. Other accounts must be strictly lower.
            return ownerId == actorId || owner.Authority < actorAuthority
                ? (ManagementReadStatus.Ok, ownerId)
                : (ManagementReadStatus.Forbidden, 0);
        }

        private static bool IsStaff(AuthorityType authority) =>
            authority == AuthorityType.GM || authority == AuthorityType.ADMIN || authority == AuthorityType.DEV;

        private static bool ValidPage(int offset, int size) =>
            offset >= 0 && offset <= MaximumOffset && size >= 1 && size <= MaximumPageSize;

        private static ManagementPage<T> Page<T>(IReadOnlyList<T> rows, int size)
        {
            if (rows == null || rows.Count > size + 1 || rows.Any(row => row == null))
                throw new InvalidOperationException("Read adapter returned an invalid page.");
            return new ManagementPage<T>(rows.Take(size).ToList(), rows.Count > size);
        }
    }
}
