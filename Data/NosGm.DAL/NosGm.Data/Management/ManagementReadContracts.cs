using System;
using System.Collections.Generic;
using NosGm.Domain;

namespace NosGm.Data.Management
{
    public interface IManagementDetails
    {
        CharacterSheet Sheet(long id);
        IReadOnlyList<EquipmentRow> Equipment(long id, InventoryType type, int offset, int take);
    }

    public sealed class CharacterSheet
    {
        public long CharacterId { get; set; }
        public long AccountId { get; set; }
        public IReadOnlyDictionary<string, string> Fields { get; set; }
    }

    public sealed class EquipmentRow
    {
        public Guid Id { get; set; }
        public long CharacterId { get; set; }
        public InventoryType Type { get; set; }
        public short Slot { get; set; }
        public short ItemVNum { get; set; }
        public int Amount { get; set; }
        public IReadOnlyDictionary<string, string> Fields { get; set; }
    }

    public interface IManagementNameLookup
    {
        long ResolveName(string name, bool character);
    }

    public enum ManagementReadStatus
    {
        Ok = 0, Unauthorized = 1, Forbidden = 2, InvalidRequest = 3, NotFound = 4, Unavailable = 5
    }

    public sealed class ManagementReadResult<T> where T : class
    {
        private ManagementReadResult(ManagementReadStatus status, T value)
        {
            Status = status;
            Value = value;
        }

        public ManagementReadStatus Status { get; }
        public T Value { get; }

        public static ManagementReadResult<T> Success(T value) =>
            new ManagementReadResult<T>(ManagementReadStatus.Ok, value ?? throw new ArgumentNullException(nameof(value)));

        public static ManagementReadResult<T> Failure(ManagementReadStatus status)
        {
            if (status == ManagementReadStatus.Ok) throw new ArgumentException("Success requires a value.", nameof(status));
            return new ManagementReadResult<T>(status, null);
        }
    }

    public sealed class ManagementPage<T>
    {
        public ManagementPage(IReadOnlyList<T> items, bool hasMore)
        {
            Items = new List<T>(items).AsReadOnly();
            HasMore = hasMore;
        }

        public IReadOnlyList<T> Items { get; }
        public bool HasMore { get; }
    }

    // Transport must derive this identity from an authenticated, server-side session.
    // Never implement this interface with a request parameter or an unverified claim.
    public interface IManagementActorContext
    {
        bool TryGetAuthenticatedAccountId(out long accountId);
    }

    // Identity eligibility only; no account projection or credential is returned.
    public sealed class ManagementSessionEligibility
    {
        public bool Enabled => true;
    }

    public sealed class ManagementStaffAccess
    {
        public ManagementStaffAccess(AuthorityType authority, bool profileEnabled, StaffPermission permissions)
        {
            Authority = authority;
            ProfileEnabled = profileEnabled;
            Permissions = permissions;
        }

        public AuthorityType Authority { get; }
        public bool ProfileEnabled { get; }
        public StaffPermission Permissions { get; }
    }

    public sealed class ManagementAccount
    {
        public ManagementAccount(long accountId, string name, AuthorityType authority)
        {
            AccountId = accountId; Name = name; Authority = authority;
        }

        public long AccountId { get; }
        public string Name { get; }
        public AuthorityType Authority { get; }
    }

    public sealed class ManagementCharacter
    {
        public ManagementCharacter(long characterId, long accountId, string name, byte level, byte jobLevel, byte heroLevel)
        {
            CharacterId = characterId; AccountId = accountId; Name = name;
            Level = level; JobLevel = jobLevel; HeroLevel = heroLevel;
        }

        public long CharacterId { get; }
        public long AccountId { get; }
        public string Name { get; }
        public byte Level { get; }
        public byte JobLevel { get; }
        public byte HeroLevel { get; }
    }

    public sealed class ManagementInventoryItem
    {
        public ManagementInventoryItem(Guid id, long characterId, InventoryType type, short slot, short itemVNum, int amount)
        {
            Id = id; CharacterId = characterId; Type = type; Slot = slot;
            ItemVNum = itemVNum; Amount = amount;
        }

        public Guid Id { get; }
        public long CharacterId { get; }
        public InventoryType Type { get; }
        public short Slot { get; }
        public short ItemVNum { get; }
        public int Amount { get; }
    }

    public sealed class ManagementAuditEntry
    {
        public ManagementAuditEntry(long auditId, long accountId, DateTime occurredAtUtc, GmCommandAuditOutcome outcome)
        {
            AuditId = auditId; AccountId = accountId; OccurredAtUtc = occurredAtUtc; Outcome = outcome;
        }

        public long AuditId { get; }
        public long AccountId { get; }
        public DateTime OccurredAtUtc { get; }
        public GmCommandAuditOutcome Outcome { get; }
    }

    // Trusted data adapter contract. A null access profile means no enabled staff account;
    // a storage error must throw, never masquerade as an empty successful result.
    public interface IEconomyHistoryStore
    {
        IReadOnlyList<EconomyEntry> EconomyHistory(long characterId, int offset, int take);
    }

    public sealed class EconomyEntry
    {
        public Guid OperationId { get; set; }
        public DateTime CompletedAtUtc { get; set; }
        public string Kind { get; set; }
        public decimal? GoldDelta { get; set; }
        public decimal? BankDelta { get; set; }
        public long? ListingId { get; set; }
        public short? ItemVNum { get; set; }
        public int Amount { get; set; }
        public string Signal { get; set; }
    }

    public interface IManagementReadStore
    {
        ManagementStaffAccess LoadStaffAccess(long actorId);
        ManagementAccount FindAccount(long accountId);
        ManagementCharacter FindCharacter(long characterId);
        IReadOnlyList<ManagementCharacter> ListCharacters(long accountId, int offset, int take);
        IReadOnlyList<ManagementInventoryItem> ListInventory(long characterId, InventoryType type, int offset, int take);
        IReadOnlyList<ManagementAuditEntry> ListAudit(long accountId, int offset, int take);
    }
}
