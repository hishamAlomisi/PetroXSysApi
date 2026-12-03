-- PetroX tank consumption: SQL Server 2008 R2 or newer.
-- No trigger, column, or write is added to a sales/accounting table.
-- The caller executes GO-delimited batches on one connection.
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.tblStation_Tanks',N'U') IS NULL
    OR OBJECT_ID(N'dbo.tblStation_TankMovements',N'U') IS NULL
    OR OBJECT_ID(N'dbo.tblStation_TankPumpStart',N'U') IS NULL
    OR OBJECT_ID(N'dbo.tblStation_DailySalse',N'U') IS NULL
    OR OBJECT_ID(N'dbo.tblStation_Entries',N'U') IS NULL
    OR OBJECT_ID(N'dbo.tblEntries',N'U') IS NULL
BEGIN
    RAISERROR(N'Initialize the existing tank and pump-start tables before installing daily-sales consumption.',16,1);
    RETURN;
END;
BEGIN TRY
    BEGIN TRANSACTION;
    DECLARE @schemaLock int;
    EXEC @schemaLock=sys.sp_getapplock @Resource=N'Station_System.TankDailySales.schema',
        @LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=30000;
    IF @schemaLock<0 RAISERROR(N'Tank consumption schema is busy.',16,1);

    -- Increasing scale preserves every existing ledger value. Source float values
    -- are normalized to nine decimal places only in the separate tank journal.
    IF EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.tblStation_TankMovements')
        AND name=N'quantityLiters' AND (precision<>28 OR scale<>9))
    BEGIN
        IF EXISTS(SELECT 1 FROM sys.indexes i INNER JOIN sys.index_columns ic
            ON ic.object_id=i.object_id AND ic.index_id=i.index_id
            INNER JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
            WHERE i.object_id=OBJECT_ID(N'dbo.tblStation_TankMovements')
            AND c.name=N'quantityLiters' AND i.name<>N'IX_tblStation_TankMovements_tankDate')
            RAISERROR(N'An additional index depends on ledger quantityLiters. Review that index before migration.',16,1);
        IF EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.tblStation_TankMovements')
            AND name=N'IX_tblStation_TankMovements_tankDate')
            DROP INDEX IX_tblStation_TankMovements_tankDate ON dbo.tblStation_TankMovements;
        IF OBJECT_ID(N'dbo.CK_tblStation_TankMovements_quantity',N'C') IS NOT NULL
            ALTER TABLE dbo.tblStation_TankMovements DROP CONSTRAINT CK_tblStation_TankMovements_quantity;
        ALTER TABLE dbo.tblStation_TankMovements ALTER COLUMN quantityLiters decimal(28,9) NOT NULL;
        ALTER TABLE dbo.tblStation_TankMovements ADD CONSTRAINT CK_tblStation_TankMovements_quantity CHECK(quantityLiters>0);
        CREATE INDEX IX_tblStation_TankMovements_tankDate ON dbo.tblStation_TankMovements(tankID,movementDate,id)
            INCLUDE(materialID,direction,quantityLiters,movementMethod);
    END;

    IF OBJECT_ID(N'dbo.tblStation_TankPumpLinkHistory',N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.tblStation_TankPumpLinkHistory
        (
            id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_tblStation_TankPumpLinkHistory PRIMARY KEY,
            pumpID bigint NOT NULL,
            materialID bigint NOT NULL,
            tankID bigint NULL,
            sourceTankID bigint NOT NULL,
            previousRead decimal(18,3) NOT NULL,
            isSelected bit NOT NULL,
            userID bigint NULL,
            createdAt datetime2(3) NOT NULL CONSTRAINT DF_tblStation_TankPumpLinkHistory_created DEFAULT(GETDATE()),
            CONSTRAINT FK_tblStation_TankPumpLinkHistory_tank FOREIGN KEY(tankID) REFERENCES dbo.tblStation_Tanks(id),
            CONSTRAINT FK_tblStation_TankPumpLinkHistory_sourceTank FOREIGN KEY(sourceTankID) REFERENCES dbo.tblStation_Tanks(id),
            CONSTRAINT CK_tblStation_TankPumpLinkHistory_selection CHECK
                (previousRead>=0 AND ((isSelected=1 AND tankID IS NOT NULL) OR (isSelected=0 AND tankID IS NULL)))
        );
        CREATE INDEX IX_tblStation_TankPumpLinkHistory_read ON dbo.tblStation_TankPumpLinkHistory
            (pumpID,materialID,previousRead DESC,id DESC) INCLUDE(tankID,isSelected);
        CREATE INDEX IX_tblStation_TankPumpLinkHistory_latest ON dbo.tblStation_TankPumpLinkHistory
            (pumpID,materialID,id DESC) INCLUDE(tankID,previousRead,isSelected);
    END;
    IF OBJECT_ID(N'dbo.tblStation_TankSaleBillBoundary',N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.tblStation_TankSaleBillBoundary
        (
            st_EntryID bigint NOT NULL CONSTRAINT PK_tblStation_TankSaleBillBoundary PRIMARY KEY,
            historyCeilingID bigint NULL,
            createdAt datetime2(3) NOT NULL CONSTRAINT DF_tblStation_TankSaleBillBoundary_created DEFAULT(GETDATE()),
            CONSTRAINT FK_tblStation_TankSaleBillBoundary_history FOREIGN KEY(historyCeilingID) REFERENCES dbo.tblStation_TankPumpLinkHistory(id)
        );
    END;
    IF OBJECT_ID(N'dbo.tblStation_TankSaleOrigin',N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.tblStation_TankSaleOrigin
        (
            id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_tblStation_TankSaleOrigin PRIMARY KEY,
            st_EntryID bigint NOT NULL,
            pumpID bigint NOT NULL,
            materialID bigint NOT NULL,
            tankID bigint NULL,
            linkID bigint NULL,
            historyCeilingID bigint NULL,
            createdAt datetime2(3) NOT NULL CONSTRAINT DF_tblStation_TankSaleOrigin_created DEFAULT(GETDATE()),
            CONSTRAINT UQ_tblStation_TankSaleOrigin_business UNIQUE(st_EntryID,pumpID,materialID),
            CONSTRAINT FK_tblStation_TankSaleOrigin_tank FOREIGN KEY(tankID) REFERENCES dbo.tblStation_Tanks(id),
            CONSTRAINT FK_tblStation_TankSaleOrigin_link FOREIGN KEY(linkID) REFERENCES dbo.tblStation_TankPumpLinkHistory(id)
        );
    END;
    IF NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.tblStation_TankSaleOrigin') AND name=N'historyCeilingID')
        ALTER TABLE dbo.tblStation_TankSaleOrigin ADD historyCeilingID bigint NULL;
    -- A pre-boundary version has no reliable bill-creation cutover. Preserve its
    -- existing origins and conservatively prevent future links on those bills.
    INSERT dbo.tblStation_TankSaleBillBoundary(st_EntryID,historyCeilingID)
        SELECT DISTINCT o.st_EntryID,NULL FROM dbo.tblStation_TankSaleOrigin o
        WHERE NOT EXISTS(SELECT 1 FROM dbo.tblStation_TankSaleBillBoundary b WITH(UPDLOCK,HOLDLOCK)
            WHERE b.st_EntryID=o.st_EntryID);
    IF OBJECT_ID(N'dbo.tblStation_TankSaleMovementLink',N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.tblStation_TankSaleMovementLink
        (
            originID bigint NOT NULL CONSTRAINT PK_tblStation_TankSaleMovementLink PRIMARY KEY,
            movementID bigint NOT NULL CONSTRAINT UQ_tblStation_TankSaleMovementLink_movement UNIQUE,
            CONSTRAINT FK_tblStation_TankSaleMovementLink_origin FOREIGN KEY(originID) REFERENCES dbo.tblStation_TankSaleOrigin(id),
            CONSTRAINT FK_tblStation_TankSaleMovementLink_movement FOREIGN KEY(movementID) REFERENCES dbo.tblStation_TankMovements(id)
        );
    END;
    IF OBJECT_ID(N'dbo.tblStation_TankConsumptionSyncStatus',N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.tblStation_TankConsumptionSyncStatus
        (
            id int NOT NULL CONSTRAINT PK_tblStation_TankConsumptionSyncStatus PRIMARY KEY,
            migrationComplete bit NOT NULL CONSTRAINT DF_tblStation_TankConsumptionSyncStatus_migration DEFAULT(0),
            installedAt datetime2(3) NOT NULL CONSTRAINT DF_tblStation_TankConsumptionSyncStatus_installed DEFAULT(GETDATE()),
            lastAttempt datetime2(3) NULL,
            lastSuccess datetime2(3) NULL,
            errorCount bigint NOT NULL CONSTRAINT DF_tblStation_TankConsumptionSyncStatus_errors DEFAULT(0),
            lastError nvarchar(2000) NULL,
            CONSTRAINT CK_tblStation_TankConsumptionSyncStatus_id CHECK(id=1)
        );
        INSERT dbo.tblStation_TankConsumptionSyncStatus(id) VALUES(1);
    END;
    IF NOT EXISTS(SELECT 1 FROM dbo.tblStation_TankConsumptionSyncStatus WHERE id=1)
        INSERT dbo.tblStation_TankConsumptionSyncStatus(id) VALUES(1);

    IF EXISTS(SELECT 1 FROM dbo.tblStation_TankConsumptionSyncStatus WHERE id=1 AND migrationComplete=0)
    BEGIN
        -- Old history was overwritten by the original settings implementation.
        -- Existing bills are frozen as unassigned rather than inventing history.
        INSERT dbo.tblStation_TankSaleBillBoundary(st_EntryID,historyCeilingID)
            SELECT DISTINCT d.st_EntryID,NULL FROM dbo.tblStation_DailySalse d
            WHERE NOT EXISTS(SELECT 1 FROM dbo.tblStation_TankSaleBillBoundary b WITH(UPDLOCK,HOLDLOCK)
                WHERE b.st_EntryID=d.st_EntryID);
        INSERT dbo.tblStation_TankSaleOrigin(st_EntryID,pumpID,materialID,tankID,linkID)
            SELECT d.st_EntryID,d.pumpID,d.materialID,NULL,NULL
            FROM dbo.tblStation_DailySalse d
            WHERE NOT EXISTS(SELECT 1 FROM dbo.tblStation_TankSaleOrigin o WITH(UPDLOCK,HOLDLOCK)
                WHERE o.st_EntryID=d.st_EntryID AND o.pumpID=d.pumpID AND o.materialID=d.materialID)
            GROUP BY d.st_EntryID,d.pumpID,d.materialID;
        ;WITH latest AS
        (
            SELECT s.*,ROW_NUMBER() OVER(PARTITION BY pumpID,materialID ORDER BY UpdatedAt DESC,tankID DESC) AS position
            FROM dbo.tblStation_TankPumpStart s WHERE isSelected=1
        )
        INSERT dbo.tblStation_TankPumpLinkHistory(pumpID,materialID,tankID,sourceTankID,previousRead,isSelected,userID,createdAt)
            SELECT pumpID,materialID,tankID,tankID,previousRead,1,userID,UpdatedAt
            FROM latest s WHERE position=1 AND NOT EXISTS
                (SELECT 1 FROM dbo.tblStation_TankPumpLinkHistory h WHERE h.pumpID=s.pumpID AND h.materialID=s.materialID);
        UPDATE dbo.tblStation_TankConsumptionSyncStatus SET migrationComplete=1 WHERE id=1;
    END;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
    DECLARE @installError nvarchar(2000);
    SET @installError=ERROR_MESSAGE();
    RAISERROR(N'%s',16,1,@installError);
END CATCH;
GO

IF OBJECT_ID(N'dbo.trgStation_TankPumpStartHistory',N'TR') IS NOT NULL
BEGIN
    -- Keep an already-installed trigger active until its replacement ALTER.
    PRINT N'Updating the existing pump-link history trigger.';
END
ELSE
    EXEC(N'CREATE TRIGGER dbo.trgStation_TankPumpStartHistory ON dbo.tblStation_TankPumpStart AFTER INSERT AS BEGIN SET NOCOUNT ON; END;');
GO
ALTER TRIGGER dbo.trgStation_TankPumpStartHistory
ON dbo.tblStation_TankPumpStart
AFTER INSERT
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS(SELECT 1 FROM inserted) RETURN;

    DECLARE @oldHistoryCeiling bigint;
    SELECT @oldHistoryCeiling=MAX(id) FROM dbo.tblStation_TankPumpLinkHistory;
    -- Capture every existing bill before the new link, including bills whose
    -- pump/material rows might later be changed by DELETE+INSERT editing.
    INSERT dbo.tblStation_TankSaleBillBoundary(st_EntryID,historyCeilingID)
        SELECT DISTINCT d.st_EntryID,@oldHistoryCeiling FROM dbo.tblStation_DailySalse d
        WHERE NOT EXISTS(SELECT 1 FROM dbo.tblStation_TankSaleBillBoundary b WITH(UPDLOCK,HOLDLOCK)
            WHERE b.st_EntryID=d.st_EntryID);

    -- Preserve origins against the OLD link history before any boundary is added.
    -- This includes existing sales exactly equal to the new previousRead.
    ;WITH source AS
    (
        SELECT d.st_EntryID,d.pumpID,d.materialID,MAX(CONVERT(decimal(28,9),d.currentRead)) AS currentRead
        FROM dbo.tblStation_DailySalse d
        WHERE EXISTS(SELECT 1 FROM inserted i WHERE i.pumpID=d.pumpID AND i.materialID=d.materialID)
        GROUP BY d.st_EntryID,d.pumpID,d.materialID
    )
    INSERT dbo.tblStation_TankSaleOrigin(st_EntryID,pumpID,materialID,tankID,linkID,historyCeilingID)
        SELECT s.st_EntryID,s.pumpID,s.materialID,h.tankID,h.id,b.historyCeilingID
        FROM source s INNER JOIN dbo.tblStation_TankSaleBillBoundary b ON b.st_EntryID=s.st_EntryID
        OUTER APPLY
        (
            SELECT TOP(1) x.id,x.tankID FROM dbo.tblStation_TankPumpLinkHistory x
            WHERE x.pumpID=s.pumpID AND x.materialID=s.materialID AND x.previousRead<=s.currentRead
                AND x.id<=b.historyCeilingID
            ORDER BY x.previousRead DESC,x.id DESC
        ) h
        WHERE NOT EXISTS(SELECT 1 FROM dbo.tblStation_TankSaleOrigin o WITH(UPDLOCK,HOLDLOCK)
            WHERE o.st_EntryID=s.st_EntryID AND o.pumpID=s.pumpID AND o.materialID=s.materialID);

    DECLARE @pump bigint,@material bigint,@tank bigint,@previous decimal(18,3),@selected bit,@user bigint;
    DECLARE @activeTank bigint,@activeID bigint;
    DECLARE linkRows CURSOR LOCAL FAST_FORWARD FOR
        SELECT pumpID,materialID,tankID,previousRead,isSelected,userID
        FROM inserted ORDER BY pumpID,materialID,UpdatedAt,tankID;
    OPEN linkRows;
    FETCH NEXT FROM linkRows INTO @pump,@material,@tank,@previous,@selected,@user;
    WHILE @@FETCH_STATUS=0
    BEGIN
        SET @activeTank=NULL;
        SET @activeID=NULL;
        SELECT TOP(1) @activeTank=tankID,@activeID=id
            FROM dbo.tblStation_TankPumpLinkHistory WITH(UPDLOCK,HOLDLOCK)
            WHERE pumpID=@pump AND materialID=@material ORDER BY id DESC;
        IF (@selected=1 AND (@activeTank IS NULL OR @activeTank<>@tank))
            OR (@selected=0 AND @activeTank=@tank)
        BEGIN
            INSERT dbo.tblStation_TankPumpLinkHistory(pumpID,materialID,tankID,sourceTankID,previousRead,isSelected,userID)
                VALUES(@pump,@material,CASE WHEN @selected=1 THEN @tank ELSE NULL END,@tank,@previous,@selected,@user);
        END;
        FETCH NEXT FROM linkRows INTO @pump,@material,@tank,@previous,@selected,@user;
    END;
    CLOSE linkRows;
    DEALLOCATE linkRows;
END;
GO

IF OBJECT_ID(N'dbo.uspStation_ReconcileTankDailySales',N'P') IS NOT NULL
BEGIN
    PRINT N'Updating the existing daily-sales consumer.';
END
ELSE
    EXEC(N'CREATE PROCEDURE dbo.uspStation_ReconcileTankDailySales AS BEGIN SET NOCOUNT ON; END;');
GO
ALTER PROCEDURE dbo.uspStation_ReconcileTankDailySales
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    IF @@TRANCOUNT<>0
    BEGIN
        RAISERROR(N'Tank consumption must run independently after the sales transaction has committed.',16,1);
        RETURN;
    END;
    DECLARE @syncLock int,@releaseResult int,@hasLock bit,@tank bigint,@lockedTank bigint;
    DECLARE @origin bigint,@material bigint,@quantity decimal(28,9),@movement bigint;
    DECLARE @movementDate datetime,@user bigint,@entry bigint,@pump bigint,@notes nvarchar(250);
    DECLARE @changed int,@removed int,@created int;
    SET @hasLock=0;
    SET @changed=0;
    SET @removed=0;
    SET @created=0;
    BEGIN TRY
        -- Session ownership serializes snapshots without involving the source
        -- transaction. A disconnected worker releases this lock automatically.
        EXEC @syncLock=sys.sp_getapplock @Resource=N'Station_System.TankDailySales.consumer',
            @LockMode=N'Exclusive',@LockOwner=N'Session',@LockTimeout=1000;
        IF @syncLock<0
        BEGIN
            SELECT CAST(0 AS bit) AS synchronized,N'Another consumer is running.' AS detail;
            RETURN;
        END;
        SET @hasLock=1;
        UPDATE dbo.tblStation_TankConsumptionSyncStatus SET lastAttempt=GETDATE() WHERE id=1;
        SET TRANSACTION ISOLATION LEVEL READ COMMITTED;

        -- Only committed source rows are read. No NOLOCK and no sales writes.
        CREATE TABLE #Sales
        (
            st_EntryID bigint NOT NULL,pumpID bigint NOT NULL,materialID bigint NOT NULL,
            quantity decimal(28,9) NOT NULL,currentRead decimal(28,9) NOT NULL,
            movementDate datetime NULL,userID bigint NULL,
            PRIMARY KEY(st_EntryID,pumpID,materialID)
        );
        INSERT #Sales(st_EntryID,pumpID,materialID,quantity,currentRead,movementDate,userID)
            SELECT d.st_EntryID,d.pumpID,d.materialID,
                CONVERT(decimal(28,9),SUM(CONVERT(decimal(28,9),d.deff))),
                MAX(CONVERT(decimal(28,9),d.currentRead)),MIN(e.TheDate),MAX(e.UserID)
            FROM dbo.tblStation_DailySalse d
            LEFT JOIN dbo.tblStation_Entries se ON se.id=d.st_EntryID
            LEFT JOIN dbo.tblEntries e ON e.ID=se.entryID
            GROUP BY d.st_EntryID,d.pumpID,d.materialID;

        BEGIN TRANSACTION;
        -- The existing transfer implementation locks tanks before its journal.
        -- Keep that same order, also matching the pump-start Save transaction.
        DECLARE tankRows CURSOR LOCAL FAST_FORWARD FOR SELECT id FROM dbo.tblStation_Tanks ORDER BY id;
        OPEN tankRows;
        FETCH NEXT FROM tankRows INTO @tank;
        WHILE @@FETCH_STATUS=0
        BEGIN
            SELECT @lockedTank=id FROM dbo.tblStation_Tanks WITH(UPDLOCK,HOLDLOCK) WHERE id=@tank;
            FETCH NEXT FROM tankRows INTO @tank;
        END;
        CLOSE tankRows;
        DEALLOCATE tankRows;

        DECLARE @billHistoryCeiling bigint;
        SELECT @billHistoryCeiling=MAX(id) FROM dbo.tblStation_TankPumpLinkHistory;
        INSERT dbo.tblStation_TankSaleBillBoundary(st_EntryID,historyCeilingID)
            SELECT DISTINCT s.st_EntryID,@billHistoryCeiling FROM #Sales s
            WHERE NOT EXISTS(SELECT 1 FROM dbo.tblStation_TankSaleBillBoundary b WITH(UPDLOCK,HOLDLOCK)
                WHERE b.st_EntryID=s.st_EntryID);

        INSERT dbo.tblStation_TankSaleOrigin(st_EntryID,pumpID,materialID,tankID,linkID,historyCeilingID)
            SELECT s.st_EntryID,s.pumpID,s.materialID,h.tankID,h.id,b.historyCeilingID
            FROM #Sales s INNER JOIN dbo.tblStation_TankSaleBillBoundary b ON b.st_EntryID=s.st_EntryID
            OUTER APPLY
            (
                SELECT TOP(1) x.id,x.tankID FROM dbo.tblStation_TankPumpLinkHistory x
                WHERE x.pumpID=s.pumpID AND x.materialID=s.materialID AND x.previousRead<=s.currentRead
                    AND x.id<=b.historyCeilingID
                ORDER BY x.previousRead DESC,x.id DESC
            ) h
            WHERE NOT EXISTS(SELECT 1 FROM dbo.tblStation_TankSaleOrigin o WITH(UPDLOCK,HOLDLOCK)
                WHERE o.st_EntryID=s.st_EntryID AND o.pumpID=s.pumpID AND o.materialID=s.materialID);

        -- A newly created bill below its first threshold may later be corrected.
        -- Only links that existed at bill creation can qualify; a matched disabled
        -- link (linkID present, tankID NULL) is already a frozen association.
        UPDATE o SET tankID=h.tankID,linkID=h.id
            FROM dbo.tblStation_TankSaleOrigin o
            INNER JOIN #Sales s ON s.st_EntryID=o.st_EntryID AND s.pumpID=o.pumpID AND s.materialID=o.materialID
            CROSS APPLY
            (
                SELECT TOP(1) x.id,x.tankID FROM dbo.tblStation_TankPumpLinkHistory x
                WHERE x.pumpID=o.pumpID AND x.materialID=o.materialID AND x.previousRead<=s.currentRead
                    AND x.id<=o.historyCeilingID
                ORDER BY x.previousRead DESC,x.id DESC
            ) h
            WHERE o.linkID IS NULL AND o.tankID IS NULL AND o.historyCeilingID IS NOT NULL;

        -- Remove only journal rows owned by this consumer. Origins remain forever
        -- so a bill edited by DELETE+INSERT retains its historical tank.
        CREATE TABLE #Remove(originID bigint NOT NULL PRIMARY KEY,movementID bigint NOT NULL);
        INSERT #Remove(originID,movementID)
            SELECT l.originID,l.movementID FROM dbo.tblStation_TankSaleMovementLink l
            INNER JOIN dbo.tblStation_TankSaleOrigin o ON o.id=l.originID
            LEFT JOIN #Sales s ON s.st_EntryID=o.st_EntryID AND s.pumpID=o.pumpID AND s.materialID=o.materialID
            WHERE s.st_EntryID IS NULL OR s.quantity=0 OR o.tankID IS NULL;
        DELETE l FROM dbo.tblStation_TankSaleMovementLink l INNER JOIN #Remove r ON r.originID=l.originID;
        DELETE m FROM dbo.tblStation_TankMovements m INNER JOIN #Remove r ON r.movementID=m.id;
        SET @removed=@@ROWCOUNT;

        UPDATE m SET direction=CASE WHEN s.quantity<0 THEN 1 ELSE -1 END,
            quantityLiters=ABS(s.quantity),movementDate=COALESCE(s.movementDate,m.movementDate),userID=s.userID
            FROM dbo.tblStation_TankMovements m
            INNER JOIN dbo.tblStation_TankSaleMovementLink l ON l.movementID=m.id
            INNER JOIN dbo.tblStation_TankSaleOrigin o ON o.id=l.originID
            INNER JOIN #Sales s ON s.st_EntryID=o.st_EntryID AND s.pumpID=o.pumpID AND s.materialID=o.materialID
            WHERE o.tankID IS NOT NULL AND s.quantity<>0 AND
                (m.direction<>CASE WHEN s.quantity<0 THEN 1 ELSE -1 END OR m.quantityLiters<>ABS(s.quantity)
                OR (s.movementDate IS NOT NULL AND m.movementDate<>s.movementDate)
                OR m.userID<>s.userID OR (m.userID IS NULL AND s.userID IS NOT NULL)
                OR (m.userID IS NOT NULL AND s.userID IS NULL));
        SET @changed=@@ROWCOUNT;

        DECLARE newRows CURSOR LOCAL FAST_FORWARD FOR
            SELECT o.id,o.tankID,o.materialID,s.quantity,s.movementDate,s.userID,o.st_EntryID,o.pumpID
            FROM dbo.tblStation_TankSaleOrigin o
            INNER JOIN #Sales s ON s.st_EntryID=o.st_EntryID AND s.pumpID=o.pumpID AND s.materialID=o.materialID
            WHERE o.tankID IS NOT NULL AND s.quantity<>0
                AND NOT EXISTS(SELECT 1 FROM dbo.tblStation_TankSaleMovementLink l WHERE l.originID=o.id)
            ORDER BY o.id;
        OPEN newRows;
        FETCH NEXT FROM newRows INTO @origin,@tank,@material,@quantity,@movementDate,@user,@entry,@pump;
        WHILE @@FETCH_STATUS=0
        BEGIN
            SET @notes=N'فاتورة البيع اليومي '+CONVERT(nvarchar(30),@entry)+N'؛ المضخة '+CONVERT(nvarchar(30),@pump);
            INSERT dbo.tblStation_TankMovements
                (tankID,materialID,direction,quantityLiters,movementDate,movementMethod,relatedTankID,operationID,userID,notes)
                VALUES(@tank,@material,CASE WHEN @quantity<0 THEN 1 ELSE -1 END,ABS(@quantity),
                    COALESCE(@movementDate,GETDATE()),N'بيع يومي',NULL,NULL,@user,@notes);
            SET @movement=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.tblStation_TankSaleMovementLink(originID,movementID) VALUES(@origin,@movement);
            SET @created=@created+1;
            FETCH NEXT FROM newRows INTO @origin,@tank,@material,@quantity,@movementDate,@user,@entry,@pump;
        END;
        CLOSE newRows;
        DEALLOCATE newRows;

        -- availableLiters is a legacy constrained cache. Journal-based tank
        -- screens/reports show the true balance, including a deficit, directly.
        UPDATE dbo.tblStation_TankConsumptionSyncStatus SET lastSuccess=GETDATE(),lastError=NULL WHERE id=1;
        COMMIT TRANSACTION;
        EXEC @releaseResult=sys.sp_releaseapplock @Resource=N'Station_System.TankDailySales.consumer',@LockOwner=N'Session';
        SET @hasLock=0;
        SELECT CAST(1 AS bit) AS synchronized,@created AS created,@changed AS updated,@removed AS removed;
    END TRY
    BEGIN CATCH
        IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
        DECLARE @syncError nvarchar(2000);
        SET @syncError=ERROR_MESSAGE();
        BEGIN TRY
            UPDATE dbo.tblStation_TankConsumptionSyncStatus
                SET lastError=@syncError,errorCount=errorCount+1 WHERE id=1;
        END TRY
        BEGIN CATCH
            -- The host also persists the error outside the database.
            SET @releaseResult=0;
        END CATCH;
        IF @hasLock=1
            EXEC @releaseResult=sys.sp_releaseapplock @Resource=N'Station_System.TankDailySales.consumer',@LockOwner=N'Session';
        RAISERROR(N'%s',16,1,@syncError);
    END CATCH;
END;
GO

IF OBJECT_ID(N'dbo.uspStation_RecordTankConsumptionError',N'P') IS NOT NULL
BEGIN
    PRINT N'Updating the consumer error recorder.';
END
ELSE
    EXEC(N'CREATE PROCEDURE dbo.uspStation_RecordTankConsumptionError @message nvarchar(2000) AS BEGIN SET NOCOUNT ON; END;');
GO
ALTER PROCEDURE dbo.uspStation_RecordTankConsumptionError @message nvarchar(2000)
AS
BEGIN
    SET NOCOUNT ON;
    UPDATE dbo.tblStation_TankConsumptionSyncStatus SET lastAttempt=GETDATE(),lastError=@message,errorCount=errorCount+1 WHERE id=1;
END;
GO

GO
-- Event driven tank consumption, SQL Server 2008 R2+. Run after the V1 schema
-- migration batch, with the retired polling worker stopped. GO batches may be
-- executed inside one caller-owned transaction.
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF COL_LENGTH(N'dbo.tblStation_TankPumpLinkHistory',N'currentRead') IS NULL
    ALTER TABLE dbo.tblStation_TankPumpLinkHistory ADD currentRead decimal(18,3) NULL;
IF COL_LENGTH(N'dbo.tblStation_TankPumpLinkHistory',N'EffectiveAt') IS NULL
    ALTER TABLE dbo.tblStation_TankPumpLinkHistory ADD EffectiveAt datetime2(3) NULL;
IF COL_LENGTH(N'dbo.tblStation_TankPumpLinkHistory',N'isDeleted') IS NULL
    ALTER TABLE dbo.tblStation_TankPumpLinkHistory ADD isDeleted bit NOT NULL CONSTRAINT DF_TankLink_deleted DEFAULT(0);
IF COL_LENGTH(N'dbo.tblStation_TankSaleOrigin',N'algorithmVersion') IS NULL
    ALTER TABLE dbo.tblStation_TankSaleOrigin ADD algorithmVersion tinyint NOT NULL CONSTRAINT DF_TankOrigin_algorithm DEFAULT(1);
GO
UPDATE h SET currentRead=COALESCE(s.currentRead,h.previousRead),EffectiveAt=h.createdAt
FROM dbo.tblStation_TankPumpLinkHistory h
LEFT JOIN dbo.tblStation_TankPumpStart s ON s.tankID=h.sourceTankID AND s.pumpID=h.pumpID
    AND s.materialID=h.materialID AND s.previousRead=h.previousRead
    AND h.id=(SELECT MAX(x.id) FROM dbo.tblStation_TankPumpLinkHistory x WHERE x.pumpID=h.pumpID AND x.materialID=h.materialID)
WHERE h.currentRead IS NULL;
UPDATE dbo.tblStation_TankPumpLinkHistory SET EffectiveAt=createdAt WHERE EffectiveAt IS NULL;
IF OBJECT_ID(N'dbo.tblStation_TankSaleLinkSnapshot',N'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblStation_TankSaleLinkSnapshot
    (
        originID bigint NOT NULL,historyID bigint NOT NULL,tankID bigint NULL,startRead decimal(18,3) NOT NULL,
        CONSTRAINT PK_TankSaleLinkSnapshot PRIMARY KEY(originID,historyID),
        CONSTRAINT FK_TankSaleLinkSnapshot_origin FOREIGN KEY(originID) REFERENCES dbo.tblStation_TankSaleOrigin(id),
        CONSTRAINT FK_TankSaleLinkSnapshot_history FOREIGN KEY(historyID) REFERENCES dbo.tblStation_TankPumpLinkHistory(id),
        CONSTRAINT FK_TankSaleLinkSnapshot_tank FOREIGN KEY(tankID) REFERENCES dbo.tblStation_Tanks(id)
    );
END;
IF OBJECT_ID(N'dbo.tblStation_TankSaleAllocatedMovement',N'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblStation_TankSaleAllocatedMovement
    (
        originID bigint NOT NULL,tankID bigint NOT NULL,movementID bigint NOT NULL,
        CONSTRAINT PK_TankSaleAllocatedMovement PRIMARY KEY(originID,tankID),
        CONSTRAINT UQ_TankSaleAllocatedMovement_movement UNIQUE(movementID),
        CONSTRAINT FK_TankSaleAllocatedMovement_origin FOREIGN KEY(originID) REFERENCES dbo.tblStation_TankSaleOrigin(id),
        CONSTRAINT FK_TankSaleAllocatedMovement_tank FOREIGN KEY(tankID) REFERENCES dbo.tblStation_Tanks(id),
        CONSTRAINT FK_TankSaleAllocatedMovement_movement FOREIGN KEY(movementID) REFERENCES dbo.tblStation_TankMovements(id)
    );
END;
INSERT dbo.tblStation_TankSaleAllocatedMovement(originID,tankID,movementID)
SELECT l.originID,o.tankID,l.movementID FROM dbo.tblStation_TankSaleMovementLink l
JOIN dbo.tblStation_TankSaleOrigin o ON o.id=l.originID
WHERE o.tankID IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.tblStation_TankSaleAllocatedMovement a WHERE a.originID=l.originID AND a.tankID=o.tankID);
-- The old table is retained for rollback, but ownership now belongs solely to V2.
IF OBJECT_ID(N'dbo.trgStation_TankPumpStartHistory',N'TR') IS NOT NULL DROP TRIGGER dbo.trgStation_TankPumpStartHistory;
GO
IF OBJECT_ID(N'dbo.usp_Station_SaveTankPumpLink',N'P') IS NULL EXEC(N'CREATE PROCEDURE dbo.usp_Station_SaveTankPumpLink AS RETURN;');
GO
ALTER PROCEDURE dbo.usp_Station_SaveTankPumpLink
    @TankID bigint,@PumpID bigint,@MaterialID bigint,@IsSelected bit,
    @PreviousRead decimal(18,3),@CurrentRead decimal(18,3)=NULL,@EffectiveAt datetime2(3)=NULL,@UserID bigint=NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    DECLARE @own bit,@lock int,@oldID bigint,@oldTank bigint,@oldRead decimal(18,3),@oldPrevious decimal(18,3),@oldAt datetime2(3),@newID bigint;
    SET @own=CASE WHEN @@TRANCOUNT=0 THEN 1 ELSE 0 END;
    IF @EffectiveAt IS NULL SET @EffectiveAt=GETDATE();
    BEGIN TRY
        IF @own=1 BEGIN TRANSACTION;
        EXEC @lock=sys.sp_getapplock @Resource=N'Station_System.TankDailySales.events',@LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=30000;
        IF @lock<0 RAISERROR(N'تعذر حفظ الربط؛ أعد المحاولة.',16,1);
        IF NOT EXISTS(SELECT 1 FROM dbo.tblStation_Tanks WHERE id=@TankID AND materialID=@MaterialID)
            OR NOT EXISTS(SELECT 1 FROM dbo.tblPumps WHERE id=@PumpID AND materialID=@MaterialID)
            RAISERROR(N'مادة المضخة يجب أن تطابق مادة الخزان.',16,1);
        SELECT TOP(1) @oldID=id,@oldTank=tankID,@oldRead=currentRead,@oldPrevious=previousRead,@oldAt=EffectiveAt
            FROM dbo.tblStation_TankPumpLinkHistory WITH(UPDLOCK,HOLDLOCK)
            WHERE pumpID=@PumpID AND materialID=@MaterialID AND isDeleted=0 ORDER BY id DESC;
        IF @IsSelected=0 AND (@oldTank IS NULL OR @oldTank<>@TankID)
        BEGIN
            IF @own=1 COMMIT;
            RETURN;
        END;
        IF @PreviousRead<0 OR (@IsSelected=1 AND @CurrentRead IS NULL) OR (@CurrentRead IS NOT NULL AND @CurrentRead<@PreviousRead)
            RAISERROR(N'القراءة الحالية يجب ألا تقل عن القراءة السابقة.',16,1);
        IF @CurrentRead IS NULL SET @CurrentRead=COALESCE(@oldRead,@PreviousRead);
        IF @oldID IS NOT NULL AND (@CurrentRead<@oldRead OR @EffectiveAt<@oldAt)
            RAISERROR(N'تاريخ الربط وقراءة التحويل يجب ألا يسبقا آخر ربط لهذه المضخة.',16,1);
        IF @IsSelected=1 AND @oldTank=@TankID AND @oldRead=@CurrentRead AND @oldPrevious=@PreviousRead AND @oldAt=@EffectiveAt
            SET @newID=@oldID;
        ELSE
        BEGIN
            INSERT dbo.tblStation_TankPumpLinkHistory(pumpID,materialID,tankID,sourceTankID,previousRead,currentRead,isSelected,userID,EffectiveAt)
            VALUES(@PumpID,@MaterialID,CASE WHEN @IsSelected=1 THEN @TankID ELSE NULL END,@TankID,@PreviousRead,@CurrentRead,@IsSelected,@UserID,@EffectiveAt);
            SET @newID=SCOPE_IDENTITY();
        END;
        UPDATE dbo.tblStation_TankPumpStart SET isSelected=0 WHERE pumpID=@PumpID AND materialID=@MaterialID AND tankID<>@TankID;
        UPDATE dbo.tblStation_TankPumpStart SET materialID=@MaterialID,isSelected=@IsSelected,previousRead=@PreviousRead,currentRead=@CurrentRead,userID=COALESCE(@UserID,userID),UpdatedAt=@EffectiveAt
            WHERE tankID=@TankID AND pumpID=@PumpID;
        IF @@ROWCOUNT=0 INSERT dbo.tblStation_TankPumpStart(tankID,pumpID,materialID,isSelected,previousRead,currentRead,userID,UpdatedAt)
            VALUES(@TankID,@PumpID,@MaterialID,@IsSelected,@PreviousRead,@CurrentRead,COALESCE(@UserID,0),@EffectiveAt);
        IF @own=1 COMMIT;
        SELECT @newID AS LinkID;
    END TRY
    BEGIN CATCH
        IF @own=1 AND XACT_STATE()<>0 ROLLBACK;
        DECLARE @error nvarchar(2000); SET @error=ERROR_MESSAGE(); RAISERROR(N'%s',16,1,@error);
    END CATCH;
END;
GO
IF OBJECT_ID(N'dbo.usp_Station_EditTankPumpLink',N'P') IS NULL EXEC(N'CREATE PROCEDURE dbo.usp_Station_EditTankPumpLink AS RETURN;');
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
IF OBJECT_ID(N'dbo.usp_Station_DeleteTankPumpLink',N'P') IS NULL EXEC(N'CREATE PROCEDURE dbo.usp_Station_DeleteTankPumpLink AS RETURN;');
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
IF OBJECT_ID(N'dbo.uspStation_ApplyTankDailySalesKeys',N'P') IS NULL EXEC(N'CREATE PROCEDURE dbo.uspStation_ApplyTankDailySalesKeys AS RETURN;');
GO
ALTER PROCEDURE dbo.uspStation_ApplyTankDailySalesKeys
AS
BEGIN
    SET NOCOUNT ON;
    -- #TankDailySalesKeys is populated exclusively from inserted/deleted by the trigger.
    DECLARE @lock int,@ceiling bigint;
    EXEC @lock=sys.sp_getapplock @Resource=N'Station_System.TankDailySales.events',@LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=30000;
    IF @lock<0 BEGIN RAISERROR(N'تعذر تسجيل استهلاك الخزانات؛ أعد حفظ البيع.',16,1); RETURN; END;
    SELECT @ceiling=MAX(id) FROM dbo.tblStation_TankPumpLinkHistory;
    INSERT dbo.tblStation_TankSaleBillBoundary(st_EntryID,historyCeilingID)
        SELECT DISTINCT k.st_EntryID,@ceiling FROM #TankDailySalesKeys k
        WHERE EXISTS(SELECT 1 FROM dbo.tblStation_DailySalse d WHERE d.st_EntryID=k.st_EntryID)
        AND NOT EXISTS(SELECT 1 FROM dbo.tblStation_TankSaleBillBoundary b WITH(UPDLOCK,HOLDLOCK) WHERE b.st_EntryID=k.st_EntryID);
    DECLARE @newOrigins TABLE(id bigint PRIMARY KEY);
    INSERT dbo.tblStation_TankSaleOrigin(st_EntryID,pumpID,materialID,tankID,linkID,historyCeilingID,algorithmVersion)
        OUTPUT inserted.id INTO @newOrigins(id)
        SELECT k.st_EntryID,k.pumpID,k.materialID,NULL,NULL,b.historyCeilingID,2
        FROM #TankDailySalesKeys k JOIN dbo.tblStation_TankSaleBillBoundary b ON b.st_EntryID=k.st_EntryID
        WHERE EXISTS(SELECT 1 FROM dbo.tblStation_DailySalse d WHERE d.st_EntryID=k.st_EntryID AND d.pumpID=k.pumpID AND d.materialID=k.materialID)
        AND NOT EXISTS(SELECT 1 FROM dbo.tblStation_TankSaleOrigin o WITH(UPDLOCK,HOLDLOCK) WHERE o.st_EntryID=k.st_EntryID AND o.pumpID=k.pumpID AND o.materialID=k.materialID);
    INSERT dbo.tblStation_TankSaleLinkSnapshot(originID,historyID,tankID,startRead)
        SELECT o.id,h.id,h.tankID,h.currentRead FROM @newOrigins n JOIN dbo.tblStation_TankSaleOrigin o ON o.id=n.id
        JOIN dbo.tblStation_TankPumpLinkHistory h ON h.pumpID=o.pumpID AND h.materialID=o.materialID
            AND h.id<=o.historyCeilingID AND h.isDeleted=0;

    CREATE TABLE #Desired(originID bigint NOT NULL,tankID bigint NOT NULL,materialID bigint NOT NULL,quantity decimal(28,9) NOT NULL,movementDate datetime2(3) NULL,userID bigint NULL,PRIMARY KEY(originID,tankID));
    -- Each source row is split at the immutable counter boundaries captured when
    -- its bill was first saved. The source deff is conserved across mapped and
    -- unmapped intervals, including fractional and negative correction rows.
    ;WITH Rows AS
    (
        SELECT o.id AS originID,o.algorithmVersion,o.tankID AS legacyTank,o.materialID,d.id AS saleID,
            CONVERT(decimal(28,9),d.deff) AS quantity,
            CONVERT(decimal(28,9),CASE WHEN d.currentRead>=d.perRead THEN d.perRead ELSE d.currentRead END) AS lo,
            CONVERT(decimal(28,9),CASE WHEN d.currentRead>=d.perRead THEN d.currentRead ELSE d.perRead END) AS hi,
            CONVERT(decimal(28,9),d.currentRead) AS currentRead,e.TheDate AS movementDate,e.UserID
        FROM #TankDailySalesKeys k JOIN dbo.tblStation_TankSaleOrigin o ON o.st_EntryID=k.st_EntryID AND o.pumpID=k.pumpID AND o.materialID=k.materialID
        JOIN dbo.tblStation_DailySalse d ON d.st_EntryID=k.st_EntryID AND d.pumpID=k.pumpID AND d.materialID=k.materialID
        LEFT JOIN dbo.tblStation_Entries se ON se.id=d.st_EntryID LEFT JOIN dbo.tblEntries e ON e.ID=se.entryID
    ), Segments AS
    (
        SELECT s.originID,s.historyID,s.tankID,s.startRead,
            (SELECT MIN(t.startRead) FROM dbo.tblStation_TankSaleLinkSnapshot t WHERE t.originID=s.originID
                AND (t.startRead>s.startRead OR (t.startRead=s.startRead AND t.historyID>s.historyID))) AS nextRead,
            CASE WHEN EXISTS(SELECT 1 FROM dbo.tblStation_TankSaleLinkSnapshot t WHERE t.originID=s.originID AND t.startRead=s.startRead AND t.historyID>s.historyID) THEN 1 ELSE 0 END AS superseded
        FROM dbo.tblStation_TankSaleLinkSnapshot s
    ), Pieces AS
    (
        SELECT r.originID,r.materialID,s.tankID,r.movementDate,r.UserID,r.saleID,
            r.quantity AS sourceQuantity,r.hi-r.lo AS readingSpan,q.overlap AS mappedSpan,s.historyID AS pieceOrder,
            CONVERT(decimal(28,9),CASE
                WHEN q.overlap<=0 THEN 0
                WHEN q.overlap=r.hi-r.lo THEN r.quantity
                WHEN r.quantity=r.hi-r.lo THEN q.overlap
                WHEN r.quantity=-(r.hi-r.lo) THEN -q.overlap
                ELSE r.quantity * CONVERT(decimal(18,12),
                    CONVERT(float,q.overlap)/NULLIF(CONVERT(float,r.hi-r.lo),0))
                END) AS quantity
        FROM Rows r JOIN Segments s ON s.originID=r.originID AND s.tankID IS NOT NULL AND s.superseded=0
        CROSS APPLY(SELECT (CASE WHEN s.nextRead IS NULL OR s.nextRead>r.hi THEN r.hi ELSE s.nextRead END)-
            (CASE WHEN s.startRead<r.lo THEN r.lo ELSE s.startRead END) AS overlap) q
        WHERE r.algorithmVersion=2 AND r.hi>r.lo AND q.overlap>0
        UNION ALL
        SELECT r.originID,r.materialID,h.tankID,r.movementDate,r.UserID,r.saleID,r.quantity,
            CONVERT(decimal(28,9),0),CONVERT(decimal(28,9),0),h.historyID,r.quantity FROM Rows r
        CROSS APPLY(SELECT TOP(1) s.tankID,s.historyID FROM dbo.tblStation_TankSaleLinkSnapshot s WHERE s.originID=r.originID AND s.startRead<=r.currentRead ORDER BY s.startRead DESC,s.historyID DESC) h
        WHERE r.algorithmVersion=2 AND r.hi=r.lo AND h.tankID IS NOT NULL
        UNION ALL
        SELECT r.originID,r.materialID,r.legacyTank,r.movementDate,r.UserID,r.saleID,r.quantity,
            CONVERT(decimal(28,9),0),CONVERT(decimal(28,9),0),CONVERT(bigint,0),r.quantity FROM Rows r WHERE r.algorithmVersion=1 AND r.legacyTank IS NOT NULL
    ), Rounded AS
    (
        SELECT p.*,
            SUM(quantity) OVER(PARTITION BY originID,saleID) AS roundedTotal,
            SUM(mappedSpan) OVER(PARTITION BY originID,saleID) AS mappedTotal,
            ROW_NUMBER() OVER(PARTITION BY originID,saleID ORDER BY pieceOrder DESC) AS piecePosition
        FROM Pieces p
    ), Conserved AS
    (
        -- A source deff can differ from its counter span (correction rows).
        -- Assign the final rounding residue to the last mapped interval when
        -- the whole counter span is linked, conserving that source deff exactly.
        SELECT originID,materialID,tankID,movementDate,UserID,
            quantity+CASE WHEN piecePosition=1 AND mappedTotal=readingSpan THEN sourceQuantity-roundedTotal ELSE 0 END AS quantity
        FROM Rounded
    )
    INSERT #Desired(originID,tankID,materialID,quantity,movementDate,userID)
        SELECT originID,tankID,materialID,CONVERT(decimal(28,9),SUM(quantity)),MIN(movementDate),MAX(UserID)
        FROM Conserved GROUP BY originID,tankID,materialID HAVING SUM(quantity)<>0;

    DECLARE @remove TABLE(movementID bigint PRIMARY KEY);
    INSERT @remove(movementID) SELECT a.movementID FROM dbo.tblStation_TankSaleAllocatedMovement a
        JOIN dbo.tblStation_TankSaleOrigin o ON o.id=a.originID
        JOIN #TankDailySalesKeys k ON k.st_EntryID=o.st_EntryID AND k.pumpID=o.pumpID AND k.materialID=o.materialID
        WHERE NOT EXISTS(SELECT 1 FROM #Desired x WHERE x.originID=a.originID AND x.tankID=a.tankID);
    -- Legacy references must also be removed before deleting their journal row.
    DELETE l FROM dbo.tblStation_TankSaleMovementLink l JOIN @remove r ON r.movementID=l.movementID;
    DELETE a FROM dbo.tblStation_TankSaleAllocatedMovement a JOIN @remove r ON r.movementID=a.movementID;
    DELETE m FROM dbo.tblStation_TankMovements m JOIN @remove r ON r.movementID=m.id;
    UPDATE m SET direction=CASE WHEN x.quantity<0 THEN 1 ELSE -1 END,quantityLiters=ABS(x.quantity),movementDate=COALESCE(x.movementDate,m.movementDate),userID=x.userID
        FROM dbo.tblStation_TankMovements m JOIN dbo.tblStation_TankSaleAllocatedMovement a ON a.movementID=m.id
        JOIN #Desired x ON x.originID=a.originID AND x.tankID=a.tankID
        WHERE m.direction<>CASE WHEN x.quantity<0 THEN 1 ELSE -1 END OR m.quantityLiters<>ABS(x.quantity)
        OR (x.movementDate IS NOT NULL AND m.movementDate<>x.movementDate)
        OR ISNULL(m.userID,-1)<>ISNULL(x.userID,-1);
    -- MERGE OUTPUT associates each inserted identity with its source origin,
    -- avoiding a row-by-row journal cursor and covering multirow sales statements.
    DECLARE @createdMovements TABLE(originID bigint NOT NULL,tankID bigint NOT NULL,movementID bigint NOT NULL);
    MERGE dbo.tblStation_TankMovements AS target
    USING(SELECT x.*,o.st_EntryID,o.pumpID FROM #Desired x JOIN dbo.tblStation_TankSaleOrigin o ON o.id=x.originID
        WHERE NOT EXISTS(SELECT 1 FROM dbo.tblStation_TankSaleAllocatedMovement a WHERE a.originID=x.originID AND a.tankID=x.tankID)) AS source
    ON 1=0
    WHEN NOT MATCHED THEN INSERT(tankID,materialID,direction,quantityLiters,movementDate,movementMethod,relatedTankID,operationID,userID,notes)
        VALUES(source.tankID,source.materialID,CASE WHEN source.quantity<0 THEN 1 ELSE -1 END,ABS(source.quantity),COALESCE(source.movementDate,GETDATE()),N'بيع يومي',NULL,NULL,source.userID,
        N'فاتورة البيع اليومي '+CONVERT(nvarchar(30),source.st_EntryID)+N'؛ المضخة '+CONVERT(nvarchar(30),source.pumpID))
    OUTPUT source.originID,source.tankID,inserted.id INTO @createdMovements(originID,tankID,movementID);
    INSERT dbo.tblStation_TankSaleAllocatedMovement(originID,tankID,movementID) SELECT originID,tankID,movementID FROM @createdMovements;
    UPDATE dbo.tblStation_TankConsumptionSyncStatus SET lastAttempt=GETDATE(),lastSuccess=GETDATE(),lastError=NULL WHERE id=1;
END;
GO
-- Correct V1 attributed bills once, preserving excluded pre-install bills.
DECLARE @migrate TABLE(originID bigint PRIMARY KEY);
INSERT @migrate SELECT o.id FROM dbo.tblStation_TankSaleOrigin o LEFT JOIN dbo.tblStation_TankSaleBillBoundary b ON b.st_EntryID=o.st_EntryID
    WHERE o.algorithmVersion=1 AND COALESCE(o.historyCeilingID,b.historyCeilingID,o.linkID) IS NOT NULL;
UPDATE o SET historyCeilingID=COALESCE(o.historyCeilingID,b.historyCeilingID,o.linkID),algorithmVersion=2
    FROM dbo.tblStation_TankSaleOrigin o JOIN @migrate n ON n.originID=o.id LEFT JOIN dbo.tblStation_TankSaleBillBoundary b ON b.st_EntryID=o.st_EntryID;
INSERT dbo.tblStation_TankSaleLinkSnapshot(originID,historyID,tankID,startRead)
    SELECT o.id,h.id,h.tankID,h.currentRead FROM @migrate n JOIN dbo.tblStation_TankSaleOrigin o ON o.id=n.originID
    JOIN dbo.tblStation_TankPumpLinkHistory h ON h.pumpID=o.pumpID AND h.materialID=o.materialID AND h.id<=o.historyCeilingID AND h.isDeleted=0;
CREATE TABLE #TankDailySalesKeys(st_EntryID bigint NOT NULL,pumpID bigint NOT NULL,materialID bigint NOT NULL,PRIMARY KEY(st_EntryID,pumpID,materialID));
INSERT #TankDailySalesKeys SELECT o.st_EntryID,o.pumpID,o.materialID FROM @migrate n JOIN dbo.tblStation_TankSaleOrigin o ON o.id=n.originID;
IF EXISTS(SELECT 1 FROM #TankDailySalesKeys)
BEGIN
    DECLARE @migrationOwn bit; SET @migrationOwn=CASE WHEN @@TRANCOUNT=0 THEN 1 ELSE 0 END;
    IF @migrationOwn=1 BEGIN TRANSACTION;
    EXEC dbo.uspStation_ApplyTankDailySalesKeys;
    IF @migrationOwn=1 COMMIT;
END;
DROP TABLE #TankDailySalesKeys;
GO
IF OBJECT_ID(N'dbo.trgStation_TankDailySalesConsumption',N'TR') IS NULL EXEC(N'CREATE TRIGGER dbo.trgStation_TankDailySalesConsumption ON dbo.tblStation_DailySalse AFTER INSERT AS RETURN;');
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
IF OBJECT_ID(N'dbo.uspStation_ReconcileTankDailySales',N'P') IS NULL EXEC(N'CREATE PROCEDURE dbo.uspStation_ReconcileTankDailySales AS RETURN;');
GO
ALTER PROCEDURE dbo.uspStation_ReconcileTankDailySales
AS
BEGIN
    SET NOCOUNT ON;
    -- Compatibility guard: an accidentally running V1 worker performs no scans.
    SELECT CAST(1 AS bit) AS synchronized,N'Event driven; the sales trigger records consumption.' AS detail;
END;
GO
