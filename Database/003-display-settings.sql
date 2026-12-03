SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lockResult int;
EXEC @lockResult = sys.sp_getapplock @Resource=N'PetroX.DisplaySettings.Schema.v1',
    @LockMode=N'Exclusive', @LockOwner=N'Transaction', @LockTimeout=15000;
IF @lockResult < 0
BEGIN
    RAISERROR(N'تعذر تهيئة جدول إعدادات العرض.', 16, 1);
    ROLLBACK TRANSACTION;
    RETURN;
END;
IF OBJECT_ID(N'dbo.tblDisplaySettings', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblDisplaySettings
    (
        ID tinyint NOT NULL CONSTRAINT PK_tblDisplaySettings PRIMARY KEY,
        SettingsJson nvarchar(max) NOT NULL,
        Revision bigint NOT NULL CONSTRAINT DF_tblDisplaySettings_Revision DEFAULT(1),
        UpdatedUtc datetime NOT NULL CONSTRAINT DF_tblDisplaySettings_UpdatedUtc DEFAULT(GETUTCDATE()),
        UpdatedByUserID bigint NULL,
        CONSTRAINT CK_tblDisplaySettings_Singleton CHECK(ID=1),
        CONSTRAINT CK_tblDisplaySettings_Revision CHECK(Revision>0)
    );
END;
COMMIT TRANSACTION;
