SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lockResult int;
EXEC @lockResult=sys.sp_getapplock @Resource=N'petroX_api.schema.v1',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lockResult < 0 BEGIN RAISERROR(N'Cannot lock API schema initialization.',16,1); ROLLBACK; RETURN; END;
IF OBJECT_ID(N'petrox_api.Requests',N'U') IS NOT NULL AND NOT EXISTS
 (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'petrox_api.Requests') AND name=N'IX_PetroXApiRequests_Fingerprint')
 CREATE NONCLUSTERED INDEX IX_PetroXApiRequests_Fingerprint ON petrox_api.Requests(UserId,Action,RequestHash,CreatedAt) INCLUDE(RequestKey);
COMMIT;
