-- API station schema, extracted from read-only Desktop TankRepository/TankConsumptionRepository. Run GO batches on one caller transaction.

SET XACT_ABORT ON;
DECLARE @lockResult int;
EXEC @lockResult = sys.sp_getapplock
    @Resource = N'Station_System.tblStation_Tanks.schema',
    @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 10000;
IF @lockResult < 0
BEGIN
    RAISERROR(N'تعذر تهيئة جدول الخزانات؛ أعد المحاولة.', 16, 1);
    RETURN;
END;
IF OBJECT_ID(N'dbo.tblStation_Tanks', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblStation_Tanks
    (
        id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_tblStation_Tanks PRIMARY KEY,
        tankName nvarchar(150) NOT NULL,
        materialID bigint NOT NULL,
        capacityLiters decimal(18,3) NOT NULL,
        availableLiters decimal(18,3) NOT NULL,
        CreatedAt datetime NOT NULL CONSTRAINT DF_tblStation_Tanks_CreatedAt DEFAULT (GETDATE()),
        UpdatedAt datetime NOT NULL CONSTRAINT DF_tblStation_Tanks_UpdatedAt DEFAULT (GETDATE()),
        CONSTRAINT UQ_tblStation_Tanks_tankName UNIQUE (tankName),
        CONSTRAINT FK_tblStation_Tanks_tblMaterials FOREIGN KEY (materialID) REFERENCES dbo.tblMaterials(id),
        CONSTRAINT CK_tblStation_Tanks_tankName CHECK (LEN(LTRIM(RTRIM(tankName))) > 0),
        CONSTRAINT CK_tblStation_Tanks_capacityLiters CHECK (capacityLiters > 0),
        CONSTRAINT CK_tblStation_Tanks_availableLiters CHECK (availableLiters >= 0 AND availableLiters <= capacityLiters)
    );
END;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.tblStation_Tanks') AND name=N'UX_tblStation_Tanks_id_material')
    CREATE UNIQUE INDEX UX_tblStation_Tanks_id_material ON dbo.tblStation_Tanks(id,materialID);
IF OBJECT_ID(N'dbo.tblStation_TankMovements', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblStation_TankMovements
    (
        id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_tblStation_TankMovements PRIMARY KEY,
        tankID bigint NOT NULL,
        materialID bigint NOT NULL,
        direction smallint NOT NULL,
        quantityLiters decimal(18,3) NOT NULL,
        movementDate datetime2(3) NOT NULL CONSTRAINT DF_tblStation_TankMovements_date DEFAULT(GETDATE()),
        movementMethod nvarchar(100) NOT NULL,
        relatedTankID bigint NULL,
        operationID uniqueidentifier NULL,
        userID bigint NULL,
        notes nvarchar(250) NULL,
        CONSTRAINT FK_tblStation_TankMovements_tankMaterial FOREIGN KEY(tankID,materialID) REFERENCES dbo.tblStation_Tanks(id,materialID),
        CONSTRAINT FK_tblStation_TankMovements_relatedTank FOREIGN KEY(relatedTankID) REFERENCES dbo.tblStation_Tanks(id),
        CONSTRAINT FK_tblStation_TankMovements_material FOREIGN KEY(materialID) REFERENCES dbo.tblMaterials(id),
        CONSTRAINT CK_tblStation_TankMovements_direction CHECK(direction IN (-1,1)),
        CONSTRAINT CK_tblStation_TankMovements_quantity CHECK(quantityLiters>0),
        CONSTRAINT CK_tblStation_TankMovements_method CHECK(LEN(LTRIM(RTRIM(movementMethod)))>0)
    );
    CREATE INDEX IX_tblStation_TankMovements_tankDate ON dbo.tblStation_TankMovements(tankID,movementDate,id)
        INCLUDE(materialID,direction,quantityLiters,movementMethod);
    CREATE UNIQUE INDEX UX_tblStation_TankMovements_operation ON dbo.tblStation_TankMovements(operationID,tankID)
        WHERE operationID IS NOT NULL;
    -- Existing quantities form a baseline on migration day; old transfer history is not invented.
    INSERT INTO dbo.tblStation_TankMovements(tankID,materialID,direction,quantityLiters,movementDate,movementMethod,notes)
        SELECT id,materialID,1,availableLiters,GETDATE(),N'رصيد افتتاحي',N'رصيد الخزان عند تهيئة سجل الحركات'
        FROM dbo.tblStation_Tanks WITH(UPDLOCK,HOLDLOCK) WHERE availableLiters>0;
END;
GO

SET XACT_ABORT ON;
DECLARE @lockResult int;
EXEC @lockResult = sys.sp_getapplock @Resource=N'Station_System.tblStation_TankPumpStart.schema',
    @LockMode=N'Exclusive', @LockOwner=N'Transaction', @LockTimeout=10000;
IF @lockResult < 0 BEGIN RAISERROR(N'تعذر تهيئة ربط المضخات بالخزانات؛ أعد المحاولة.',16,1); RETURN; END;
IF OBJECT_ID(N'dbo.tblStation_TankPumpStart',N'U') IS NULL
BEGIN
    CREATE TABLE dbo.tblStation_TankPumpStart
    (
        tankID bigint NOT NULL,
        pumpID bigint NOT NULL,
        materialID bigint NOT NULL,
        isSelected bit NOT NULL,
        previousRead decimal(18,3) NOT NULL,
        currentRead decimal(18,3) NULL,
        quantity AS (currentRead-previousRead) PERSISTED,
        userID bigint NOT NULL,
        UpdatedAt datetime NOT NULL CONSTRAINT DF_tblStation_TankPumpStart_UpdatedAt DEFAULT(GETDATE()),
        CONSTRAINT PK_tblStation_TankPumpStart PRIMARY KEY(tankID,pumpID),
        CONSTRAINT FK_tblStation_TankPumpStart_Tanks FOREIGN KEY(tankID) REFERENCES dbo.tblStation_Tanks(id),
        CONSTRAINT FK_tblStation_TankPumpStart_Pumps FOREIGN KEY(pumpID) REFERENCES dbo.tblPumps(id),
        CONSTRAINT FK_tblStation_TankPumpStart_Materials FOREIGN KEY(materialID) REFERENCES dbo.tblMaterials(id),
        CONSTRAINT CK_tblStation_TankPumpStart_Reads CHECK(previousRead>=0 AND (currentRead IS NULL OR currentRead>=previousRead)
            AND (isSelected=0 OR currentRead IS NOT NULL))
    );
END;
GO

