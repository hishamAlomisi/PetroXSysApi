SET NOCOUNT ON; SET ANSI_NULLS ON; SET ANSI_PADDING ON; SET ANSI_WARNINGS ON; SET ARITHABORT ON; SET CONCAT_NULL_YIELDS_NULL ON; SET QUOTED_IDENTIFIER ON; SET NUMERIC_ROUNDABORT OFF; DECLARE @DateToExclusive datetime;
IF (@DateFrom IS NOT NULL AND @DateTo IS NOT NULL AND @DateFrom > @DateTo)
   OR @DateFrom < CONVERT(date,'17530101') OR @DateTo >= CONVERT(date,'99991231')
   OR (@Side IS NOT NULL AND @Side NOT IN (0,1,2))
   OR (ISNULL(@ShowBalance,1)=1 AND @RoundDigits IS NOT NULL AND @RoundDigits NOT BETWEEN 0 AND 15)
BEGIN
    RAISERROR(N'راجع الفترة والجانب ومعاملات التقريب.',16,1);
    RETURN;
END;
SET @DateToExclusive = DATEADD(day,1,CONVERT(datetime,@DateTo));
-- مسار الحركات دون الرصيد الجاري: يعرض الرصيد السابق عند طلبه، دون حساب عمود الرصيد أو المطابقة.
-- Format amounts in a separate materialized table to avoid SQL error 8632.
CREATE TABLE #EbsFmt5
(
    Value decimal(38,4) NOT NULL PRIMARY KEY,
    Grouped varchar(60) NULL,
    Decimals varchar(4) NULL,
    DisplayValue varchar(80) NULL
);
-- Stage invoice lines independently so the balance query remains simple (SQL Server 2008 R2).
CREATE TABLE #EbsInvoiceTargets
(
    EntryID bigint NOT NULL PRIMARY KEY,
    InvoiceKind tinyint NOT NULL
);
CREATE TABLE #EbsInvoiceLines
(
    LineID bigint IDENTITY(1,1) NOT NULL PRIMARY KEY,
    EntryID bigint NOT NULL,
    LineText nvarchar(max) NOT NULL
);
CREATE TABLE #EbsInvoiceDetails
(
    EntryID bigint NOT NULL PRIMARY KEY,
    Details nvarchar(max) NULL
);
DECLARE @CommaPos int, @TrimStep int;
IF @ShowBalance=0
BEGIN
    SELECT d.AccountID, d.CurrencyID, e.TheDate, e.ID AS EntryID, d.ID AS DetailID,
           v.Amount, CONVERT(nvarchar(150),c.CurrencyName) AS CurrencyName,
           CONVERT(nvarchar(50),e.DocType) AS DocType, e.DocID,
           CONVERT(nvarchar(max),d.Notes) AS Notes
    INTO #EbsMovements
    FROM dbo.tblEntriesDetails d
    JOIN dbo.tblEntries e ON e.ID=d.ParentID
    JOIN dbo.tblAccounts a ON a.ID=d.AccountID
    JOIN dbo.tblCurrencies c ON c.ID=d.CurrencyID
    CROSS APPLY(SELECT CONVERT(decimal(38,4),d.Amount) AS Amount) AS v
    WHERE (@AccountID IS NULL OR d.AccountID=@AccountID)
      AND (@CurrencyID IS NULL OR d.CurrencyID=@CurrencyID)
      AND e.Debited=1
      AND (@DateFrom IS NULL OR e.TheDate>=@DateFrom)
      AND (@DateTo IS NULL OR e.TheDate<@DateToExclusive)
      AND v.Amount<>0
      AND (@DocType IS NULL OR e.DocType=@DocType)
      AND (@UserID IS NULL OR e.UserID=@UserID)
      AND (@FiscalYear IS NULL OR e.TheYear=@FiscalYear)
      AND (@Side IS NULL OR @Side=0 OR (@Side=1 AND v.Amount<0) OR (@Side=2 AND v.Amount>0))
    OPTION(RECOMPILE);
-- الرصيد السابق مستقل عن @ShowBalance ويظهر عند @WithoutLastBalance=0.
-- استخدام نفس نطاق الرصيد السابق في مسار حساب الرصيد؛ لا يتأثر بمرشح @Side.
IF (@WithoutLastBalance IS NULL OR @WithoutLastBalance=0) AND @DateFrom IS NOT NULL
BEGIN
    INSERT #EbsMovements(AccountID,CurrencyID,TheDate,EntryID,DetailID,Amount,CurrencyName,DocType,DocID,Notes)
    SELECT op.AccountID,op.CurrencyID,CONVERT(datetime,'17530101'),CONVERT(bigint,0),CONVERT(bigint,0),
           op.Amount,CONVERT(nvarchar(150),c.CurrencyName),N'',NULL,N'رصيد سابق'
    FROM
    (
        SELECT d.AccountID,d.CurrencyID,SUM(CONVERT(decimal(38,4),d.Amount)) AS Amount
        FROM dbo.tblEntriesDetails d
        JOIN dbo.tblEntries e ON e.ID=d.ParentID
        LEFT JOIN dbo.tblAccounts a ON a.ID=d.AccountID
        LEFT JOIN dbo.tblCurrencies c ON c.ID=d.CurrencyID
        WHERE (@AccountID IS NULL OR d.AccountID=@AccountID)
          AND (@CurrencyID IS NULL OR d.CurrencyID=@CurrencyID)
          AND e.Debited=1 AND e.TheDate<@DateFrom
          AND (@DocType IS NULL OR e.DocType=@DocType)
          AND (@UserID IS NULL OR e.UserID=@UserID)
          AND (@AccountID IS NOT NULL OR a.ID IS NOT NULL)
          AND (@CurrencyID IS NOT NULL OR c.ID IS NOT NULL)
          AND d.Amount IS NOT NULL
        GROUP BY d.AccountID,d.CurrencyID
    ) op
    JOIN dbo.tblCurrencies c ON c.ID=op.CurrencyID
    WHERE op.Amount<>0
      AND (@AccountID IS NULL OR EXISTS(SELECT 1 FROM dbo.tblAccounts WHERE ID=@AccountID))
      AND (@CurrencyID IS NULL OR EXISTS(SELECT 1 FROM dbo.tblCurrencies WHERE ID=@CurrencyID))
    OPTION(RECOMPILE);
