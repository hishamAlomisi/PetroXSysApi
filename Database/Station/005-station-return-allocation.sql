-- Link sales-return stock to its invoice so edit/cancellation is atomic.
-- Existing tank capacity and movement quantities are retained unchanged.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
BEGIN TRY
    DECLARE @schemaLock int;
    EXEC @schemaLock=sys.sp_getapplock @Resource=N'Station_System.SalesReturnTank.schema',
        @LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=15000;
    IF @schemaLock < 0 RAISERROR(N'تعذر تهيئة توزيع المرتجع؛ أعد المحاولة.',16,1);
    IF OBJECT_ID(N'dbo.tblStation_Tanks',N'U') IS NULL
        OR OBJECT_ID(N'dbo.tblStation_TankMovements',N'U') IS NULL
        OR OBJECT_ID(N'dbo.tblEntries',N'U') IS NULL
        RAISERROR(N'يجب تهيئة الخزانات قبل توزيع مرتجع المبيعات.',16,1);
    IF OBJECT_ID(N'dbo.tblStation_ReturnTankAllocation',N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.tblStation_ReturnTankAllocation
        (
            entryID bigint NOT NULL,
            tankID bigint NOT NULL,
            movementID bigint NOT NULL,
            CONSTRAINT PK_tblStation_ReturnTankAllocation PRIMARY KEY(entryID,tankID),
            CONSTRAINT UQ_tblStation_ReturnTankAllocation_movement UNIQUE(movementID),
            CONSTRAINT FK_tblStation_ReturnTankAllocation_entry FOREIGN KEY(entryID) REFERENCES dbo.tblEntries(ID),
            CONSTRAINT FK_tblStation_ReturnTankAllocation_tank FOREIGN KEY(tankID) REFERENCES dbo.tblStation_Tanks(id),
            CONSTRAINT FK_tblStation_ReturnTankAllocation_movement FOREIGN KEY(movementID) REFERENCES dbo.tblStation_TankMovements(id)
        );
    END;
    COMMIT;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT>0 ROLLBACK;
    DECLARE @message nvarchar(2048); SET @message=ERROR_MESSAGE();
    RAISERROR(@message,16,1);
END CATCH;
