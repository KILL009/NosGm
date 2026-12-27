SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID(N'dbo.ManagementReadAudit', N'U') IS NULL
    THROW 51002, 'Apply ManagementReadAudit migration first.', 1;

BEGIN TRANSACTION;
    -- Extend existing Foundation 12.0 audit schema without altering previous records.
    IF EXISTS
    (
        SELECT 1 FROM sys.check_constraints
        WHERE parent_object_id = OBJECT_ID(N'dbo.ManagementReadAudit')
          AND name = N'CK_ManagementReadAudit_Operation'
    )
        ALTER TABLE dbo.ManagementReadAudit DROP CONSTRAINT CK_ManagementReadAudit_Operation;

    ALTER TABLE dbo.ManagementReadAudit WITH CHECK
        ADD CONSTRAINT CK_ManagementReadAudit_Operation CHECK (Operation BETWEEN 1 AND 8);
COMMIT TRANSACTION;
