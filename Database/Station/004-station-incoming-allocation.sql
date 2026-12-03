-- Incoming invoice tank allocation links; existing financial data is unchanged.
SET XACT_ABORT ON;
BEGIN TRY
BEGIN TRANSACTION;

SET XACT_ABORT ON;
DECLARE @schemaLock int;
EXEC @schemaLock=sys.sp_getapplock @Resource=N'Station_System.IncomingTank.schema',
    @LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=15000;
IF @schemaLock < 0 BEGIN RAISERROR(N'تعذر تهيئة توزيع الفاتورة الواردة؛ أعد المحاولة.',16,1); RETURN; END;
IF OBJECT_ID(N'dbo.tblStation_Tanks',N'U') IS NULL
    OR OBJECT_ID(N'dbo.tblStation_TankMovements',N'U') IS NULL
    OR OBJECT_ID(N'dbo.tblEntries',N'U') IS NULL
BEGIN RAISERROR(N'يجب تهيئة الخزانات قبل توزيع الفاتورة الواردة.',16,1); RETURN; END;
IF OBJECT_ID(N'dbo.tblStation_IncomingTankAllocation',N'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblStation_IncomingTankAllocation
    (
        entryID bigint NOT NULL,
        tankID bigint NOT NULL,
        movementID bigint NOT NULL,
        CONSTRAINT PK_tblStation_IncomingTankAllocation PRIMARY KEY(entryID,tankID),
        CONSTRAINT UQ_tblStation_IncomingTankAllocation_movement UNIQUE(movementID),
        CONSTRAINT FK_tblStation_IncomingTankAllocation_entry FOREIGN KEY(entryID) REFERENCES dbo.tblEntries(ID),
        CONSTRAINT FK_tblStation_IncomingTankAllocation_tank FOREIGN KEY(tankID) REFERENCES dbo.tblStation_Tanks(id),
        CONSTRAINT FK_tblStation_IncomingTankAllocation_movement FOREIGN KEY(movementID) REFERENCES dbo.tblStation_TankMovements(id)
    );
END;
COMMIT TRANSACTION;
END TRY
BEGIN CATCH
IF @@TRANCOUNT>0 ROLLBACK TRANSACTION;
DECLARE @message nvarchar(4000); SET @message=ERROR_MESSAGE();
RAISERROR(@message,16,1);
END CATCH;
