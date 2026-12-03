using System.Data;

namespace PetroX.Api.Features.ReportsBackend;

internal static class OperationalReportsBackend
{
    internal const string Overdue = """
SELECT a.AccountName AS [اسم الحساب],ABS(SUM(v.MCAmount)) AS [المبلغ المتبقي],DATEDIFF(day,MAX(v.thed),@asOfDate) AS [عدد الأيام],CONVERT(varchar,MAX(v.thed),103) AS [تاريخ آخر عملية],a.ID AS AccountID
FROM dbo.vewMain v JOIN dbo.tblAccounts a ON a.ID=v.AccountID
WHERE a.System=0 AND v.thed<@endDate AND (@accountId=0 OR a.ID=@accountId)
AND (@selectedCount=0 OR EXISTS(SELECT 1 FROM #BackendReportSelectedAccounts x WHERE x.ID=a.ID))
AND NOT EXISTS(SELECT 1 FROM #BackendReportExcludedAccounts x WHERE x.ID=a.ID)
GROUP BY a.ID,a.AccountName HAVING DATEDIFF(day,MAX(v.thed),@asOfDate)>=30 AND SUM(v.MCAmount)<0
ORDER BY MAX(v.thed),a.ID;
""";
    internal const string History = """
SELECT h.ID AS historyId,h.docid,h.columnsname,h.Description,h.DescriptionNew,h.optype AS [نوع العملية],h.doctype AS [نوع المستند],h.thedate AS [تاريخ العملية],u.UserName AS [اسم المستخدم]
FROM dbo.tblHistory h JOIN dbo.tblUsers u ON u.ID=h.UserID
WHERE (@userId=0 OR h.UserID=@userId) AND (@historyId=0 OR h.ID=@historyId)
AND (@documentExact IS NULL OR h.doctype=@documentExact) AND (@operationType IS NULL OR h.optype=@operationType)
AND (@ignoreHistoryDate=1 OR ((@fromDate IS NULL OR h.thedate>=@fromDate) AND h.thedate<@endDate)) ORDER BY h.ID;
""";
    internal static DataTable HistoryDetails(DataTable history)
    {
        var result=new DataTable();result.Columns.Add("الحقل");result.Columns.Add("القيمة السابقة");result.Columns.Add("القيمة الجديدة");
        foreach(DataRow record in history.Rows)
        {
            string[] names=ReportsBackendService.Text(record["columnsname"]).Split('$'),old=ReportsBackendService.Text(record["Description"]).Split('$'),current=ReportsBackendService.Text(record["DescriptionNew"]).Split('$');
            for(int i=0;i<names.Length;i++)result.Rows.Add(names[i],i<old.Length?old[i]:"",i<current.Length?current[i]:"");
        }
        return result;
    }
}
