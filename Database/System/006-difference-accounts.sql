DECLARE @lockResult int;
EXEC @lockResult=sys.sp_getapplock @Resource=N'PetroX.BasicSystemSettings.schema',
    @LockMode=N'Exclusive', @LockOwner=N'Transaction', @LockTimeout=15000;
IF @lockResult<0 BEGIN RAISERROR(N'تعذر تهيئة الإعدادات الأساسية؛ أعد المحاولة.',16,1); RETURN; END;

IF COL_LENGTH(N'dbo.tblBasicSystemSettings', N'CustomerPurchaseDifferenceAccountNumber') IS NULL
    ALTER TABLE dbo.tblBasicSystemSettings ADD CustomerPurchaseDifferenceAccountNumber nvarchar(150) NULL;
IF COL_LENGTH(N'dbo.tblBasicSystemSettings', N'CustomerSaleDifferenceAccountNumber') IS NULL
    ALTER TABLE dbo.tblBasicSystemSettings ADD CustomerSaleDifferenceAccountNumber nvarchar(150) NULL;
IF COL_LENGTH(N'dbo.tblBasicSystemSettings', N'CurrencyExchangeDifferenceAccountNumber') IS NULL
    ALTER TABLE dbo.tblBasicSystemSettings ADD CurrencyExchangeDifferenceAccountNumber nvarchar(150) NULL;
IF COL_LENGTH(N'dbo.tblBasicSystemSettings', N'PurchaseDifferenceAccountNumber') IS NULL
    ALTER TABLE dbo.tblBasicSystemSettings ADD PurchaseDifferenceAccountNumber nvarchar(150) NULL;
