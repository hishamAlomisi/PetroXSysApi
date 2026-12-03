-- PetroX dashboard configuration. Compatible with SQL Server 2008 R2.
-- Only dashboard metadata is created; financial and tank data are unchanged.
BEGIN TRY
 BEGIN TRANSACTION;

SET XACT_ABORT ON;
DECLARE @lockResult int;
EXEC @lockResult=sys.sp_getapplock @Resource=N'PetroX.DashboardConfiguration.schema',
 @LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=15000;
IF @lockResult<0 BEGIN RAISERROR(N'تعذر تهيئة عناصر الإحصائية؛ أعد المحاولة.',16,1); RETURN; END;
IF OBJECT_ID(N'dbo.tblDashboardConfigurationState',N'U') IS NULL
 CREATE TABLE dbo.tblDashboardConfigurationState(ID smallint NOT NULL PRIMARY KEY CHECK(ID=1),Seeded bit NOT NULL);
IF OBJECT_ID(N'dbo.tblDashboardItems',N'U') IS NULL
 CREATE TABLE dbo.tblDashboardItems(
 ID int IDENTITY(1,1) NOT NULL CONSTRAINT PK_tblDashboardItems PRIMARY KEY,
 Title nvarchar(150) NOT NULL,DisplayKind nvarchar(20) NOT NULL,SourceKind nvarchar(20) NOT NULL,
 BuiltinKey nvarchar(50) NOT NULL CONSTRAINT DF_tblDashboardItems_BuiltinKey DEFAULT(N''),
 IsDebit bit NOT NULL,IconKey nvarchar(30) NOT NULL,Description nvarchar(500) NOT NULL,
 SortOrder int NOT NULL,UpdatedAt datetime NOT NULL CONSTRAINT DF_tblDashboardItems_UpdatedAt DEFAULT(GETDATE()),
 CONSTRAINT CK_tblDashboardItems_Title CHECK(LEN(LTRIM(RTRIM(Title)))>0),
 CONSTRAINT CK_tblDashboardItems_Display CHECK(DisplayKind IN(N'Card',N'Donut',N'Tanks',N'Bars',N'Line',N'Table')),
 CONSTRAINT CK_tblDashboardItems_Source CHECK(SourceKind IN(N'Accounts',N'Tanks',N'Stock',N'Builtin')));
IF OBJECT_ID(N'dbo.tblDashboardItemAccounts',N'U') IS NULL
 CREATE TABLE dbo.tblDashboardItemAccounts(ItemID int NOT NULL,AccountID bigint NOT NULL,
 CONSTRAINT PK_tblDashboardItemAccounts PRIMARY KEY(ItemID,AccountID),
 CONSTRAINT FK_tblDashboardItemAccounts_Item FOREIGN KEY(ItemID) REFERENCES dbo.tblDashboardItems(ID) ON DELETE CASCADE);
IF OBJECT_ID(N'dbo.tblDashboardUserAccess',N'U') IS NULL
 CREATE TABLE dbo.tblDashboardUserAccess(UserID bigint NOT NULL CONSTRAINT PK_tblDashboardUserAccess PRIMARY KEY,
 ShowDashboard bit NOT NULL,UpdatedAt datetime NOT NULL CONSTRAINT DF_tblDashboardUserAccess_UpdatedAt DEFAULT(GETDATE()));
IF OBJECT_ID(N'dbo.tblDashboardUserItems',N'U') IS NULL
 CREATE TABLE dbo.tblDashboardUserItems(UserID bigint NOT NULL,ItemID int NOT NULL,Enabled bit NOT NULL,
 CONSTRAINT PK_tblDashboardUserItems PRIMARY KEY(UserID,ItemID),
 CONSTRAINT FK_tblDashboardUserItems_User FOREIGN KEY(UserID) REFERENCES dbo.tblDashboardUserAccess(UserID) ON DELETE CASCADE,
 CONSTRAINT FK_tblDashboardUserItems_Item FOREIGN KEY(ItemID) REFERENCES dbo.tblDashboardItems(ID) ON DELETE CASCADE);
IF NOT EXISTS(SELECT 1 FROM dbo.tblDashboardConfigurationState WITH(UPDLOCK,HOLDLOCK) WHERE ID=1)
BEGIN
 INSERT dbo.tblDashboardConfigurationState(ID,Seeded) VALUES(1,0);
