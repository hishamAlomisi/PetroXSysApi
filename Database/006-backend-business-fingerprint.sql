IF COL_LENGTH(N'petrox_api.Requests',N'BusinessHash') IS NULL
    ALTER TABLE petrox_api.Requests ADD BusinessHash binary(32) NULL;
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'petrox_api.Requests') AND name=N'IX_PetroXRequests_Business')
    CREATE NONCLUSTERED INDEX IX_PetroXRequests_Business ON petrox_api.Requests(UserId,Action,BusinessHash,CreatedAt) INCLUDE(RequestKey);
