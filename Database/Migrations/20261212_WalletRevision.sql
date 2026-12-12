-- Additive migration. Stop every writer, back up and migrate before deploying.
SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;
    IF OBJECT_ID(N'dbo.Character', N'U') IS NULL
        THROW 51000, 'Character table missing.', 1;
    IF COL_LENGTH(N'dbo.Character', N'EconomyWalletRevision') IS NULL
        ALTER TABLE dbo.[Character] ADD EconomyWalletRevision bigint NOT NULL
            CONSTRAINT DF_Character_EconomyWalletRevision DEFAULT (0);
    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.Character')
        AND name=N'EconomyWalletRevision' AND system_type_id=127 AND is_nullable=0)
        THROW 51001, 'Unexpected wallet revision column.', 1;
    -- Dynamic SQL avoids CREATE TRIGGER batch restrictions and compiles
    -- against the column added in the same migration.
    EXEC(N'CREATE OR ALTER TRIGGER dbo.NosGM_WalletRevision
        ON dbo.[Character] AFTER UPDATE AS
        BEGIN
            SET NOCOUNT ON;
            -- Only the trigger itself may advance the revision. Prevent
            -- direct resets in other UPDATE statements, including old writers.
            IF TRIGGER_NESTLEVEL(OBJECT_ID(N''dbo.NosGM_WalletRevision'')) > 1 RETURN;
            IF UPDATE(EconomyWalletRevision) AND EXISTS (
                SELECT 1 FROM inserted i JOIN deleted d ON d.CharacterId=i.CharacterId
                WHERE i.EconomyWalletRevision<>d.EconomyWalletRevision)
                THROW 51002, ''Wallet revision is managed by SQL Server.'', 1;
            IF NOT (UPDATE(Gold) OR UPDATE(GoldBank)) RETURN;
            UPDATE c SET EconomyWalletRevision = d.EconomyWalletRevision + CONVERT(bigint,1)
            FROM dbo.[Character] c
            INNER JOIN inserted i ON i.CharacterId=c.CharacterId
            INNER JOIN deleted d ON d.CharacterId=c.CharacterId
            WHERE i.Gold<>d.Gold OR i.GoldBank<>d.GoldBank;
        END');
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
