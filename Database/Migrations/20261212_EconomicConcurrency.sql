-- Apply during a maintenance window, with every World and Bazaar writer stopped.
-- All columns are additive; rerunning this migration is safe.
-- Do not mix old and new binaries: older writers do not enforce the session fence.
SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;
    IF OBJECT_ID(N'dbo.ItemInstance', N'U') IS NULL OR OBJECT_ID(N'dbo.Account', N'U') IS NULL
        THROW 51000, 'NosGM economic tables are missing.', 1;
    IF COL_LENGTH(N'dbo.ItemInstance', N'EconomyRowVersion') IS NULL
        ALTER TABLE dbo.ItemInstance ADD EconomyRowVersion rowversion NOT NULL;
    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.ItemInstance')
        AND name = N'EconomyRowVersion' AND system_type_id = 189 AND is_nullable = 0)
        THROW 51001, 'Unexpected EconomyRowVersion column definition.', 1;
    IF COL_LENGTH(N'dbo.Account', N'EconomySessionEpoch') IS NULL
        ALTER TABLE dbo.Account ADD EconomySessionEpoch bigint NOT NULL
            CONSTRAINT DF_Account_EconomySessionEpoch DEFAULT (0);
    IF COL_LENGTH(N'dbo.Account', N'EconomySessionCharacterId') IS NULL
        ALTER TABLE dbo.Account ADD EconomySessionCharacterId bigint NOT NULL
            CONSTRAINT DF_Account_EconomySessionCharacterId DEFAULT (0);
    IF (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.Account')
        AND name IN (N'EconomySessionEpoch',N'EconomySessionCharacterId')
        AND system_type_id = 127 AND is_nullable = 0) <> 2
        THROW 51002, 'Unexpected economic session column definition.', 1;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
