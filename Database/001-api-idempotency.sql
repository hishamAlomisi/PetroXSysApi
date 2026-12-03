SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lockResult int;
EXEC @lockResult = sys.sp_getapplock @Resource=N'petroX_api.schema.v1',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lockResult < 0 BEGIN RAISERROR(N'Cannot lock API schema initialization.',16,1); ROLLBACK; RETURN; END;
IF SCHEMA_ID(N'petrox_api') IS NULL EXEC(N'CREATE SCHEMA petrox_api AUTHORIZATION dbo');
IF OBJECT_ID(N'petrox_api.Requests',N'U') IS NULL
BEGIN
    CREATE TABLE petrox_api.Requests
    (
        UserId bigint NOT NULL,
        RequestKey varchar(64) NOT NULL,
        RequestHash binary(32) NOT NULL,
        Action varchar(100) NOT NULL,
        ResponseJson nvarchar(max) NOT NULL,
        CreatedAt datetime2 NOT NULL CONSTRAINT DF_PetroXApiRequests_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_PetroXApiRequests PRIMARY KEY(UserId,RequestKey)
    );
END;
COMMIT;