END;
-- إجماليات الحركات الظاهرة لكل عملة (دون خلط العملات).
SELECT CurrencyID,
       SUM(CASE WHEN Amount<0 THEN ABS(Amount) ELSE CONVERT(decimal(38,4),0) END) AS TotalDebit,
       SUM(CASE WHEN Amount>0 THEN Amount ELSE CONVERT(decimal(38,4),0) END) AS TotalCredit
INTO #EbsCurrencyTotals
FROM #EbsMovements
GROUP BY CurrencyID;
INSERT #EbsFmt5(Value)
SELECT Value FROM
(
    SELECT ABS(Amount) AS Value FROM #EbsMovements
    UNION
    SELECT TotalDebit FROM #EbsCurrencyTotals
    UNION
    SELECT TotalCredit FROM #EbsCurrencyTotals
    UNION
    SELECT ABS(TotalCredit-TotalDebit) FROM #EbsCurrencyTotals
) fmt;
-- Formatting runs in separate simple statements; no nested expression expansion.
UPDATE #EbsFmt5
SET Grouped = REVERSE(LEFT(CONVERT(varchar(60), Value), CHARINDEX('.', CONVERT(varchar(60), Value))-1)),
    Decimals = RIGHT(CONVERT(varchar(60), Value),4);
SET @CommaPos = 4;
WHILE @CommaPos <= 44
BEGIN
    UPDATE #EbsFmt5 SET Grouped = STUFF(Grouped,@CommaPos,0,',')
    WHERE LEN(Grouped) >= @CommaPos;
    SET @CommaPos = @CommaPos + 4;
END;
SET @TrimStep = 0;
WHILE @TrimStep < 4
BEGIN
    UPDATE #EbsFmt5 SET Decimals = LEFT(Decimals,LEN(Decimals)-1)
    WHERE RIGHT(Decimals,1)='0';
    SET @TrimStep = @TrimStep + 1;
END;
UPDATE #EbsFmt5
SET DisplayValue = CASE WHEN Value=0 THEN ''
     ELSE REVERSE(Grouped)+CASE WHEN Decimals='' THEN '' ELSE '.'+Decimals END END;
