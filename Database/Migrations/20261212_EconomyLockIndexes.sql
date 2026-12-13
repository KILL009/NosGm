-- Apply after WalletRevision.sql during coordinated maintenance.
-- Nonunique covering indexes: no data is deleted, changed, or deduplicated.
SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;
    IF OBJECT_ID(N'dbo.Character',N'U') IS NULL OR OBJECT_ID(N'dbo.ItemInstance',N'U') IS NULL
        THROW 51000, 'Economic tables missing.', 1;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.Character') AND name=N'IX_NosGM_EconomyAccountCharacter')
        CREATE NONCLUSTERED INDEX IX_NosGM_EconomyAccountCharacter ON dbo.[Character](AccountId,CharacterId);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.ItemInstance') AND name=N'IX_NosGM_EconomyOwnerTypeSlot')
        CREATE NONCLUSTERED INDEX IX_NosGM_EconomyOwnerTypeSlot ON dbo.ItemInstance(CharacterId,Type,Slot,Id);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
        JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
        WHERE i.object_id=OBJECT_ID(N'dbo.Character') AND i.name=N'IX_NosGM_EconomyAccountCharacter'
          AND i.is_disabled=0 AND i.has_filter=0 AND ic.key_ordinal=1 AND c.name=N'AccountId')
        THROW 51001, 'Invalid account index.', 1;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
        JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
        WHERE i.object_id=OBJECT_ID(N'dbo.ItemInstance') AND i.name=N'IX_NosGM_EconomyOwnerTypeSlot'
          AND i.is_disabled=0 AND i.has_filter=0 AND ic.key_ordinal=1 AND c.name=N'CharacterId')
        THROW 51002, 'Invalid inventory index.', 1;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT>0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
