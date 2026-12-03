namespace PetroX.Api.Features.ReportsBackend;

// Local, read-only equivalent of cls_login.getsList_OFAcc and the active branch reports.
// All identifiers and branch names are read on the server; no client SQL or dynamic EXEC.
internal static class BranchReportsBackendSql
{
    internal const string Membership = """
SET NOCOUNT ON;
CREATE TABLE #BackendBranchAccounts(ID bigint NOT NULL, BranchId bigint NOT NULL, BranchName nvarchar(250) COLLATE DATABASE_DEFAULT NOT NULL, PRIMARY KEY(ID,BranchId));
DECLARE @customer nvarchar(100)=N'1227',@supplier nvarchar(100)=N'1238';
IF OBJECT_ID(N'dbo.tblBasicSystemSettings',N'U') IS NOT NULL
 SELECT @customer=COALESCE(NULLIF(CustomerParentAccountNumber,N''),@customer),@supplier=COALESCE(NULLIF(SupplierParentAccountNumber,N''),@supplier) FROM dbo.tblBasicSystemSettings WHERE ID=1;
;WITH DirectIds AS (
 SELECT BranchId,ID FROM #BackendBranchDirectIds
), FirstCustomer AS (
 SELECT p.groupID,MIN(a.ID) AS ID FROM dbo.tbl_Accounts_permessions p JOIN dbo.tblAccounts a ON a.ID=p.accountID
 WHERE a.AccountNumber LIKE @customer+'%' AND a.AccountNumber<>@customer GROUP BY p.groupID
), FirstSupplier AS (
 SELECT p.groupID,MIN(a.ID) AS ID FROM dbo.tbl_Accounts_permessions p JOIN dbo.tblAccounts a ON a.ID=p.accountID
 WHERE a.AccountNumber LIKE @supplier+'%' AND a.AccountNumber<>@supplier GROUP BY p.groupID
), Expanded AS (
 SELECT BranchId,ID FROM DirectIds WHERE ID>0
 UNION SELECT f.groupID,a.ID FROM FirstCustomer f JOIN dbo.tblAccounts parent ON parent.ID=f.ID JOIN dbo.tblAccounts a ON a.AccountNumber LIKE parent.AccountNumber+'%' AND a.AccountNumber<>parent.AccountNumber
 UNION SELECT f.groupID,a.ID FROM FirstSupplier f JOIN dbo.tblAccounts parent ON parent.ID=f.ID JOIN dbo.tblAccounts a ON a.AccountNumber LIKE parent.AccountNumber+'%' AND a.AccountNumber<>parent.AccountNumber
)
INSERT INTO #BackendBranchAccounts(ID,BranchId,BranchName)
 SELECT DISTINCT e.ID,e.BranchId,CASE WHEN g.userGroupName=N'مدراء النظام' THEN N'المركز الرئيسي' ELSE g.userGroupName END
 FROM Expanded e JOIN dbo.tblUserGroup g ON g.ID=e.BranchId JOIN dbo.tblAccounts a ON a.ID=e.ID
 WHERE NOT EXISTS(SELECT 1 FROM #BackendReportExcludedAccounts x WHERE x.ID=e.ID);
""";

    internal const string AccountPredicate = """
(@accountId=0 OR v.AccountID=@accountId)
AND (@selectedCount=0 OR EXISTS(SELECT 1 FROM #BackendReportSelectedAccounts x WHERE x.ID=v.AccountID))
AND (@permissionGroupId=0 OR EXISTS(SELECT 1 FROM #BackendBranchAccounts b WHERE b.ID=v.AccountID AND b.BranchId=@permissionGroupId))
AND NOT EXISTS(SELECT 1 FROM #BackendReportExcludedAccounts x WHERE x.ID=v.AccountID)
""";

