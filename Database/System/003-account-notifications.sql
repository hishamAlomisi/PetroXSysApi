-- SQL Server 2008 R2 and later. Creates configuration and a queue only; does not send messages.
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET QUOTED_IDENTIFIER ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
BEGIN TRY
    BEGIN TRANSACTION;
    DECLARE @lockResult int;
    EXEC @lockResult=sys.sp_getapplock @Resource=N'PetroX.AccountNotifications.Schema.v1',@LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=30000;
    IF @lockResult<0 RAISERROR(N'تعذر قفل تهيئة إشعارات الحسابات.',16,1);

    IF OBJECT_ID(N'dbo.tblAccountNotifications',N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.tblAccountNotifications
        (
            id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_tblAccountNotifications PRIMARY KEY,
            accountID bigint NOT NULL,
            groupName nvarchar(200) NOT NULL CONSTRAINT DF_tblAccountNotifications_Group DEFAULT(N''),
            allDocuments bit NOT NULL CONSTRAINT DF_tblAccountNotifications_All DEFAULT(0),
            smsEnabled bit NOT NULL CONSTRAINT DF_tblAccountNotifications_SMS DEFAULT(0),
            whatsAppEnabled bit NOT NULL CONSTRAINT DF_tblAccountNotifications_WhatsApp DEFAULT(0),
            sendDocumentImage bit NOT NULL CONSTRAINT DF_tblAccountNotifications_Image DEFAULT(0),
            groupOnly bit NOT NULL CONSTRAINT DF_tblAccountNotifications_GroupOnly DEFAULT(0),
            sendBalance bit NOT NULL CONSTRAINT DF_tblAccountNotifications_Balance DEFAULT(0),
            enteredAt datetime NOT NULL CONSTRAINT DF_tblAccountNotifications_Entered DEFAULT(GETDATE()),
            updatedAt datetime NOT NULL CONSTRAINT DF_tblAccountNotifications_Updated DEFAULT(GETDATE()),
            CONSTRAINT FK_tblAccountNotifications_Account FOREIGN KEY(accountID) REFERENCES dbo.tblAccounts(id),
            CONSTRAINT UQ_tblAccountNotifications_IdAccount UNIQUE(id,accountID),
            CONSTRAINT CK_tblAccountNotifications_WhatsAppOptions CHECK(whatsAppEnabled=1 OR (sendDocumentImage=0 AND groupOnly=0)),
            CONSTRAINT CK_tblAccountNotifications_Group CHECK(groupOnly=0 OR LEN(LTRIM(RTRIM(groupName)))>0)
        );
        CREATE INDEX IX_tblAccountNotifications_Account ON dbo.tblAccountNotifications(accountID);
    END;
    IF OBJECT_ID(N'dbo.tblAccountNotificationPhones',N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.tblAccountNotificationPhones
        (
            notificationID bigint NOT NULL,
            accountID bigint NOT NULL,
            phoneNumber varchar(25) NOT NULL,
            CONSTRAINT PK_tblAccountNotificationPhones PRIMARY KEY(notificationID,phoneNumber),
            CONSTRAINT UQ_tblAccountNotificationPhones_AccountPhone UNIQUE(accountID,phoneNumber),
            CONSTRAINT FK_tblAccountNotificationPhones_Notification FOREIGN KEY(notificationID,accountID) REFERENCES dbo.tblAccountNotifications(id,accountID) ON DELETE CASCADE
        );
    END;
    IF COL_LENGTH(N'dbo.tblAccountNotificationPhones',N'phoneKey') IS NULL
        ALTER TABLE dbo.tblAccountNotificationPhones ADD phoneKey AS REPLACE(phoneNumber,'+','') PERSISTED;
    IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.tblAccountNotificationPhones') AND name=N'UX_tblAccountNotificationPhones_AccountPhoneKey')
        CREATE UNIQUE INDEX UX_tblAccountNotificationPhones_AccountPhoneKey ON dbo.tblAccountNotificationPhones(accountID,phoneKey);
    IF OBJECT_ID(N'dbo.tblAccountNotificationDocuments',N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.tblAccountNotificationDocuments
        (
            notificationID bigint NOT NULL,
            documentType nvarchar(50) NOT NULL,
            CONSTRAINT PK_tblAccountNotificationDocuments PRIMARY KEY(notificationID,documentType),
            CONSTRAINT FK_tblAccountNotificationDocuments_Notification FOREIGN KEY(notificationID) REFERENCES dbo.tblAccountNotifications(id) ON DELETE CASCADE
        );
    END;
    IF OBJECT_ID(N'dbo.tblMessages',N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.tblMessages
        (
            id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_tblMessages PRIMARY KEY,
            EntryID bigint NOT NULL,
            notificationID bigint NOT NULL,
            documentType nvarchar(50) NULL,
            documentNumber bigint NULL,
            theDate datetime NULL,
            notes nvarchar(max) NOT NULL,
            messageText nvarchar(max) NOT NULL,
            amount decimal(38,9) NOT NULL,
            currencyName nvarchar(50) NOT NULL,
            netBalance decimal(38,9) NOT NULL,
            messageStatus int NOT NULL CONSTRAINT DF_tblMessages_Status DEFAULT(0),
            filePath nvarchar(1000) NOT NULL CONSTRAINT DF_tblMessages_File DEFAULT(N''),
            enteredAt datetime NOT NULL CONSTRAINT DF_tblMessages_Entered DEFAULT(GETDATE()),
            CONSTRAINT FK_tblMessages_Entry FOREIGN KEY(EntryID) REFERENCES dbo.tblEntriesDetails(id) ON DELETE CASCADE,
            CONSTRAINT FK_tblMessages_Notification FOREIGN KEY(notificationID) REFERENCES dbo.tblAccountNotifications(id) ON DELETE CASCADE,
            CONSTRAINT UQ_tblMessages_EntryNotification UNIQUE(EntryID,notificationID)
        );
        CREATE INDEX IX_tblMessages_StatusDate ON dbo.tblMessages(messageStatus,enteredAt);
    END;
    IF COL_LENGTH(N'dbo.tblMessages',N'notificationID') IS NULL OR COL_LENGTH(N'dbo.tblMessages',N'messageText') IS NULL
        RAISERROR(N'يوجد جدول tblMessages بمخطط مختلف. يجب مراجعة مخططه قبل تثبيت إشعارات الحسابات.',16,1);

    IF OBJECT_ID(N'dbo.trg_AccountNotifications_EntriesDetails_Insert',N'TR') IS NULL
        EXEC(N'CREATE TRIGGER dbo.trg_AccountNotifications_EntriesDetails_Insert ON dbo.tblEntriesDetails AFTER INSERT AS BEGIN SET NOCOUNT ON; END');
    EXEC(N'ALTER TRIGGER dbo.trg_AccountNotifications_EntriesDetails_Insert
ON dbo.tblEntriesDetails
AFTER INSERT
AS
BEGIN
    SET NOCOUNT ON;
    ;WITH QueueRows AS
    (
        SELECT i.id AS EntryID,n.id AS notificationID,e.DocType,e.DocID,e.TheDate,
            CONVERT(nvarchar(max),ISNULL(i.Notes,'''')) AS notes,
            CONVERT(decimal(38,9),ISNULL(i.Amount,0)) AS signedAmount,
            CONVERT(nvarchar(50),ISNULL(c.CurrencyName,'''')) AS currencyName,
            n.sendBalance,
            ISNULL(balance.signedBalance,CONVERT(decimal(38,9),0)) AS signedBalance
        FROM inserted i
        INNER JOIN dbo.tblEntries e ON e.id=i.ParentID
        INNER JOIN dbo.tblAccountNotifications n ON n.accountID=i.AccountID
        LEFT JOIN dbo.tblCurrencies c ON c.id=i.CurrencyID
        OUTER APPLY
        (
            SELECT SUM(CONVERT(decimal(38,9),ISNULL(prior.Amount,0))) AS signedBalance
            FROM dbo.tblEntriesDetails prior
            INNER JOIN dbo.tblEntries priorHeader ON priorHeader.id=prior.ParentID
            WHERE prior.AccountID=i.AccountID
                AND (prior.CurrencyID=i.CurrencyID OR (prior.CurrencyID IS NULL AND i.CurrencyID IS NULL))
                AND (ISNULL(priorHeader.TheDate,CONVERT(datetime,''19000101'',112))<ISNULL(e.TheDate,CONVERT(datetime,''19000101'',112))
                    OR (ISNULL(priorHeader.TheDate,CONVERT(datetime,''19000101'',112))=ISNULL(e.TheDate,CONVERT(datetime,''19000101'',112)) AND prior.id<=i.id))
        ) balance
        WHERE n.allDocuments=1 OR EXISTS
        (
            SELECT 1 FROM dbo.tblAccountNotificationDocuments d
            WHERE d.notificationID=n.id AND d.documentType=CONVERT(nvarchar(50),e.DocType)
        )
    ), NumberText AS
    (
        SELECT q.*,CONVERT(nvarchar(80),ABS(signedAmount)) AS amountString,
            CONVERT(nvarchar(80),ABS(signedBalance)) AS balanceString
        FROM QueueRows q
    ), TrimmedText AS
    (
        SELECT q.*,
            LEFT(amountString,LEN(amountString)-PATINDEX(''%[^0]%'',REVERSE(amountString))+1) AS amountTrimmed,
            LEFT(balanceString,LEN(balanceString)-PATINDEX(''%[^0]%'',REVERSE(balanceString))+1) AS balanceTrimmed
        FROM NumberText q
    ), DisplayText AS
    (
        SELECT q.*,
            CASE WHEN RIGHT(amountTrimmed,1)=''.'' THEN LEFT(amountTrimmed,LEN(amountTrimmed)-1) ELSE amountTrimmed END AS amountDisplay,
            CASE WHEN RIGHT(balanceTrimmed,1)=''.'' THEN LEFT(balanceTrimmed,LEN(balanceTrimmed)-1) ELSE balanceTrimmed END AS balanceDisplay
        FROM TrimmedText q
    )
    INSERT dbo.tblMessages(EntryID,notificationID,documentType,documentNumber,theDate,notes,messageText,amount,currencyName,netBalance,messageStatus,filePath)
    SELECT EntryID,notificationID,CONVERT(nvarchar(50),DocType),DocID,TheDate,notes,
        CASE WHEN signedAmount<0 THEN N''عليكم مبلغ '' ELSE N''لكم مبلغ '' END+amountDisplay+N'' ''+currencyName
        +CASE WHEN LEN(notes)>0 THEN NCHAR(13)+NCHAR(10)+notes ELSE N'''' END
        +CASE WHEN sendBalance=0 THEN N'''' ELSE NCHAR(13)+NCHAR(10)
            +CASE WHEN signedBalance=0 THEN N''الرصيد صفر''
                WHEN signedBalance>0 THEN N''الرصيد لكم ''+balanceDisplay+N'' ''+currencyName
                ELSE N''الرصيد عليكم ''+balanceDisplay+N'' ''+currencyName END END,
        ABS(signedAmount),currencyName,ABS(signedBalance),0,N''''
    FROM DisplayText;
END');
    ENABLE TRIGGER dbo.trg_AccountNotifications_EntriesDetails_Insert ON dbo.tblEntriesDetails;
    IF OBJECT_ID(N'dbo.trg_AccountNotifications_EntriesDetails_Update',N'TR') IS NULL
        EXEC(N'CREATE TRIGGER dbo.trg_AccountNotifications_EntriesDetails_Update ON dbo.tblEntriesDetails AFTER UPDATE AS BEGIN SET NOCOUNT ON; END');
    EXEC(N'ALTER TRIGGER dbo.trg_AccountNotifications_EntriesDetails_Update
ON dbo.tblEntriesDetails
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS(SELECT 1 FROM inserted i INNER JOIN dbo.tblMessages m ON m.EntryID=i.id WHERE m.messageStatus=0)
        RETURN;
    ;WITH QueueRows AS
    (
        SELECT m.id AS messageID,e.DocType,e.DocID,e.TheDate,
            CONVERT(nvarchar(max),ISNULL(i.Notes,'''')) AS notes,
            CONVERT(decimal(38,9),ISNULL(i.Amount,0)) AS signedAmount,
            CONVERT(nvarchar(50),ISNULL(c.CurrencyName,'''')) AS currencyName,
            n.sendBalance,
            ISNULL(balance.signedBalance,CONVERT(decimal(38,9),0)) AS signedBalance
        FROM inserted i
        INNER JOIN dbo.tblMessages m ON m.EntryID=i.id AND m.messageStatus=0
        INNER JOIN dbo.tblAccountNotifications n ON n.id=m.notificationID
        LEFT JOIN dbo.tblEntries e ON e.id=i.ParentID
        LEFT JOIN dbo.tblCurrencies c ON c.id=i.CurrencyID
        OUTER APPLY
        (
            SELECT SUM(CONVERT(decimal(38,9),ISNULL(prior.Amount,0))) AS signedBalance
            FROM dbo.tblEntriesDetails prior
            LEFT JOIN dbo.tblEntries priorHeader ON priorHeader.id=prior.ParentID
            WHERE (prior.AccountID=i.AccountID OR (prior.AccountID IS NULL AND i.AccountID IS NULL))
                AND (prior.CurrencyID=i.CurrencyID OR (prior.CurrencyID IS NULL AND i.CurrencyID IS NULL))
                AND (ISNULL(priorHeader.TheDate,CONVERT(datetime,''19000101'',112))<ISNULL(e.TheDate,CONVERT(datetime,''19000101'',112))
                    OR (ISNULL(priorHeader.TheDate,CONVERT(datetime,''19000101'',112))=ISNULL(e.TheDate,CONVERT(datetime,''19000101'',112)) AND prior.id<=i.id))
        ) balance
    ), NumberText AS
    (
        SELECT q.*,CONVERT(nvarchar(80),ABS(signedAmount)) AS amountString,
            CONVERT(nvarchar(80),ABS(signedBalance)) AS balanceString
        FROM QueueRows q
    ), TrimmedText AS
    (
        SELECT q.*,
            LEFT(amountString,LEN(amountString)-PATINDEX(''%[^0]%'',REVERSE(amountString))+1) AS amountTrimmed,
            LEFT(balanceString,LEN(balanceString)-PATINDEX(''%[^0]%'',REVERSE(balanceString))+1) AS balanceTrimmed
        FROM NumberText q
    ), DisplayText AS
    (
        SELECT q.*,
            CASE WHEN RIGHT(amountTrimmed,1)=''.'' THEN LEFT(amountTrimmed,LEN(amountTrimmed)-1) ELSE amountTrimmed END AS amountDisplay,
            CASE WHEN RIGHT(balanceTrimmed,1)=''.'' THEN LEFT(balanceTrimmed,LEN(balanceTrimmed)-1) ELSE balanceTrimmed END AS balanceDisplay
        FROM TrimmedText q
    )
    UPDATE target
    SET documentType=CONVERT(nvarchar(50),q.DocType),documentNumber=q.DocID,theDate=q.TheDate,notes=q.notes,
        messageText=CASE WHEN q.signedAmount<0 THEN N''عليكم مبلغ '' ELSE N''لكم مبلغ '' END+q.amountDisplay+N'' ''+q.currencyName
            +CASE WHEN LEN(q.notes)>0 THEN NCHAR(13)+NCHAR(10)+q.notes ELSE N'''' END
            +CASE WHEN q.sendBalance=0 THEN N'''' ELSE NCHAR(13)+NCHAR(10)
                +CASE WHEN q.signedBalance=0 THEN N''الرصيد صفر''
                    WHEN q.signedBalance>0 THEN N''الرصيد لكم ''+q.balanceDisplay+N'' ''+q.currencyName
                    ELSE N''الرصيد عليكم ''+q.balanceDisplay+N'' ''+q.currencyName END END,
        amount=ABS(q.signedAmount),currencyName=q.currencyName,netBalance=ABS(q.signedBalance)
    FROM dbo.tblMessages target
    INNER JOIN DisplayText q ON q.messageID=target.id
    WHERE target.messageStatus=0;
END');
    ENABLE TRIGGER dbo.trg_AccountNotifications_EntriesDetails_Update ON dbo.tblEntriesDetails;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT>0 ROLLBACK TRANSACTION;
    DECLARE @errorMessage nvarchar(2048);
    SET @errorMessage=ERROR_MESSAGE();
    RAISERROR(@errorMessage,16,1);
END CATCH;
