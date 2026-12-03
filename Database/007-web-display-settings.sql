SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lockResult int;
EXEC @lockResult = sys.sp_getapplock @Resource=N'PetroX.WebDisplaySettings.Schema.v1',
    @LockMode=N'Exclusive', @LockOwner=N'Transaction', @LockTimeout=15000;
IF @lockResult < 0
BEGIN
    RAISERROR(N'تعذر تهيئة جدول إعدادات عرض الويب.',16,1);
    ROLLBACK TRANSACTION;
    RETURN;
END;
IF OBJECT_ID(N'dbo.tblWebDisplaySettings',N'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblWebDisplaySettings
    (
        ID tinyint NOT NULL CONSTRAINT PK_tblWebDisplaySettings PRIMARY KEY,
        SettingsJson nvarchar(max) NOT NULL,
        Revision bigint NOT NULL CONSTRAINT DF_tblWebDisplaySettings_Revision DEFAULT(1),
        UpdatedUtc datetime NOT NULL CONSTRAINT DF_tblWebDisplaySettings_UpdatedUtc DEFAULT(GETUTCDATE()),
        UpdatedByUserID bigint NULL,
        CONSTRAINT CK_tblWebDisplaySettings_Singleton CHECK(ID=1),
        CONSTRAINT CK_tblWebDisplaySettings_Revision CHECK(Revision>0)
    );
END;
COMMIT TRANSACTION;
