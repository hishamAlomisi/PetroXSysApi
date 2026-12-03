-- Upgrade former report imprint values in existing PetroX databases.
-- Apply exact field values only, keeping custom business names and addresses.
SET NOCOUNT ON;
CREATE TABLE #PetroXPrintValues (
    OldValue nvarchar(120) COLLATE Latin1_General_CI_AS PRIMARY KEY,
    NewValue nvarchar(120) NOT NULL,
    PrintPhoneOnly bit NOT NULL DEFAULT(0)
);
-- This part supersedes the former imprint migration on databases that have never received it.
DECLARE @prior bit=0;
IF OBJECT_ID(N'petrox_api.SchemaMigrations',N'U') IS NOT NULL
    SELECT @prior=1 FROM petrox_api.SchemaMigrations WHERE Name=N'System/005-print-identity.sql';
IF @prior=0
INSERT INTO #PetroXPrintValues (OldValue, NewValue) VALUES
    (N'هولوجرامسوفتللبرمجيات', N'خبراء سوفت'),
    (N'هولوجرامسوفت', N'خبراء سوفت'),
    (N'هوهوجرامسوفت', N'خبراء سوفت'),
    (N'هولوغرامسوفت', N'خبراء سوفت'),
    (N'خبراءسوفتللبرمجيات', N'خبراء سوفت'),
    (N'HoloGramForSoftware', N'Experts Soft'),
    (N'HoloGramSoftForSoftware', N'Experts Soft'),
    (N'HoloGramSoft', N'Experts Soft'),
    (N'ExpertsSoftForSoftware', N'Experts Soft'),
    (N'اليمن-صنعاء', N'اليمن - صنعاء - شارع الخمسين'),
    (N'Yemen-Sana''a', N'Yemen - Sana''a - 50th Street'),
    (N'Yemen-Sanaa', N'Yemen - Sana''a - 50th Street'),
    (N'778555598-01/675333', N'967775288883'),
    (N'01/675333-778555598', N'967775288883'),
    (N'778555598', N'967775288883'),
    (N'01/675333', N'967775288883'),
    (N'01675333', N'967775288883');
-- Previous installations can already have populated the original two-number imprint.
DECLARE @local nvarchar(12)=N'773'+N'996'+N'167', @keep nvarchar(12)=N'967775288883';
INSERT INTO #PetroXPrintValues(OldValue,NewValue,PrintPhoneOnly)
    SELECT v.OldValue,v.NewValue,1
    FROM (SELECT @local AS n UNION ALL SELECT N'967'+@local UNION ALL SELECT N'+967'+@local) p
    CROSS APPLY (VALUES (p.n,N''),(@keep+N'-'+p.n,@keep),(p.n+N'-'+@keep,@keep)) v(OldValue,NewValue);
DECLARE @table nvarchar(517), @col nvarchar(258), @sql nvarchar(max), @printPhone bit;
DECLARE print_columns CURSOR LOCAL FAST_FORWARD FOR
    SELECT QUOTENAME(s.name) + N'.' + QUOTENAME(t.name), QUOTENAME(c.name),
           CASE WHEN (t.name LIKE N'%Print%' OR t.name LIKE N'%Report%' OR t.name LIKE N'%Setting%')
                 AND c.name IN (N'Telephone',N'Tell',N'Tel',N'Phone',N'PhoneNumber',N'OurContact') THEN 1 ELSE 0 END
    FROM sys.tables AS t
    JOIN sys.schemas AS s ON s.schema_id=t.schema_id
    JOIN sys.columns AS c ON c.object_id=t.object_id
    WHERE s.name=N'dbo' AND t.is_ms_shipped=0 AND c.is_computed=0
      AND c.system_type_id IN (35,99,167,175,231,239)
      AND (c.max_length=-1 OR c.max_length>=8);
OPEN print_columns;
FETCH NEXT FROM print_columns INTO @table,@col,@printPhone;
WHILE @@FETCH_STATUS=0
BEGIN
    DECLARE @match nvarchar(max);
    SET @match = N' FROM '+@table+N' AS t JOIN #PetroXPrintValues AS m ON
        m.OldValue=REPLACE(REPLACE(REPLACE(CONVERT(nvarchar(400),t.'+@col+N'),N'' '',N''''),N''ـ'',N''''),N''’'',NCHAR(39)) COLLATE Latin1_General_CI_AS
        WHERE DATALENGTH(t.'+@col+N')<=800 AND (m.PrintPhoneOnly=0 OR @phone=1)';
    -- Avoid firing table triggers on an empty UPDATE.
    SET @sql=N'IF EXISTS(SELECT 1'+@match+N') UPDATE t SET '+@col+N'=m.NewValue'+@match;
    IF @prior=0 OR @printPhone=1 EXEC sys.sp_executesql @sql,N'@phone bit',@phone=@printPhone;
    FETCH NEXT FROM print_columns INTO @table,@col,@printPhone;
END;
CLOSE print_columns;
DEALLOCATE print_columns;
DROP TABLE #PetroXPrintValues;

