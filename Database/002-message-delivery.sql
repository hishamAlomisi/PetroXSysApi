-- Additive notification device/lease/checkpoint storage, compatible with SQL Server 2008 R2.
SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @result int;
EXEC @result=sys.sp_getapplock @Resource=N'petroX_api.messages.schema.v1',@LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=15000;
IF @result<0 BEGIN RAISERROR(N'Cannot initialize notification delivery storage.',16,1); ROLLBACK; RETURN; END;
IF SCHEMA_ID(N'petrox_api') IS NULL EXEC(N'CREATE SCHEMA petrox_api AUTHORIZATION dbo');
IF OBJECT_ID(N'petrox_api.MessageDevices',N'U') IS NULL
BEGIN
 CREATE TABLE petrox_api.MessageDevices(
  DeviceId varchar(32) NOT NULL PRIMARY KEY,
  UserId bigint NOT NULL,
  DeviceName nvarchar(100) NOT NULL,
  TokenHash binary(32) NOT NULL UNIQUE,
  Revoked bit NOT NULL DEFAULT(0),
  CreatedAt datetime NOT NULL DEFAULT(GETUTCDATE())
 );
END;
IF OBJECT_ID(N'petrox_api.MessageLeases',N'U') IS NULL
BEGIN
 CREATE TABLE petrox_api.MessageLeases(
  MessageId bigint NOT NULL PRIMARY KEY,
  DeviceId varchar(32) NOT NULL,
  PayloadVersion varchar(64) NOT NULL,
  LeaseToken varchar(64) NOT NULL,
  ExpiresAt datetime NOT NULL,
  Completed bit NOT NULL DEFAULT(0)
 );
END;
IF OBJECT_ID(N'petrox_api.MessageReceipts',N'U') IS NULL
BEGIN
 CREATE TABLE petrox_api.MessageReceipts(
  MessageId bigint NOT NULL,
  PayloadVersion varchar(64) NOT NULL,
  DeliveryKey varchar(80) NOT NULL,
  DeliveredAt datetime NOT NULL DEFAULT(GETUTCDATE()),
  DeviceId varchar(32) NOT NULL,
  CONSTRAINT PK_PetroXMessageReceipts PRIMARY KEY(MessageId,PayloadVersion,DeliveryKey)
 );
END;
IF OBJECT_ID(N'petrox_api.MessageAttempts',N'U') IS NULL
BEGIN
 CREATE TABLE petrox_api.MessageAttempts(
  MessageId bigint NOT NULL,
  DeliveryKey varchar(80) NOT NULL,
  PayloadVersion varchar(64) NOT NULL,
  DeviceId varchar(32) NOT NULL,
  RequestId varchar(36) NOT NULL,
  StartedAt datetime NOT NULL DEFAULT(GETUTCDATE()),
  CONSTRAINT PK_PetroXMessageAttempts PRIMARY KEY(MessageId,DeliveryKey)
 );
END;
COMMIT;
