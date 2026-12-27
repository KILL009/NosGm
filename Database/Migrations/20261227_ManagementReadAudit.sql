SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID(N'dbo.ManagementReadAudit', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ManagementReadAudit
    (
        RequestId uniqueidentifier NOT NULL,
        Stage tinyint NOT NULL,
        OccurredAtUtc datetime2(3) NOT NULL,
        ActorAccountId bigint NULL,
        TargetId bigint NULL,
        Operation tinyint NOT NULL,
        Outcome tinyint NULL,
        CONSTRAINT PK_ManagementReadAudit PRIMARY KEY CLUSTERED (RequestId, Stage),
        CONSTRAINT CK_ManagementReadAudit_Stage CHECK
            ((Stage = 1 AND Outcome IS NULL) OR (Stage = 2 AND Outcome IS NOT NULL AND Outcome BETWEEN 0 AND 5)),
        CONSTRAINT CK_ManagementReadAudit_Operation CHECK (Operation BETWEEN 1 AND 5),
        CONSTRAINT CK_ManagementReadAudit_Actor CHECK (ActorAccountId IS NULL OR ActorAccountId > 0),
        CONSTRAINT CK_ManagementReadAudit_Target CHECK
            (TargetId IS NULL OR (ActorAccountId IS NOT NULL AND TargetId > 0))
    );
END;

IF NOT EXISTS
(
    SELECT 1 FROM sys.indexes
    WHERE object_id = OBJECT_ID(N'dbo.ManagementReadAudit')
      AND name = N'IX_ManagementReadAudit_OccurredAtUtc'
)
BEGIN
    CREATE NONCLUSTERED INDEX IX_ManagementReadAudit_OccurredAtUtc
        ON dbo.ManagementReadAudit(OccurredAtUtc DESC, RequestId, Stage);
END;

PRINT N'ManagementReadAudit migration completed.';
