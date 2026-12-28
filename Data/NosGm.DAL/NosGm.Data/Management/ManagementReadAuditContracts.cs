using System;

namespace NosGm.Data.Management
{
    public enum ManagementReadOperation : byte
    {
        Account = 1, Character = 2, AccountCharacters = 3, Inventory = 4, CommandAudit = 5, SessionEligibility = 6, PermissionReview = 7, EconomyHistory = 8
    }

    public enum ManagementReadAuditStage : byte
    {
        Started = 1, Completed = 2
    }

    /// <summary>Minimal immutable metadata; no request payload, credentials, names or diagnostics.</summary>
    public sealed class ManagementReadAuditEvent
    {
        public ManagementReadAuditEvent(Guid requestId, ManagementReadAuditStage stage,
            DateTime occurredAtUtc, long? actorAccountId, long? targetId,
            ManagementReadOperation operation, ManagementReadStatus? outcome)
        {
            if (requestId == Guid.Empty || occurredAtUtc.Kind != DateTimeKind.Utc ||
                !Enum.IsDefined(typeof(ManagementReadOperation), operation) ||
                actorAccountId <= 0 || targetId <= 0 || (targetId.HasValue && !actorAccountId.HasValue) ||
                (stage != ManagementReadAuditStage.Started && stage != ManagementReadAuditStage.Completed) ||
                (stage == ManagementReadAuditStage.Started && outcome.HasValue) ||
                (stage == ManagementReadAuditStage.Completed &&
                    (!outcome.HasValue || !Enum.IsDefined(typeof(ManagementReadStatus), outcome.Value))))
                throw new ArgumentException("Invalid management audit metadata.");

            RequestId = requestId;
            Stage = stage;
            OccurredAtUtc = occurredAtUtc;
            ActorAccountId = actorAccountId;
            TargetId = targetId;
            Operation = operation;
            Outcome = outcome;
        }

        public Guid RequestId { get; }
        public ManagementReadAuditStage Stage { get; }
        public DateTime OccurredAtUtc { get; }
        public long? ActorAccountId { get; }
        public long? TargetId { get; }
        public ManagementReadOperation Operation { get; }
        public ManagementReadStatus? Outcome { get; }
    }

    // A trusted append-only sink must return only after a durable acknowledged insert.
    // Exceptions, including ambiguous commit outcomes, must prevent data disclosure.
    public interface IManagementReadAuditSink
    {
        void Append(ManagementReadAuditEvent entry);
    }
}