END;
IF EXISTS(SELECT 1 FROM dbo.tblDashboardConfigurationState WHERE ID=1 AND Seeded=0)
BEGIN
 INSERT dbo.tblDashboardItems(Title,DisplayKind,SourceKind,BuiltinKey,IsDebit,IconKey,Description,SortOrder) VALUES(N'المبيعات',N'Card',N'Builtin',N'metric:0',0,N'sales',N'',0);
 INSERT dbo.tblDashboardItems(Title,DisplayKind,SourceKind,BuiltinKey,IsDebit,IconKey,Description,SortOrder) VALUES(N'تكلفة المبيعات',N'Card',N'Builtin',N'metric:1',1,N'cost',N'',1);
 INSERT dbo.tblDashboardItems(Title,DisplayKind,SourceKind,BuiltinKey,IsDebit,IconKey,Description,SortOrder) VALUES(N'إجمالي المخزون',N'Card',N'Builtin',N'metric:2',0,N'stock',N'',2);
 INSERT dbo.tblDashboardItems(Title,DisplayKind,SourceKind,BuiltinKey,IsDebit,IconKey,Description,SortOrder) VALUES(N'مردود مبيعات',N'Card',N'Builtin',N'metric:3',1,N'returns',N'',3);
 INSERT dbo.tblDashboardItems(Title,DisplayKind,SourceKind,BuiltinKey,IsDebit,IconKey,Description,SortOrder) VALUES(N'ديون العملاء والفواتير',N'Card',N'Builtin',N'metric:4',1,N'customers',N'',4);
 INSERT dbo.tblDashboardItems(Title,DisplayKind,SourceKind,BuiltinKey,IsDebit,IconKey,Description,SortOrder) VALUES(N'مستحقات الموردين',N'Card',N'Builtin',N'metric:5',0,N'suppliers',N'',5);
 INSERT dbo.tblDashboardItems(Title,DisplayKind,SourceKind,BuiltinKey,IsDebit,IconKey,Description,SortOrder) VALUES(N'إجمالي الإيرادات',N'Card',N'Builtin',N'metric:6',0,N'income',N'',6);
 INSERT dbo.tblDashboardItems(Title,DisplayKind,SourceKind,BuiltinKey,IsDebit,IconKey,Description,SortOrder) VALUES(N'إجمالي المصروفات',N'Card',N'Builtin',N'metric:7',1,N'expense',N'',7);
 INSERT dbo.tblDashboardItems(Title,DisplayKind,SourceKind,BuiltinKey,IsDebit,IconKey,Description,SortOrder) VALUES(N'معدل المبيعات خلال الفترة المحددة (لتر)',N'Line',N'Builtin',N'section:sales',0,N'chart',N'',8);
 INSERT dbo.tblDashboardItems(Title,DisplayKind,SourceKind,BuiltinKey,IsDebit,IconKey,Description,SortOrder) VALUES(N'مستويات الخزانات (لتر)',N'Tanks',N'Tanks',N'section:tanks',0,N'fuel',N'',9);
 INSERT dbo.tblDashboardItems(Title,DisplayKind,SourceKind,BuiltinKey,IsDebit,IconKey,Description,SortOrder) VALUES(N'حالة العدادات والمضخات',N'Table',N'Builtin',N'section:pumps',0,N'fuel',N'',10);
 INSERT dbo.tblDashboardItems(Title,DisplayKind,SourceKind,BuiltinKey,IsDebit,IconKey,Description,SortOrder) VALUES(N'حركة السيولة ووسائل الدفع',N'Donut',N'Builtin',N'section:payments',0,N'chart',N'',11);
 INSERT dbo.tblDashboardItems(Title,DisplayKind,SourceKind,BuiltinKey,IsDebit,IconKey,Description,SortOrder) VALUES(N'أحدث الورديات',N'Table',N'Builtin',N'section:shifts',0,N'chart',N'',12);
 INSERT dbo.tblDashboardItems(Title,DisplayKind,SourceKind,BuiltinKey,IsDebit,IconKey,Description,SortOrder) VALUES(N'أعمار الديون بحسب تاريخ الحركة',N'Bars',N'Builtin',N'section:debts',0,N'chart',N'',13);
 UPDATE dbo.tblDashboardConfigurationState SET Seeded=1 WHERE ID=1;
END;
 COMMIT TRANSACTION;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
 DECLARE @dashboardError nvarchar(2048);
 SET @dashboardError=ERROR_MESSAGE();
 RAISERROR(@dashboardError,16,1);
END CATCH;

