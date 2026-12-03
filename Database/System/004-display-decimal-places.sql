DECLARE @lockResult int;
EXEC @lockResult=sys.sp_getapplock @Resource=N'PetroX.BasicSystemSettings.schema', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
IF @lockResult<0 BEGIN RAISERROR(N'تعذر تهيئة الإعدادات الأساسية.',16,1); RETURN; END;
IF COL_LENGTH(N'dbo.tblBasicSystemSettings', N'DisplayDecimalPlaces') IS NULL
    ALTER TABLE dbo.tblBasicSystemSettings ADD DisplayDecimalPlaces tinyint NOT NULL
        CONSTRAINT DF_BasicSettings_DisplayDecimalPlaces DEFAULT (3) WITH VALUES
        CONSTRAINT CK_BasicSettings_DisplayDecimalPlaces CHECK (DisplayDecimalPlaces BETWEEN 0 AND 9);
