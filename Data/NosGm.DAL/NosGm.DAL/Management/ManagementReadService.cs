using System;
using System.Collections.Generic;
using System.Linq;
using NosGm.Data.Management;
using NosGm.Domain;

namespace NosGm.DAL.Management
{
    /// <summary>
    /// Read-only application boundary. Not a network endpoint. Authorization is required
    /// for every operation before accessing any target data.
    /// </summary>
    public sealed class ManagementReadService
    {
        public const int MaximumPageSize = 100;
        public const int MaximumOffset = 10000;

        private readonly IManagementActorContext _actor;
        private readonly IManagementReadStore _store;

        public ManagementReadService(IManagementActorContext actor, IManagementReadStore store)
        {
            _actor = actor ?? throw new ArgumentNullException(nameof(actor));
            _store = store ?? throw new ArgumentNullException(nameof(store));
        }

        public ManagementReadResult<ManagementAccount> GetAccount(long accountId) =>
            Execute(StaffPermission.Investigation, accountId > 0,
                () => _store.FindAccount(accountId));

        public ManagementReadResult<ManagementCharacter> GetCharacter(long characterId) =>
            Execute(StaffPermission.Investigation, characterId > 0,
                () => _store.FindCharacter(characterId));

        public ManagementReadResult<ManagementPage<ManagementCharacter>> GetCharacters(long accountId, int offset, int size) =>
            Execute(StaffPermission.Investigation, accountId > 0 && ValidPage(offset, size),
                () => _store.FindAccount(accountId) == null ? null :
                    Page(_store.ListCharacters(accountId, offset, size + 1), size));

        public ManagementReadResult<ManagementPage<ManagementInventoryItem>> GetInventory(
            long characterId, InventoryType type, int offset, int size) =>
            Execute(StaffPermission.Investigation | StaffPermission.Economy,
                characterId > 0 && Enum.IsDefined(typeof(InventoryType), type) && ValidPage(offset, size),
                () => _store.FindCharacter(characterId) == null ? null :
                    Page(_store.ListInventory(characterId, type, offset, size + 1), size));

        public ManagementReadResult<ManagementPage<ManagementAuditEntry>> GetAudit(long accountId, int offset, int size) =>
            Execute(StaffPermission.Security, accountId > 0 && ValidPage(offset, size),
                () => Page(_store.ListAudit(accountId, offset, size + 1), size));

        private ManagementReadResult<T> Execute<T>(StaffPermission required, bool valid, Func<T> query) where T : class
        {
            try
            {
                if (!_actor.TryGetAuthenticatedAccountId(out long actorId) || actorId <= 0)
                    return ManagementReadResult<T>.Failure(ManagementReadStatus.Unauthorized);

                // Re-read persisted authority and capability profile on every operation.
                ManagementStaffAccess access = _store.LoadStaffAccess(actorId);
                if (access == null || !access.ProfileEnabled || !IsStaff(access.Authority) ||
                    (access.Permissions & ~StaffPermission.All) != 0 ||
                    (access.Permissions & required) != required)
                    return ManagementReadResult<T>.Failure(ManagementReadStatus.Forbidden);

                if (!valid) return ManagementReadResult<T>.Failure(ManagementReadStatus.InvalidRequest);

                T value = query();
                return value == null ? ManagementReadResult<T>.Failure(ManagementReadStatus.NotFound) :
                    ManagementReadResult<T>.Success(value);
            }
            catch (Exception)
            {
                // Neither internal diagnostics nor partially obtained data cross this boundary.
                return ManagementReadResult<T>.Failure(ManagementReadStatus.Unavailable);
            }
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
