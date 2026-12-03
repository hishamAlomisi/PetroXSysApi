-- Reading/link safeguards for the existing event-driven tank schema.
-- Definition-only upgrade: no migrations, financial rows, or reconciliation.
-- Execute GO batches in one caller-owned transaction. SQL Server 2008 R2+.
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.tblStation_TankSaleBillBoundary',N'U') IS NULL
 OR OBJECT_ID(N'dbo.tblStation_TankSaleLinkSnapshot',N'U') IS NULL
 OR OBJECT_ID(N'dbo.uspStation_ApplyTankDailySalesKeys',N'P') IS NULL
 RAISERROR(N'يجب تثبيت مخطط استهلاك الخزانات المعتمد على أحداث البيع أولاً.',16,1);
GO
ALTER PROCEDURE dbo.usp_Station_EditTankPumpLink @LinkID bigint,@PreviousRead decimal(18,3),@CurrentRead decimal(18,3),@EffectiveAt datetime2(3),@UserID bigint=NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    DECLARE @own bit,@lock int,@pump bigint,@material bigint,@tank bigint,@source bigint,@selected bit,@priorRead decimal(18,3),@priorAt datetime2(3);
    SET @own=CASE WHEN @@TRANCOUNT=0 THEN 1 ELSE 0 END;
    BEGIN TRY
        IF @own=1 BEGIN TRANSACTION;
        EXEC @lock=sys.sp_getapplock @Resource=N'Station_System.TankDailySales.events',@LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=30000;
        IF @lock<0 RAISERROR(N'تعذر تعديل الربط؛ أعد المحاولة.',16,1);
        SELECT @pump=pumpID,@material=materialID,@tank=tankID,@source=sourceTankID,@selected=isSelected
            FROM dbo.tblStation_TankPumpLinkHistory WITH(UPDLOCK,HOLDLOCK) WHERE id=@LinkID AND isDeleted=0;
        IF @pump IS NULL RAISERROR(N'عملية الربط غير موجودة.',16,1);
        IF EXISTS(SELECT 1 FROM dbo.tblStation_TankPumpLinkHistory WHERE pumpID=@pump AND materialID=@material AND isDeleted=0 AND id>@LinkID)
            RAISERROR(N'لا يمكن تعديل ربط تلاه ربط أحدث للمضخة نفسها.',16,1);
        IF EXISTS(SELECT 1 FROM dbo.tblStation_DailySalse d
            JOIN dbo.tblStation_TankSaleBillBoundary b ON b.st_EntryID=d.st_EntryID
            WHERE b.historyCeilingID>=@LinkID)
            RAISERROR(N'لا يمكن تعديل ربط الاستهلاك بعد إنشاء فواتير بيع يومي من بعده. ألغِ تلك الفواتير أولاً.',16,1);
        SELECT TOP(1) @priorRead=currentRead,@priorAt=EffectiveAt FROM dbo.tblStation_TankPumpLinkHistory
            WHERE pumpID=@pump AND materialID=@material AND isDeleted=0 AND id<@LinkID ORDER BY id DESC;
        IF @PreviousRead<0 OR @CurrentRead IS NULL OR @CurrentRead<@PreviousRead OR @EffectiveAt IS NULL
            OR @CurrentRead<@priorRead OR @EffectiveAt<@priorAt
            RAISERROR(N'تحقق من القراءات والتاريخ؛ يجب ألا يسبق التعديل الربط السابق.',16,1);
        UPDATE dbo.tblStation_TankPumpLinkHistory SET previousRead=@PreviousRead,currentRead=@CurrentRead,EffectiveAt=@EffectiveAt,userID=@UserID WHERE id=@LinkID;
        UPDATE dbo.tblStation_TankPumpStart SET previousRead=@PreviousRead,currentRead=@CurrentRead,UpdatedAt=@EffectiveAt,userID=COALESCE(@UserID,userID)
            WHERE pumpID=@pump AND materialID=@material AND tankID=@source;
        CREATE TABLE #TankDailySalesKeys(st_EntryID bigint NOT NULL,pumpID bigint NOT NULL,materialID bigint NOT NULL,PRIMARY KEY(st_EntryID,pumpID,materialID));
        INSERT #TankDailySalesKeys SELECT DISTINCT o.st_EntryID,o.pumpID,o.materialID FROM dbo.tblStation_TankSaleLinkSnapshot s
            JOIN dbo.tblStation_TankSaleOrigin o ON o.id=s.originID WHERE s.historyID=@LinkID;
        UPDATE dbo.tblStation_TankSaleLinkSnapshot SET startRead=@CurrentRead WHERE historyID=@LinkID;
        IF EXISTS(SELECT 1 FROM #TankDailySalesKeys) EXEC dbo.uspStation_ApplyTankDailySalesKeys;
        IF @own=1 COMMIT;
    END TRY
    BEGIN CATCH
        IF @own=1 AND XACT_STATE()<>0 ROLLBACK;
        DECLARE @error nvarchar(2000); SET @error=ERROR_MESSAGE(); RAISERROR(N'%s',16,1,@error);
    END CATCH;
END;
GO

ALTER PROCEDURE dbo.usp_Station_DeleteTankPumpLink @LinkID bigint,@UserID bigint=NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    DECLARE @own bit,@lock int,@pump bigint,@material bigint,@source bigint,@priorTank bigint,@priorSource bigint,@priorRead decimal(18,3),@priorPrevious decimal(18,3),@priorAt datetime2(3),@priorSelected bit;
    SET @own=CASE WHEN @@TRANCOUNT=0 THEN 1 ELSE 0 END;
    BEGIN TRY
        IF @own=1 BEGIN TRANSACTION;
        EXEC @lock=sys.sp_getapplock @Resource=N'Station_System.TankDailySales.events',@LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=30000;
        IF @lock<0 RAISERROR(N'تعذر حذف الربط؛ أعد المحاولة.',16,1);
        SELECT @pump=pumpID,@material=materialID,@source=sourceTankID FROM dbo.tblStation_TankPumpLinkHistory WITH(UPDLOCK,HOLDLOCK) WHERE id=@LinkID AND isDeleted=0;
        IF @pump IS NULL RAISERROR(N'عملية الربط غير موجودة.',16,1);
        IF EXISTS(SELECT 1 FROM dbo.tblStation_TankPumpLinkHistory WHERE pumpID=@pump AND materialID=@material AND isDeleted=0 AND id>@LinkID)
            RAISERROR(N'لا يمكن حذف ربط تلاه ربط أحدث للمضخة نفسها.',16,1);
        IF EXISTS(SELECT 1 FROM dbo.tblStation_DailySalse d
            JOIN dbo.tblStation_TankSaleBillBoundary b ON b.st_EntryID=d.st_EntryID
            WHERE b.historyCeilingID>=@LinkID)
            RAISERROR(N'لا يمكن حذف ربط الاستهلاك بعد إنشاء فواتير بيع يومي من بعده. ألغِ تلك الفواتير أولاً.',16,1);
        CREATE TABLE #TankDailySalesKeys(st_EntryID bigint NOT NULL,pumpID bigint NOT NULL,materialID bigint NOT NULL,PRIMARY KEY(st_EntryID,pumpID,materialID));
        INSERT #TankDailySalesKeys SELECT DISTINCT o.st_EntryID,o.pumpID,o.materialID FROM dbo.tblStation_TankSaleLinkSnapshot s
            JOIN dbo.tblStation_TankSaleOrigin o ON o.id=s.originID WHERE s.historyID=@LinkID;
        UPDATE dbo.tblStation_TankPumpLinkHistory SET isDeleted=1 WHERE id=@LinkID;
        DELETE dbo.tblStation_TankSaleLinkSnapshot WHERE historyID=@LinkID;
        SELECT TOP(1) @priorTank=tankID,@priorSource=sourceTankID,@priorRead=currentRead,@priorPrevious=previousRead,@priorAt=EffectiveAt,@priorSelected=isSelected
            FROM dbo.tblStation_TankPumpLinkHistory WHERE pumpID=@pump AND materialID=@material AND isDeleted=0 ORDER BY id DESC;
        UPDATE dbo.tblStation_TankPumpStart SET isSelected=0 WHERE pumpID=@pump AND materialID=@material;
        IF @priorSource IS NOT NULL UPDATE dbo.tblStation_TankPumpStart SET isSelected=@priorSelected,previousRead=@priorPrevious,currentRead=@priorRead,UpdatedAt=@priorAt,userID=COALESCE(@UserID,userID)
            WHERE pumpID=@pump AND materialID=@material AND tankID=@priorSource;
        IF EXISTS(SELECT 1 FROM #TankDailySalesKeys) EXEC dbo.uspStation_ApplyTankDailySalesKeys;
        IF @own=1 COMMIT;
    END TRY
    BEGIN CATCH
        IF @own=1 AND XACT_STATE()<>0 ROLLBACK;
        DECLARE @error nvarchar(2000); SET @error=ERROR_MESSAGE(); RAISERROR(N'%s',16,1,@error);
    END CATCH;
END;
GO

ALTER TRIGGER dbo.trgStation_TankDailySalesConsumption ON dbo.tblStation_DailySalse AFTER INSERT,UPDATE,DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS(SELECT 1 FROM inserted) AND NOT EXISTS(SELECT 1 FROM deleted) RETURN;
    BEGIN TRY
        CREATE TABLE #TankDailySalesKeys(st_EntryID bigint NOT NULL,pumpID bigint NOT NULL,materialID bigint NOT NULL,PRIMARY KEY(st_EntryID,pumpID,materialID));
        INSERT #TankDailySalesKeys SELECT st_EntryID,pumpID,materialID FROM inserted UNION SELECT st_EntryID,pumpID,materialID FROM deleted;
        DECLARE @eventsLock int;
        EXEC @eventsLock=sys.sp_getapplock @Resource=N'Station_System.TankDailySales.events',
            @LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=30000;
        IF @eventsLock<0 RAISERROR(N'تعذر التحقق من قراءات ربط الاستهلاك؛ أعد المحاولة.',16,1);
        -- Preserve the creation order used by the link dialog (latest daily row ID).
        -- A daily edit changes rows in place; a MERGE presents its complete final
        -- state here instead of deleting and recreating an otherwise unchanged bill.
        SELECT CONVERT(bigint,d.id) AS id,d.st_EntryID,d.pumpID,d.materialID,d.perRead,d.currentRead
            INTO #StationBeforeDailyReads FROM dbo.tblStation_DailySalse d WHERE 1=0;
        IF OBJECT_ID(N'tempdb..#Station_DailySaleEditBefore',N'U') IS NOT NULL
        BEGIN
            -- MERGE fires per-action AFTER triggers. The caller snapshot covers
            -- the complete original invoice across its update/delete/insert actions.
            INSERT #StationBeforeDailyReads
                SELECT d.id,d.st_EntryID,d.pumpID,d.materialID,d.perRead,d.currentRead
                FROM dbo.tblStation_DailySalse d
                WHERE EXISTS(SELECT 1 FROM #TankDailySalesKeys k WHERE k.pumpID=d.pumpID AND k.materialID=d.materialID)
                  AND NOT EXISTS(SELECT 1 FROM #TankDailySalesKeys k WHERE k.st_EntryID=d.st_EntryID)
                UNION ALL
                SELECT d.id,d.st_EntryID,d.pumpID,d.materialID,d.perRead,d.currentRead FROM #Station_DailySaleEditBefore d;
        END
        ELSE
        BEGIN
            INSERT #StationBeforeDailyReads
                SELECT d.id,d.st_EntryID,d.pumpID,d.materialID,d.perRead,d.currentRead
                FROM dbo.tblStation_DailySalse d
                WHERE EXISTS(SELECT 1 FROM #TankDailySalesKeys k WHERE k.pumpID=d.pumpID AND k.materialID=d.materialID)
                  AND NOT EXISTS(SELECT 1 FROM inserted i WHERE i.id=d.id)
                UNION ALL
                SELECT d.id,d.st_EntryID,d.pumpID,d.materialID,d.perRead,d.currentRead FROM deleted d;
        END;
        IF EXISTS
        (
            SELECT 1 FROM dbo.tblStation_TankPumpLinkHistory h
            OUTER APPLY
            (
                SELECT TOP(1) CONVERT(decimal(18,3),d.currentRead) AS reading
                FROM #StationBeforeDailyReads d JOIN dbo.tblStation_TankSaleBillBoundary b ON b.st_EntryID=d.st_EntryID
                WHERE d.pumpID=h.pumpID AND d.materialID=h.materialID
                    AND (b.historyCeilingID IS NULL OR b.historyCeilingID<h.id)
                ORDER BY d.id DESC
            ) oldLast
            OUTER APPLY
            (
                SELECT TOP(1) CONVERT(decimal(18,3),d.perRead) AS reading
                FROM #StationBeforeDailyReads d JOIN dbo.tblStation_TankSaleBillBoundary b ON b.st_EntryID=d.st_EntryID
                WHERE d.pumpID=h.pumpID AND d.materialID=h.materialID
                    AND (b.historyCeilingID IS NULL OR b.historyCeilingID<h.id)
                ORDER BY d.id
            ) oldFirst
            OUTER APPLY
            (
                SELECT TOP(1) CONVERT(decimal(18,3),d.currentRead) AS reading
                FROM dbo.tblStation_DailySalse d JOIN dbo.tblStation_TankSaleBillBoundary b ON b.st_EntryID=d.st_EntryID
                WHERE d.pumpID=h.pumpID AND d.materialID=h.materialID
                    AND (b.historyCeilingID IS NULL OR b.historyCeilingID<h.id)
                ORDER BY d.id DESC
            ) newLast
            WHERE h.isDeleted=0
                AND EXISTS(SELECT 1 FROM #TankDailySalesKeys k JOIN dbo.tblStation_TankSaleBillBoundary b ON b.st_EntryID=k.st_EntryID
                    WHERE k.pumpID=h.pumpID AND k.materialID=h.materialID
                        AND (b.historyCeilingID IS NULL OR b.historyCeilingID<h.id))
                AND COALESCE(oldLast.reading,h.previousRead)<>COALESCE(newLast.reading,oldFirst.reading,h.previousRead)
                AND COALESCE(newLast.reading,oldFirst.reading,h.previousRead)<>h.previousRead
        )
            RAISERROR(N'لا يمكن تعديل أو حذف فاتورة البيع لأن ذلك يغيّر القراءة السابقة المسجلة في ربط استهلاك لاحق للمضخة. ألغِ ربط الاستهلاك المتأثر أولاً.',16,1);
        EXEC dbo.uspStation_ApplyTankDailySalesKeys;
        -- Removing detail rows during an edit keeps the invoice epoch. A real
        -- header deletion also clears its now-unused allocation metadata.
        DECLARE @removedOrigins TABLE(id bigint PRIMARY KEY,st_EntryID bigint);
        INSERT @removedOrigins(id,st_EntryID)
            SELECT o.id,o.st_EntryID FROM dbo.tblStation_TankSaleOrigin o
            WHERE EXISTS(SELECT 1 FROM #TankDailySalesKeys k WHERE k.st_EntryID=o.st_EntryID)
              AND NOT EXISTS(SELECT 1 FROM dbo.tblStation_Entries e WHERE e.id=o.st_EntryID);
        DECLARE @removedMovements TABLE(id bigint PRIMARY KEY);
        INSERT @removedMovements(id)
            SELECT a.movementID FROM dbo.tblStation_TankSaleAllocatedMovement a JOIN @removedOrigins o ON o.id=a.originID
            UNION SELECT l.movementID FROM dbo.tblStation_TankSaleMovementLink l JOIN @removedOrigins o ON o.id=l.originID;
        DELETE a FROM dbo.tblStation_TankSaleAllocatedMovement a JOIN @removedOrigins o ON o.id=a.originID;
        DELETE l FROM dbo.tblStation_TankSaleMovementLink l JOIN @removedOrigins o ON o.id=l.originID;
        DELETE m FROM dbo.tblStation_TankMovements m JOIN @removedMovements r ON r.id=m.id;
        DELETE s FROM dbo.tblStation_TankSaleLinkSnapshot s JOIN @removedOrigins o ON o.id=s.originID;
        DELETE o FROM dbo.tblStation_TankSaleOrigin o JOIN @removedOrigins r ON r.id=o.id;
        DELETE b FROM dbo.tblStation_TankSaleBillBoundary b
            WHERE EXISTS(SELECT 1 FROM #TankDailySalesKeys k WHERE k.st_EntryID=b.st_EntryID)
              AND NOT EXISTS(SELECT 1 FROM dbo.tblStation_Entries e WHERE e.id=b.st_EntryID)
              AND NOT EXISTS(SELECT 1 FROM dbo.tblStation_TankSaleOrigin o WHERE o.st_EntryID=b.st_EntryID);
    END TRY
    BEGIN CATCH
        -- SQL Server 2008 RAISERROR does not itself honor XACT_ABORT. Roll back
        -- explicitly so even an error raised by a journal trigger cannot leave
        -- an accepted sale without its consumption, or half of a split.
        IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
        DECLARE @error nvarchar(2000); SET @error=ERROR_MESSAGE();
        RAISERROR(N'%s',16,1,@error);
    END CATCH;
END;
GO
