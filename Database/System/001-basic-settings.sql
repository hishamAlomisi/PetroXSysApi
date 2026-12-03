-- Basic system configuration; stores account numbers, not account IDs.
BEGIN TRY
BEGIN TRANSACTION;

SET XACT_ABORT ON;
DECLARE @lockResult int;
EXEC @lockResult=sys.sp_getapplock @Resource=N'PetroX.BasicSystemSettings.schema',
    @LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=15000;
IF @lockResult<0 BEGIN RAISERROR(N'تعذر تهيئة الإعدادات الأساسية؛ أعد المحاولة.',16,1); RETURN; END;
IF OBJECT_ID(N'dbo.tblBasicSystemSettings',N'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblBasicSystemSettings
    (
        id smallint NOT NULL CONSTRAINT PK_tblBasicSystemSettings PRIMARY KEY
            CONSTRAINT CK_tblBasicSystemSettings_SingleRow CHECK(id=1),
        CashParentAccountNumber nvarchar(150) NULL,
        BankParentAccountNumber nvarchar(150) NULL,
        WalletParentAccountNumber nvarchar(150) NULL,
        SupplierParentAccountNumber nvarchar(150) NULL,
        CustomerParentAccountNumber nvarchar(150) NULL,
        SalesAccountNumber nvarchar(150) NULL,
        CostOfSalesAccountNumber nvarchar(150) NULL,
        SalesReturnsAccountNumber nvarchar(150) NULL,
        FuelPriceDifferenceAccountNumber nvarchar(150) NULL,
        SalesDiscountAccountNumber nvarchar(150) NULL,
        SalesUnloadingDifferenceAccountNumber nvarchar(150) NULL,
        PurchaseUnloadingDifferenceAccountNumber nvarchar(150) NULL,
        EvaporationDifferenceAccountNumber nvarchar(150) NULL,
        SalesTransportIncomeAccountNumber nvarchar(150) NULL,
        MaterialShortageSurplusIncomeAccountNumber nvarchar(150) NULL,
        UpdatedAt datetime NOT NULL CONSTRAINT DF_tblBasicSystemSettings_UpdatedAt DEFAULT(GETDATE())
    );
END;
IF NOT EXISTS(SELECT 1 FROM dbo.tblBasicSystemSettings WITH(UPDLOCK,HOLDLOCK) WHERE id=1)
BEGIN
    INSERT INTO dbo.tblBasicSystemSettings(id,CashParentAccountNumber,BankParentAccountNumber,WalletParentAccountNumber,SupplierParentAccountNumber,CustomerParentAccountNumber,SalesAccountNumber,CostOfSalesAccountNumber,SalesReturnsAccountNumber,FuelPriceDifferenceAccountNumber,SalesDiscountAccountNumber,SalesUnloadingDifferenceAccountNumber,PurchaseUnloadingDifferenceAccountNumber,EvaporationDifferenceAccountNumber,SalesTransportIncomeAccountNumber,MaterialShortageSurplusIncomeAccountNumber)
    SELECT 1,(SELECT TOP(1) LTRIM(RTRIM(CONVERT(nvarchar(150),accountNumber))) FROM dbo.tblAccounts WHERE LTRIM(RTRIM(CONVERT(nvarchar(150),accountNumber)))=N'1211' ORDER BY id),(SELECT TOP(1) LTRIM(RTRIM(CONVERT(nvarchar(150),accountNumber))) FROM dbo.tblAccounts WHERE LTRIM(RTRIM(CONVERT(nvarchar(150),accountNumber)))=N'1212' ORDER BY id),(SELECT TOP(1) LTRIM(RTRIM(CONVERT(nvarchar(150),accountNumber))) FROM dbo.tblAccounts WHERE LTRIM(RTRIM(CONVERT(nvarchar(150),accountNumber)))=N'1213' ORDER BY id),(SELECT TOP(1) LTRIM(RTRIM(CONVERT(nvarchar(150),accountNumber))) FROM dbo.tblAccounts WHERE LTRIM(RTRIM(CONVERT(nvarchar(150),accountNumber)))=N'232' ORDER BY id),(SELECT TOP(1) LTRIM(RTRIM(CONVERT(nvarchar(150),accountNumber))) FROM dbo.tblAccounts WHERE LTRIM(RTRIM(CONVERT(nvarchar(150),accountNumber)))=N'1236' ORDER BY id),(SELECT TOP(1) LTRIM(RTRIM(CONVERT(nvarchar(150),accountNumber))) FROM dbo.tblAccounts WHERE LTRIM(RTRIM(CONVERT(nvarchar(150),accountNumber)))=N'431' ORDER BY id),(SELECT TOP(1) LTRIM(RTRIM(CONVERT(nvarchar(150),accountNumber))) FROM dbo.tblAccounts WHERE LTRIM(RTRIM(CONVERT(nvarchar(150),accountNumber)))=N'328' ORDER BY id),(SELECT TOP(1) LTRIM(RTRIM(CONVERT(nvarchar(150),accountNumber))) FROM dbo.tblAccounts WHERE LTRIM(RTRIM(CONVERT(nvarchar(150),accountNumber)))=N'326' ORDER BY id),(SELECT TOP(1) LTRIM(RTRIM(CONVERT(nvarchar(150),accountNumber))) FROM dbo.tblAccounts WHERE LTRIM(RTRIM(CONVERT(nvarchar(150),accountNumber)))=N'329' ORDER BY id),NULL,NULL,NULL,NULL,NULL,(SELECT TOP(1) LTRIM(RTRIM(CONVERT(nvarchar(150),accountNumber))) FROM dbo.tblAccounts WHERE LTRIM(RTRIM(CONVERT(nvarchar(150),accountNumber)))=N'421' ORDER BY id);
END;

COMMIT TRANSACTION;
END TRY
BEGIN CATCH
IF @@TRANCOUNT>0 ROLLBACK TRANSACTION;
DECLARE @message nvarchar(4000); SET @message=ERROR_MESSAGE(); RAISERROR(@message,16,1);
END CATCH;