    internal static string Query(BackendReportFilter f,bool totals=false)
    {
        string currencyFilter=f.ReportKind==2?"":"AND (@currencyId=0 OR v.currencyID=@currencyId)";
        string baseSql=$"""
;WITH Ledger AS (
 SELECT v.* FROM dbo.vewMain v WHERE (@fromDate IS NULL OR v.thed>=@fromDate) AND v.thed<@endDate
 AND {AccountPredicate} {currencyFilter}
 AND (@hideIncomeExpense=0 OR (v.AccountNumber NOT LIKE '3%' AND v.AccountNumber NOT LIKE '4%'))
), Assigned AS (
 SELECT v.Amount,v.MCAmount,v.currencyID,v.currency,
 CASE WHEN {(totals?"1=0":"@mergeProfitLoss=0")} AND v.ref=N'حساب الأرباح والخسائر' AND @reportKind IN(0,3) THEN v.fathername+N'('+b.BranchName+N')' ELSE b.BranchName END AS BranchName,
 CASE WHEN {(totals?"1=0":"@mergeProfitLoss=0")} AND v.ref=N'حساب الأرباح والخسائر' AND @reportKind IN(0,3) THEN 1 ELSE 0 END AS Section
 FROM Ledger v JOIN #BackendBranchAccounts b ON b.ID=v.AccountID WHERE (@permissionGroupId=0 OR b.BranchId=@permissionGroupId)
 UNION ALL
 SELECT v.Amount,v.MCAmount,v.currencyID,v.currency,v.accountname+N'(لاتنتمي لأي فرع)',2 FROM Ledger v
 WHERE @includeUnassigned=1 AND NOT EXISTS(SELECT 1 FROM #BackendBranchAccounts b WHERE b.ID=v.AccountID)
)
""";
        if(f.ReportKind==3)
        {
            List<string> fields=[];
            foreach(var (id,name) in new[]{(1,"اليمني"),(2,"السعودي"),(3,"الدولار"),(5,"الذهب")})
            {
                string sum=$"SUM(CASE WHEN currencyID={id} THEN Amount ELSE 0 END)";
                fields.Add($"CASE WHEN {sum}<0 AND @side<>'credit' THEN ABS({sum}) ELSE 0 END AS [{name} مدين]");
                fields.Add($"CASE WHEN {sum}>0 AND @side<>'debit' THEN ABS({sum}) ELSE 0 END AS [{name} دائن]");
            }
            string having=string.Join(" OR ",new[]{1,2,3,5}.Select(id=>$"SUM(CASE WHEN currencyID={id} THEN Amount ELSE 0 END)"+(f.Side=="debit"?"<0":f.Side=="credit"?">0":"<>0")));
            return baseSql+"SELECT "+string.Join(',',fields)+",BranchName AS [اسم الفرع] FROM Assigned GROUP BY BranchName,Section HAVING "+having+" ORDER BY Section,BranchName";
        }
        if(f.ReportKind==2)
            return baseSql+"SELECT CASE WHEN SUM(MCAmount)<0 AND @side<>'credit' THEN ROUND(ABS(SUM(MCAmount))/@exchangePrice,2) ELSE 0 END AS [المقابل مدين],CASE WHEN SUM(MCAmount)>0 AND @side<>'debit' THEN ROUND(ABS(SUM(MCAmount))/@exchangePrice,2) ELSE 0 END AS [المقابل دائن],BranchName AS [اسم الفرع] FROM Assigned GROUP BY BranchName HAVING SUM(MCAmount)"+(f.Side=="debit"?"<0":f.Side=="credit"?">0":"<>0")+" ORDER BY BranchName";
        string grouping=f.ReportKind==1?"Ledger":"Assigned";
        string nameField=f.ReportKind==1?"N'إجمالي الحسابات'":"BranchName";
        string group=f.ReportKind==1?"currency,currencyID":"currency,currencyID,BranchName,Section";
        return baseSql+$"SELECT CASE WHEN SUM(Amount)<0 AND @side<>'credit' THEN ABS(SUM(Amount)) ELSE 0 END AS [مدين],CASE WHEN SUM(Amount)>0 AND @side<>'debit' THEN ABS(SUM(Amount)) ELSE 0 END AS [دائن],currency AS [العملة],{nameField} AS [اسم الفرع],CASE WHEN SUM(Amount)<0 AND @side<>'credit' THEN ABS(SUM(MCAmount)) ELSE 0 END AS [المقابل مدين],CASE WHEN SUM(Amount)>0 AND @side<>'debit' THEN ABS(SUM(MCAmount)) ELSE 0 END AS [المقابل دائن],currencyID FROM {grouping} GROUP BY {group} HAVING SUM(Amount)"+(f.Side=="debit"?"<0":f.Side=="credit"?">0":"<>0")+" ORDER BY "+(f.ReportKind==1?"currencyID":"Section,BranchName,currencyID");
    }
}