IF ISNULL(@ShowInvoiceDetails,0)=1
BEGIN
    INSERT #EbsInvoiceTargets(EntryID,InvoiceKind)
    SELECT DISTINCT q.EntryID,
           CASE WHEN q.DocType LIKE N'فاتورة مشتريات%' THEN 1
                WHEN q.DocType=N'عمليات البيع اليومية' THEN 2
                WHEN q.DocType=N'فاتورة توريد مشتقات' THEN 3 END
    FROM #EbsMovements AS q
    WHERE q.EntryID IS NOT NULL
      AND (q.DocType LIKE N'فاتورة مشتريات%'
        OR q.DocType=N'عمليات البيع اليومية'
        OR q.DocType=N'فاتورة توريد مشتقات');
    -- فواتير المشتريات وفواتير توريد المشتقات
    INSERT #EbsInvoiceLines(EntryID,LineText)
    SELECT t.EntryID,
           NCHAR(10)+N'-'+REPLACE(CONVERT(varchar(50),CAST(ABS(SUM(sd.quitity)) AS money),1),'.00','')
           +N' لتر '+CONVERT(nvarchar(max),m.materialName)
           +N' من سعر '+CONVERT(nvarchar(60),sd.price)
    FROM #EbsInvoiceTargets t
    JOIN dbo.tblStation_EntriesDetails sd ON sd.EntryID=t.EntryID
    JOIN dbo.tblMaterials m ON m.id=sd.materialID
    WHERE t.InvoiceKind IN (1,3)
    GROUP BY t.EntryID,m.materialName,sd.price;
    -- عمليات البيع اليومية
    INSERT #EbsInvoiceLines(EntryID,LineText)
    SELECT t.EntryID,
           NCHAR(10)+N'-'+REPLACE(CONVERT(varchar(50),CAST(ABS(SUM(ds.deff)) AS money),1),'.00','')
           +N' لتر '+CONVERT(nvarchar(max),m.materialName)
           +N' من سعر '+CONVERT(nvarchar(60),ds.price)
    FROM #EbsInvoiceTargets t
    JOIN dbo.tblStation_Entries se ON se.EntryID=t.EntryID
    JOIN dbo.tblStation_DailySalse ds ON ds.st_entryID=se.id
    JOIN dbo.tblMaterials m ON m.id=ds.materialID
    WHERE t.InvoiceKind=2
    GROUP BY t.EntryID,m.materialName,ds.price;
    -- FOR XML PATH(TYPE) يحفظ الأحرف مثل & و < داخل أسماء المواد.
    INSERT #EbsInvoiceDetails(EntryID,Details)
    SELECT t.EntryID,
           (SELECT ln.LineText AS [text()]
            FROM #EbsInvoiceLines ln
            WHERE ln.EntryID=t.EntryID
            ORDER BY ln.LineID
            FOR XML PATH(''),TYPE).value('.','nvarchar(max)')
    FROM #EbsInvoiceTargets t
    WHERE EXISTS (SELECT 1 FROM #EbsInvoiceLines ln WHERE ln.EntryID=t.EntryID);
END;
-- تحويل الأعمدة غير النصية إلى نص في المخرجات فقط، لتظهر خلايا الملخص '' وليس NULL.
SELECT CASE WHEN m.Amount<0 THEN f.DisplayValue ELSE '' END AS [مدين],
       CASE WHEN m.Amount>0 THEN f.DisplayValue ELSE '' END AS [دائن],
       m.CurrencyName AS [العملة],m.DocType AS [العملية],
       ISNULL(CONVERT(nvarchar(30),m.DocID),N'') AS [رقمها],
       ISNULL(CONVERT(nvarchar(23),m.TheDate,103),N'') AS [التاريخ],
       ISNULL(CASE WHEN ISNULL(@ShowInvoiceDetails,0)=1 AND inv.EntryID IS NOT NULL
            THEN COALESCE(m.Notes,N'')+COALESCE(inv.Details,N'')
            ELSE m.Notes END,N'') AS [البيان],
       ISNULL(m.CurrencyName,N'') AS [Currency],
       N'0' AS [Conf],
       CASE WHEN m.EntryID=0 AND m.DetailID=0 AND m.TheDate=CONVERT(datetime,'17530101') THEN N'' ELSE ISNULL(CONVERT(nvarchar(30),m.EntryID),N'') END AS [EntryID],
       m.CurrencyID AS SortCurrencyID,CONVERT(tinyint,0) AS SortKind,
       m.AccountID AS SortAccountID,m.TheDate AS SortDate,m.EntryID AS SortEntryID,m.DetailID AS SortDetailID
INTO #EbsDisplayMain
FROM #EbsMovements m
LEFT JOIN #EbsInvoiceDetails inv ON inv.EntryID=m.EntryID
JOIN #EbsFmt5 f ON f.Value=ABS(m.Amount)
OPTION(RECOMPILE);
SELECT [مدين],[دائن],[العملة],[العملية],[رقمها],[التاريخ],[البيان],[Currency],[Conf],[EntryID]
FROM
(
    SELECT [مدين],[دائن],[العملة],[العملية],[رقمها],[التاريخ],[البيان],[Currency],[Conf],[EntryID],
           SortCurrencyID,SortKind,SortAccountID,SortDate,SortEntryID,SortDetailID
    FROM #EbsDisplayMain
    UNION ALL
    SELECT CASE WHEN t.TotalDebit=0 THEN '' ELSE debitFmt.DisplayValue END,
           CASE WHEN t.TotalCredit=0 THEN '' ELSE creditFmt.DisplayValue END,
           N'الاجمالي',N'',N'',N'',N'',ISNULL(CONVERT(nvarchar(150),c.CurrencyName),N''),N'',N'',
           t.CurrencyID,CONVERT(tinyint,1),CONVERT(bigint,0),CONVERT(datetime,'17530101'),CONVERT(bigint,0),CONVERT(bigint,0)
    FROM #EbsCurrencyTotals t
    JOIN #EbsFmt5 debitFmt ON debitFmt.Value=t.TotalDebit
    JOIN #EbsFmt5 creditFmt ON creditFmt.Value=t.TotalCredit
    JOIN dbo.tblCurrencies c ON c.ID=t.CurrencyID
    UNION ALL
    SELECT CASE WHEN t.TotalDebit>t.TotalCredit THEN diffFmt.DisplayValue ELSE '' END,
           CASE WHEN t.TotalCredit>t.TotalDebit THEN diffFmt.DisplayValue ELSE '' END,
           N'الرصيد',N'',N'',N'',N'',ISNULL(CONVERT(nvarchar(150),c.CurrencyName),N''),N'',N'',
           t.CurrencyID,CONVERT(tinyint,2),CONVERT(bigint,0),CONVERT(datetime,'17530101'),CONVERT(bigint,0),CONVERT(bigint,0)
    FROM #EbsCurrencyTotals t
    JOIN #EbsFmt5 diffFmt ON diffFmt.Value=ABS(t.TotalCredit-t.TotalDebit)
    JOIN dbo.tblCurrencies c ON c.ID=t.CurrencyID
) result
ORDER BY SortCurrencyID,SortKind,SortAccountID,SortDate,SortEntryID,SortDetailID
OPTION(RECOMPILE);
DROP TABLE #EbsDisplayMain;
DROP TABLE #EbsCurrencyTotals;
DROP TABLE #EbsInvoiceDetails;
DROP TABLE #EbsInvoiceLines;
DROP TABLE #EbsInvoiceTargets;
DROP TABLE #EbsFmt5;
DROP TABLE #EbsMovements;
RETURN;
END;
DECLARE @RoundPower float = POWER(CONVERT(float,10),ISNULL(@RoundDigits,0));
DECLARE @ScopeExists bit;
SET @ScopeExists=CASE
    WHEN (@AccountID IS NULL OR EXISTS(SELECT 1 FROM dbo.tblAccounts WHERE ID=@AccountID))
     AND (@CurrencyID IS NULL OR EXISTS(SELECT 1 FROM dbo.tblCurrencies WHERE ID=@CurrencyID))
    THEN 1 ELSE 0 END;
CREATE TABLE #EbsStatementRows5
(
    AccountID bigint NOT NULL,CurrencyID bigint NOT NULL,
    RowKind tinyint NOT NULL,DetailID bigint NOT NULL,EntryID bigint NOT NULL,
    TheDate datetime NULL,Amount decimal(38,4) NOT NULL,
    DocType nvarchar(50) COLLATE DATABASE_DEFAULT NULL,DocID bigint NULL,
    Notes nvarchar(max) COLLATE DATABASE_DEFAULT NULL,
    BalanceConforming decimal(38,6) NULL
);
BEGIN TRY
CREATE TABLE #EbsStatementConforming5
(
    AccountID bigint NOT NULL,CurrencyID bigint NOT NULL,EntryID bigint NOT NULL,
    Balance decimal(38,6) NULL
);
IF (@IncludeConformingNotes IS NULL OR @IncludeConformingNotes=1)
   AND OBJECT_ID('dbo.tblConforming','U') IS NOT NULL
   AND COL_LENGTH('dbo.tblConforming','ID') IS NOT NULL
   AND COL_LENGTH('dbo.tblConforming','AccountID') IS NOT NULL
   AND COL_LENGTH('dbo.tblConforming','CurrencyID') IS NOT NULL
   AND COL_LENGTH('dbo.tblConforming','EntryID') IS NOT NULL
   AND COL_LENGTH('dbo.tblConforming','Balance') IS NOT NULL
BEGIN
    DECLARE @ConformingSql nvarchar(max)=N'
    ;WITH Latest AS
    (
        SELECT AccountID,CurrencyID,EntryID,Balance,
               ROW_NUMBER() OVER(PARTITION BY AccountID,CurrencyID,EntryID ORDER BY ID DESC) AS rn
        FROM dbo.tblConforming
        WHERE (@AccountID IS NULL OR AccountID=@AccountID)
          AND (@CurrencyID IS NULL OR CurrencyID=@CurrencyID)
          AND AccountID IS NOT NULL AND CurrencyID IS NOT NULL AND EntryID IS NOT NULL
    )
    INSERT #EbsStatementConforming5(AccountID,CurrencyID,EntryID,Balance)
    SELECT AccountID,CurrencyID,EntryID,CONVERT(decimal(38,6),Balance)
    FROM Latest WHERE rn=1
    OPTION(RECOMPILE);';
    EXEC sys.sp_executesql @ConformingSql,N'@AccountID bigint,@CurrencyID bigint',
         @AccountID=@AccountID,@CurrencyID=@CurrencyID;
END;
CREATE UNIQUE CLUSTERED INDEX IX_EbsStatement_Conforming
ON #EbsStatementConforming5(AccountID,CurrencyID,EntryID);
;WITH Opening AS
(
    -- تحويل كل مبلغ قبل SUM يجعل الرصيد السابق يستخدم دقة الحركات نفسها.
    SELECT d.AccountID,d.CurrencyID,SUM(v.Amount) AS Amount
    FROM dbo.tblEntriesDetails AS d
    JOIN dbo.tblEntries AS e ON e.ID = d.ParentID
    CROSS APPLY(SELECT CONVERT(decimal(38,4),d.Amount) AS Amount) AS v
    LEFT JOIN dbo.tblAccounts AS a ON a.ID=d.AccountID
    LEFT JOIN dbo.tblCurrencies AS c ON c.ID=d.CurrencyID
    WHERE (@WithoutLastBalance IS NULL OR @WithoutLastBalance = 0)
      AND @DateFrom IS NOT NULL
      AND (@AccountID IS NULL OR d.AccountID = @AccountID)
      AND (@CurrencyID IS NULL OR d.CurrencyID = @CurrencyID)
      AND e.Debited = 1 AND e.TheDate < @DateFrom
      AND (@DocType IS NULL OR e.DocType = @DocType)
      AND (@UserID IS NULL OR e.UserID = @UserID)
      -- تحفظ وجود الحساب والعملة حتى مع القيود الخارجية غير الموثوقة.
      AND @ScopeExists=1
      AND (@AccountID IS NOT NULL OR a.ID IS NOT NULL)
      AND (@CurrencyID IS NOT NULL OR c.ID IS NOT NULL)
      AND v.Amount IS NOT NULL
    GROUP BY d.AccountID,d.CurrencyID
)
INSERT #EbsStatementRows5
  (AccountID,CurrencyID,RowKind,DetailID,EntryID,TheDate,Amount,DocType,DocID,Notes,BalanceConforming)
SELECT AccountID,CurrencyID,0,0,0,CONVERT(datetime,'17530101'),Amount,'',0,N'رصيد سابق',0
FROM Opening WHERE Amount<>0
UNION ALL
SELECT d.AccountID,d.CurrencyID,1,d.ID,e.ID,e.TheDate,v.Amount,e.DocType,e.DocID,
       CONVERT(nvarchar(max),d.Notes),cf.Balance
FROM dbo.tblEntriesDetails d
JOIN dbo.tblEntries e ON e.ID=d.ParentID
CROSS APPLY(SELECT CONVERT(decimal(38,4),d.Amount) AS Amount) AS v
LEFT JOIN dbo.tblAccounts a ON a.ID=d.AccountID
LEFT JOIN dbo.tblCurrencies c ON c.ID=d.CurrencyID
LEFT JOIN #EbsStatementConforming5 cf ON cf.EntryID=e.ID AND cf.AccountID=d.AccountID AND cf.CurrencyID=d.CurrencyID
WHERE (@AccountID IS NULL OR d.AccountID=@AccountID)
  AND (@CurrencyID IS NULL OR d.CurrencyID=@CurrencyID)
  AND e.Debited=1
  AND (@DateFrom IS NULL OR e.TheDate>=@DateFrom)
  AND (@DateTo IS NULL OR e.TheDate<@DateToExclusive)
  AND v.Amount<>0
  AND (@DocType IS NULL OR e.DocType=@DocType)
  AND (@UserID IS NULL OR e.UserID=@UserID)
  AND (@FiscalYear IS NULL OR e.TheYear=@FiscalYear)
  AND (@Side IS NULL OR @Side=0 OR (@Side=1 AND v.Amount<0) OR (@Side=2 AND v.Amount>0))
  AND @ScopeExists=1
  AND (@AccountID IS NOT NULL OR a.ID IS NOT NULL)
  AND (@CurrencyID IS NOT NULL OR c.ID IS NOT NULL)
OPTION(RECOMPILE);
IF ISNULL(@ShowInvoiceDetails,0)=1
BEGIN
    INSERT #EbsInvoiceTargets(EntryID,InvoiceKind)
    SELECT DISTINCT q.EntryID,
           CASE WHEN q.DocType LIKE N'فاتورة مشتريات%' THEN 1
                WHEN q.DocType=N'عمليات البيع اليومية' THEN 2
                WHEN q.DocType=N'فاتورة توريد مشتقات' THEN 3 END
    FROM #EbsStatementRows5 AS q
    WHERE q.RowKind=1
      AND (q.DocType LIKE N'فاتورة مشتريات%'
        OR q.DocType=N'عمليات البيع اليومية'
        OR q.DocType=N'فاتورة توريد مشتقات');
    -- فواتير المشتريات وفواتير توريد المشتقات
    INSERT #EbsInvoiceLines(EntryID,LineText)
    SELECT t.EntryID,
           NCHAR(10)+N'-'+REPLACE(CONVERT(varchar(50),CAST(ABS(SUM(sd.quitity)) AS money),1),'.00','')
           +N' لتر '+CONVERT(nvarchar(max),m.materialName)
           +N' من سعر '+CONVERT(nvarchar(60),sd.price)
    FROM #EbsInvoiceTargets t
    JOIN dbo.tblStation_EntriesDetails sd ON sd.EntryID=t.EntryID
    JOIN dbo.tblMaterials m ON m.id=sd.materialID
    WHERE t.InvoiceKind IN (1,3)
    GROUP BY t.EntryID,m.materialName,sd.price;
    -- عمليات البيع اليومية
    INSERT #EbsInvoiceLines(EntryID,LineText)
    SELECT t.EntryID,
           NCHAR(10)+N'-'+REPLACE(CONVERT(varchar(50),CAST(ABS(SUM(ds.deff)) AS money),1),'.00','')
           +N' لتر '+CONVERT(nvarchar(max),m.materialName)
           +N' من سعر '+CONVERT(nvarchar(60),ds.price)
    FROM #EbsInvoiceTargets t
    JOIN dbo.tblStation_Entries se ON se.EntryID=t.EntryID
    JOIN dbo.tblStation_DailySalse ds ON ds.st_entryID=se.id
    JOIN dbo.tblMaterials m ON m.id=ds.materialID
    WHERE t.InvoiceKind=2
    GROUP BY t.EntryID,m.materialName,ds.price;
    -- FOR XML PATH(TYPE) يحفظ الأحرف مثل & و < داخل أسماء المواد.
    INSERT #EbsInvoiceDetails(EntryID,Details)
    SELECT t.EntryID,
           (SELECT ln.LineText AS [text()]
            FROM #EbsInvoiceLines ln
            WHERE ln.EntryID=t.EntryID
            ORDER BY ln.LineID
            FOR XML PATH(''),TYPE).value('.','nvarchar(max)')
    FROM #EbsInvoiceTargets t
    WHERE EXISTS (SELECT 1 FROM #EbsInvoiceLines ln WHERE ln.EntryID=t.EntryID);
END;
DECLARE @BlockSize bigint = 32;
;WITH Ordered AS
(
    SELECT ROW_NUMBER() OVER(PARTITION BY AccountID,CurrencyID ORDER BY RowKind,TheDate,EntryID,DetailID) AS RowNo,
           DENSE_RANK() OVER(ORDER BY AccountID,CurrencyID) AS GroupNo,
           AccountID,CurrencyID,
           RowKind,DetailID,EntryID,TheDate,Amount,BalanceConforming,
           CONVERT(decimal(38,0),ROUND(Amount,0,1))*CONVERT(decimal(5,0),10000)
           + CONVERT(decimal(38,0),(Amount % 1)*10000) AS AmountUnits
    FROM #EbsStatementRows5
)
SELECT AccountID,CurrencyID,GroupNo,RowNo,(RowNo-1)/@BlockSize AS BlockNo,
       RowKind,DetailID,EntryID,TheDate,Amount,BalanceConforming,AmountUnits
INTO #EbsStatementNumbers
FROM Ordered
OPTION(RECOMPILE,MAXDOP 1);
CREATE UNIQUE CLUSTERED INDEX IX_EbsStatement_Number
ON #EbsStatementNumbers(GroupNo,RowNo) WITH(MAXDOP=1);
CREATE NONCLUSTERED INDEX IX_EbsStatement_Block
ON #EbsStatementNumbers(GroupNo,BlockNo,RowNo) INCLUDE(AmountUnits) WITH(MAXDOP=1);
-- فهرس منفصل يربط البيان بعد الحساب؛ لا يدخل نص البيان في فرز الرصيد.
CREATE UNIQUE NONCLUSTERED INDEX IX_EbsStatement_Display
ON #EbsStatementRows5(AccountID,CurrencyID,RowKind,EntryID,DetailID) WITH(MAXDOP=1);
SELECT GroupNo,BlockNo,SUM(AmountUnits) AS TotalUnits
INTO #EbsStatementBlocks
FROM #EbsStatementNumbers
GROUP BY GroupNo,BlockNo
OPTION(MAXDOP 1);
CREATE UNIQUE CLUSTERED INDEX IX_EbsStatement_BlockTotal
ON #EbsStatementBlocks(GroupNo,BlockNo) WITH(MAXDOP=1);
;WITH BlockCarry AS
(
    SELECT GroupNo,BlockNo,TotalUnits,CONVERT(decimal(38,0),0) AS PriorUnits
    FROM #EbsStatementBlocks WHERE BlockNo=0
    UNION ALL
    SELECT b.GroupNo,b.BlockNo,b.TotalUnits,c.PriorUnits+c.TotalUnits
    FROM BlockCarry c
    JOIN #EbsStatementBlocks b ON b.GroupNo=c.GroupNo AND b.BlockNo=c.BlockNo+1
)
SELECT GroupNo,BlockNo,PriorUnits INTO #EbsStatementCarry
FROM BlockCarry
OPTION(MAXRECURSION 0,MAXDOP 1);
CREATE UNIQUE CLUSTERED INDEX IX_EbsStatement_Carry
ON #EbsStatementCarry(GroupNo,BlockNo) WITH(MAXDOP=1);
-- أقصى عدد صفوف في هذا الجمع 32 لكل حركة، مهما كبر حجم الكشف.
SELECT n.GroupNo,n.RowNo,n.BlockNo,x.WithinUnits
INTO #EbsStatementWithin
FROM #EbsStatementNumbers n
CROSS APPLY
(
    SELECT SUM(b.AmountUnits) AS WithinUnits
    FROM
    (
        SELECT TOP(@BlockSize) p.AmountUnits
        FROM #EbsStatementNumbers p
        WHERE p.GroupNo=n.GroupNo AND p.BlockNo=n.BlockNo AND p.RowNo<=n.RowNo
        ORDER BY p.RowNo DESC
    ) b
) x
OPTION(RECOMPILE,MAXDOP 1);
CREATE UNIQUE CLUSTERED INDEX IX_EbsStatement_Within
ON #EbsStatementWithin(GroupNo,RowNo) WITH(MAXDOP=1);
-- اسم كل عملة يجلب مرة، ثم يعرض قبل التاريخ حتى عند تحديد مرشح العملة.
SELECT n.CurrencyID,c.CurrencyName
INTO #EbsStatementCurrencies
FROM (SELECT CurrencyID FROM #EbsStatementNumbers GROUP BY CurrencyID) n
JOIN dbo.tblCurrencies c ON c.ID=n.CurrencyID;
CREATE UNIQUE CLUSTERED INDEX IX_EbsStatement_Currency ON #EbsStatementCurrencies(CurrencyID);
;WITH Running AS
(
    SELECT n.*,nx.EntryID AS NextEntryID,
           CONVERT(decimal(38,4),(c.PriorUnits+w.WithinUnits)*CONVERT(decimal(5,4),0.0001)) AS SignedBalance
    FROM #EbsStatementNumbers n
    JOIN #EbsStatementWithin w ON w.GroupNo=n.GroupNo AND w.RowNo=n.RowNo
    JOIN #EbsStatementCarry c ON c.GroupNo=n.GroupNo AND c.BlockNo=n.BlockNo
    LEFT JOIN #EbsStatementNumbers nx ON nx.GroupNo=n.GroupNo AND nx.RowNo=n.RowNo+1
)
SELECT * INTO #EbsRunning FROM Running OPTION(RECOMPILE,MAXDOP 1);
-- إجماليات السجلات الظاهرة للعملة، بما فيها سطر الرصيد السابق إذا ظهر.
SELECT CurrencyID,
       SUM(CASE WHEN Amount<0 THEN ABS(Amount) ELSE CONVERT(decimal(38,4),0) END) AS TotalDebit,
       SUM(CASE WHEN Amount>0 THEN Amount ELSE CONVERT(decimal(38,4),0) END) AS TotalCredit
INTO #EbsCurrencyTotalsBalance
FROM #EbsRunning
GROUP BY CurrencyID;
INSERT #EbsFmt5(Value)
SELECT Value FROM
(
    SELECT ABS(Amount) AS Value FROM #EbsRunning
    UNION
    SELECT ABS(SignedBalance) FROM #EbsRunning
    UNION
    SELECT TotalDebit FROM #EbsCurrencyTotalsBalance
    UNION
    SELECT TotalCredit FROM #EbsCurrencyTotalsBalance
    UNION
    SELECT ABS(TotalCredit-TotalDebit) FROM #EbsCurrencyTotalsBalance
) x;
-- Formatting runs in separate simple statements; no nested expression expansion.
UPDATE #EbsFmt5
SET Grouped = REVERSE(LEFT(CONVERT(varchar(60), Value), CHARINDEX('.', CONVERT(varchar(60), Value))-1)),
    Decimals = RIGHT(CONVERT(varchar(60), Value),4);
SET @CommaPos = 4;
WHILE @CommaPos <= 44
BEGIN
    UPDATE #EbsFmt5 SET Grouped = STUFF(Grouped,@CommaPos,0,',')
    WHERE LEN(Grouped) >= @CommaPos;
    SET @CommaPos = @CommaPos + 4;
END;
SET @TrimStep = 0;
WHILE @TrimStep < 4
BEGIN
    UPDATE #EbsFmt5 SET Decimals = LEFT(Decimals,LEN(Decimals)-1)
    WHERE RIGHT(Decimals,1)='0';
    SET @TrimStep = @TrimStep + 1;
END;
UPDATE #EbsFmt5
SET DisplayValue = CASE WHEN Value=0 THEN ''
     ELSE REVERSE(Grouped)+CASE WHEN Decimals='' THEN '' ELSE '.'+Decimals END END;
SELECT
    r.CurrencyID AS SortCurrencyID, CONVERT(tinyint,0) AS SortKind, r.AccountID AS SortAccountID, r.RowNo AS SortRowNo,
    CASE WHEN r.Amount<0 THEN fa.DisplayValue ELSE '' END AS [مدين],
    CASE WHEN r.Amount>0 THEN fa.DisplayValue ELSE '' END AS [دائن],
    CASE WHEN r.SignedBalance=0 THEN '' ELSE fb.DisplayValue END AS [الرصيد],
    CASE WHEN r.SignedBalance>0 THEN N'له' WHEN r.SignedBalance<0 THEN N'عليه' ELSE N'صفر' END AS [حالته],
    CONVERT(nvarchar(150),cx.CurrencyName) AS [العملة],
    ISNULL(s.DocType,N'') AS [العملية],ISNULL(CONVERT(nvarchar(30),s.DocID),N'') AS [رقمها],
    CASE WHEN r.RowKind=1 THEN ISNULL(CONVERT(nvarchar(23),r.TheDate,103),N'') ELSE N'' END AS [التاريخ],
    ISNULL(CASE WHEN r.RowKind=0 THEN CONVERT(nvarchar(max),N'رصيد سابق')
      WHEN cf.Balance IS NULL THEN
        CASE WHEN ISNULL(@ShowInvoiceDetails,0)=1 AND inv.EntryID IS NOT NULL
             THEN COALESCE(s.Notes,N'') ELSE s.Notes END
      WHEN (@RoundDigits IS NULL AND cf.Balance=ABS(r.SignedBalance))
        OR (@RoundDigits IS NOT NULL AND rounded.ConformingValue=rounded.StatementValue)
        THEN N'الرصيد مطابق/'+COALESCE(s.Notes,N'')
      ELSE N'خطأ في الرصيد المطابق/'+COALESCE(s.Notes,N'') END
      + CASE WHEN ISNULL(@ShowInvoiceDetails,0)=1 THEN COALESCE(inv.Details,N'') ELSE N'' END,N'') AS [البيان],
    ISNULL(CONVERT(nvarchar(150),cx.CurrencyName),N'') AS [Currency],
    -- 0: لا توجد مطابقة لهذا السجل، 1: خطأ، 2: مطابق.
    -- تُفحص المطابقة في آخر سطر تفصيلي للقيد وفق منطق البيان الأصلي.
    CONVERT(nvarchar(1),
      CASE WHEN cf.Balance IS NULL THEN 0
           WHEN (@RoundDigits IS NULL AND cf.Balance=ABS(r.SignedBalance))
             OR (@RoundDigits IS NOT NULL AND rounded.ConformingValue=rounded.StatementValue)
           THEN 2 ELSE 1 END) AS [Conf],
    CASE WHEN r.RowKind=1 THEN CONVERT(nvarchar(30),r.EntryID) ELSE N'' END AS [EntryID]
INTO #EbsDisplayBalance
FROM #EbsRunning r
LEFT JOIN #EbsInvoiceDetails inv ON inv.EntryID=r.EntryID AND r.RowKind=1
JOIN #EbsFmt5 fa ON fa.Value=ABS(r.Amount)
JOIN #EbsFmt5 fb ON fb.Value=ABS(r.SignedBalance)
JOIN #EbsStatementRows5 s ON s.AccountID=r.AccountID AND s.CurrencyID=r.CurrencyID AND s.RowKind=r.RowKind
                       AND s.EntryID=r.EntryID AND s.DetailID=r.DetailID
JOIN #EbsStatementCurrencies cx ON cx.CurrencyID=r.CurrencyID
CROSS APPLY
(
    SELECT CASE WHEN r.RowKind=1
       AND (r.NextEntryID<>r.EntryID OR r.NextEntryID IS NULL)
       THEN r.BalanceConforming END AS Balance
) cf
CROSS APPLY (SELECT CONVERT(float,cf.Balance) AS c,
                    CONVERT(float,ABS(r.SignedBalance)) AS b) AS fv
CROSS APPLY (SELECT ABS(fv.c)*@RoundPower AS c,
                    fv.b*@RoundPower AS b) AS scaled
CROSS APPLY (SELECT FLOOR(scaled.c) AS c,FLOOR(scaled.b) AS b) AS whole
CROSS APPLY
(
    SELECT
      CASE WHEN ABS(fv.c) >= 1.0E16 THEN fv.c ELSE SIGN(fv.c) *
        (whole.c + CASE WHEN scaled.c-whole.c > 0.5E0
            OR (scaled.c-whole.c = 0.5E0 AND whole.c-2.0E0*FLOOR(whole.c/2.0E0) = 1.0E0)
            THEN 1.0E0 ELSE 0.0E0 END)/@RoundPower END AS ConformingValue,
      CASE WHEN fv.b >= 1.0E16 THEN fv.b ELSE
        (whole.b + CASE WHEN scaled.b-whole.b > 0.5E0
            OR (scaled.b-whole.b = 0.5E0 AND whole.b-2.0E0*FLOOR(whole.b/2.0E0) = 1.0E0)
            THEN 1.0E0 ELSE 0.0E0 END)/@RoundPower END AS StatementValue
) AS rounded
OPTION(RECOMPILE,MAXDOP 1);
SELECT [مدين],[دائن],[الرصيد],[حالته],[العملة],[العملية],[رقمها],[التاريخ],[البيان],[Currency],[Conf],[EntryID]
FROM
(
    SELECT [مدين],[دائن],[الرصيد],[حالته],[العملة],[العملية],[رقمها],[التاريخ],[البيان],[Currency],[Conf],[EntryID],
           SortCurrencyID,SortKind,SortAccountID,SortRowNo
    FROM #EbsDisplayBalance
    UNION ALL
    SELECT CASE WHEN t.TotalDebit=0 THEN '' ELSE debitFmt.DisplayValue END,
           CASE WHEN t.TotalCredit=0 THEN '' ELSE creditFmt.DisplayValue END,
           N'الاجمالي',N'',N'',N'',N'',N'',N'',ISNULL(CONVERT(nvarchar(150),cx.CurrencyName),N''),N'',N'',
           t.CurrencyID,CONVERT(tinyint,1),CONVERT(bigint,0),CONVERT(bigint,0)
    FROM #EbsCurrencyTotalsBalance t
    JOIN #EbsFmt5 debitFmt ON debitFmt.Value=t.TotalDebit
    JOIN #EbsFmt5 creditFmt ON creditFmt.Value=t.TotalCredit
    JOIN #EbsStatementCurrencies cx ON cx.CurrencyID=t.CurrencyID
    UNION ALL
    SELECT CASE WHEN t.TotalDebit>t.TotalCredit THEN diffFmt.DisplayValue ELSE '' END,
           CASE WHEN t.TotalCredit>t.TotalDebit THEN diffFmt.DisplayValue ELSE '' END,
           N'الرصيد',CASE WHEN t.TotalCredit>t.TotalDebit THEN N'له' WHEN t.TotalDebit>t.TotalCredit THEN N'عليه' ELSE N'صفر' END,
           N'',N'',N'',N'',N'',ISNULL(CONVERT(nvarchar(150),cx.CurrencyName),N''),N'',N'',
           t.CurrencyID,CONVERT(tinyint,2),CONVERT(bigint,0),CONVERT(bigint,0)
    FROM #EbsCurrencyTotalsBalance t
    JOIN #EbsFmt5 diffFmt ON diffFmt.Value=ABS(t.TotalCredit-t.TotalDebit)
    JOIN #EbsStatementCurrencies cx ON cx.CurrencyID=t.CurrencyID
) result
ORDER BY SortCurrencyID,SortKind,SortAccountID,SortRowNo
OPTION(RECOMPILE,MAXDOP 1);
DROP TABLE #EbsDisplayBalance;
DROP TABLE #EbsCurrencyTotalsBalance;
DROP TABLE #EbsInvoiceDetails;
DROP TABLE #EbsInvoiceLines;
DROP TABLE #EbsInvoiceTargets;
DROP TABLE #EbsFmt5;
DROP TABLE #EbsRunning;
DROP TABLE #EbsStatementRows5;
DROP TABLE #EbsStatementConforming5;
DROP TABLE #EbsStatementNumbers;
DROP TABLE #EbsStatementBlocks;
DROP TABLE #EbsStatementCarry;
DROP TABLE #EbsStatementWithin;
DROP TABLE #EbsStatementCurrencies;
END TRY
BEGIN CATCH
    IF OBJECT_ID('tempdb..#EbsInvoiceDetails') IS NOT NULL DROP TABLE #EbsInvoiceDetails;
    IF OBJECT_ID('tempdb..#EbsInvoiceLines') IS NOT NULL DROP TABLE #EbsInvoiceLines;
    IF OBJECT_ID('tempdb..#EbsInvoiceTargets') IS NOT NULL DROP TABLE #EbsInvoiceTargets;
    IF OBJECT_ID('tempdb..#EbsDisplayBalance') IS NOT NULL DROP TABLE #EbsDisplayBalance;
    IF OBJECT_ID('tempdb..#EbsCurrencyTotalsBalance') IS NOT NULL DROP TABLE #EbsCurrencyTotalsBalance;
    IF OBJECT_ID('tempdb..#EbsFmt5') IS NOT NULL DROP TABLE #EbsFmt5;
    IF OBJECT_ID('tempdb..#EbsRunning') IS NOT NULL DROP TABLE #EbsRunning;
    IF OBJECT_ID('tempdb..#EbsStatementRows5') IS NOT NULL DROP TABLE #EbsStatementRows5;
    IF OBJECT_ID('tempdb..#EbsStatementConforming5') IS NOT NULL DROP TABLE #EbsStatementConforming5;
    IF OBJECT_ID('tempdb..#EbsStatementNumbers') IS NOT NULL DROP TABLE #EbsStatementNumbers;
    IF OBJECT_ID('tempdb..#EbsStatementBlocks') IS NOT NULL DROP TABLE #EbsStatementBlocks;
    IF OBJECT_ID('tempdb..#EbsStatementCarry') IS NOT NULL DROP TABLE #EbsStatementCarry;
    IF OBJECT_ID('tempdb..#EbsStatementWithin') IS NOT NULL DROP TABLE #EbsStatementWithin;
    IF OBJECT_ID('tempdb..#EbsStatementCurrencies') IS NOT NULL DROP TABLE #EbsStatementCurrencies;
    DECLARE @ErrorText nvarchar(2048),@ErrorNumber int,@ErrorLine int;
    SELECT @ErrorText=ERROR_MESSAGE(),@ErrorNumber=ERROR_NUMBER(),@ErrorLine=ERROR_LINE();
    RAISERROR(N'%s (SQL error %d, line %d)',16,1,@ErrorText,@ErrorNumber,@ErrorLine);
    RETURN;
END CATCH;



