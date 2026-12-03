SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lockResult int;
EXEC @lockResult = sys.sp_getapplock @Resource=N'PetroX.VoucherReferences.Schema.v1',
    @LockMode=N'Exclusive', @LockOwner=N'Transaction', @LockTimeout=15000;
IF @lockResult < 0
BEGIN
    RAISERROR(N'تعذر تهيئة جدول مراجع السندات.',16,1);
    ROLLBACK TRANSACTION;
    RETURN;
END;
IF OBJECT_ID(N'petrox_api.VoucherReferences', N'U') IS NULL
BEGIN
    CREATE TABLE petrox_api.VoucherReferences(
        EntryId bigint NOT NULL PRIMARY KEY,
        ReferenceNumber nvarchar(50) NOT NULL
    );
END;
COMMIT TRANSACTION;
