using System;
using System.Collections.Generic;
using System.Linq;
using NosGm.Data.Management;
using NosGm.Domain;

namespace NosGm.DAL.Management
{
    /// <summary>
    /// Read-only game-data application boundary. Every admitted access is audited before
    /// data is read and before a result is returned. No network endpoint.
    /// </summary>
    public sealed class ManagementReadService
    {
        public const int MaximumPageSize = 100;
        public const int MaximumOffset = 10000;

        private readonly IManagementActorContext _actor;
        private readonly IManagementReadStore _store;
        private readonly IManagementReadAuditSink _audit;
        private readonly ManagementReadConcurrencyGate _gate;

        public ManagementReadService(IManagementActorContext actor, IManagementReadStore store,
            IManagementReadAuditSink audit, ManagementReadConcurrencyGate gate)
        {
            _actor = actor ?? throw new ArgumentNullException(nameof(actor));
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _audit = audit ?? throw new ArgumentNullException(nameof(audit));
            _gate = gate ?? throw new ArgumentNullException(nameof(gate));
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

        public ManagementReadResult<ManagementPage<ManagementAuditEntry>> GetAudit(long accountId, int offset, int size) =>
            Execute(ManagementReadOperation.CommandAudit, accountId, StaffPermission.Security,
                accountId > 0 && ValidPage(offset, size),
                () => Page(_store.ListAudit(accountId, offset, size + 1), size));

        private ManagementReadResult<T> Execute<T>(ManagementReadOperation operation, long target,
            StaffPermission required, bool valid, Func<T> query) where T : class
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

                    ManagementReadResult<T> result = Evaluate(actorId, identityUnavailable, required, valid, query);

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
            StaffPermission required, bool valid, Func<T> query) where T : class
        {
            try
            {
                if (identityUnavailable) return ManagementReadResult<T>.Failure(ManagementReadStatus.Unavailable);
                if (!actorId.HasValue) return ManagementReadResult<T>.Failure(ManagementReadStatus.Unauthorized);

                if (!HasAccess(actorId.Value, required))
                    return ManagementReadResult<T>.Failure(ManagementReadStatus.Forbidden);

                if (!valid) return ManagementReadResult<T>.Failure(ManagementReadStatus.InvalidRequest);

                T value = query();

                // Re-evaluate persisted access before releasing a target result, including NotFound.
                // This narrows but does not eliminate the in-flight revocation window.
                if (!HasAccess(actorId.Value, required))
                    return ManagementReadResult<T>.Failure(ManagementReadStatus.Forbidden);

                return value == null ? ManagementReadResult<T>.Failure(ManagementReadStatus.NotFound) :
                    ManagementReadResult<T>.Success(value);
            }
            catch (Exception)
            {
                return ManagementReadResult<T>.Failure(ManagementReadStatus.Unavailable);
            }
        }

        private bool HasAccess(long actorId, StaffPermission required)
        {
            ManagementStaffAccess access = _store.LoadStaffAccess(actorId);
            return access != null && access.ProfileEnabled && IsStaff(access.Authority) &&
                (access.Permissions & ~StaffPermission.All) == 0 &&
                (access.Permissions & required) == required;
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
