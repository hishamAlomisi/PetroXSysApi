using System.Data;

namespace PetroX.Api.Features.ReportsBackend;

internal static class CurrencyDifferenceReportsBackend
{
    internal const string Selection = """
SELECT COUNT_BIG(*) FROM #BackendReportSelectedAccounts x WHERE NOT EXISTS(
 SELECT 1 FROM dbo.tblAccounts a WHERE a.ID=x.ID AND a.AccountNumber LIKE '412%' AND a.AccountNumber<>'412');
""";
    internal static string Query(BackendReportFilter f) => $"""
SELECT CAST(v.Amount AS decimal(38,8)) AS Amount,CAST(v.MCAmount AS decimal(38,8)) AS MCAmount,
 v.currencyID,v.currency,v.thed,v.doctype,v.docid,v.notes,v.parentID,v.AccountID
FROM dbo.vewMain v JOIN dbo.tblAccounts a ON a.ID=v.AccountID
WHERE a.AccountNumber LIKE '412%' AND a.AccountNumber<>'412'
AND {BranchReportsBackendSql.AccountPredicate}
{(f.OnlySelectedAccounts ? "AND @selectedCount>0" : "")}
AND (@currencyId=0 OR v.currencyID=@currencyId) AND v.thed<@endDate
AND (@fromDate IS NULL OR @noPreviousAmount=0 OR v.thed>=@fromDate)
ORDER BY v.currencyID,v.thed,v.parentID,v.docid,v.AccountID,v.Amount,v.MCAmount,v.notes;
""";

    internal static DataTable Build(DataTable ledger,BackendReportFilter f,DateTime? start)
    {
        var table=new DataTable();
        foreach(var (name,type) in new[]{("مدين",typeof(decimal)),("دائن",typeof(decimal)),("الرصيد",typeof(decimal)),("حالته",typeof(string)),("العملة",typeof(string)),("التاريخ",typeof(string)),("المستند",typeof(string)),("رقمه",typeof(string)),("البيان",typeof(string)),("currencyID",typeof(long)),("rowType",typeof(string))})table.Columns.Add(name,type);
        foreach(var currency in ledger.Rows.Cast<DataRow>().GroupBy(r=>ReportsBackendService.Text(r["currencyID"])))
        {
            var all=currency.ToArray();var current=all.Where(r=>!start.HasValue||Convert.ToDateTime(r["thed"])>=start.Value).ToArray();
            var previous=all.Where(r=>start.HasValue&&Convert.ToDateTime(r["thed"])<start.Value).ToArray();
            string name=ReportsBackendService.Text(all[0]["currency"]);long id=Convert.ToInt64(all[0]["currencyID"]);
            decimal balance=0,debit=0,credit=0;
            void Add(decimal dr,decimal cr,decimal signed,string date,string document,string number,string notes,string kind)
            {
                balance+=signed;debit+=dr;credit+=cr;
                if(table.Rows.Count>=ReportsBackendService.MaximumRows)throw new PetroX.Api.Infrastructure.ApiException(4001,"التقرير كبير؛ اختر فترة أقصر أو مرشحاً محدداً.");
                table.Rows.Add(dr,cr,Math.Abs(balance),balance>0?"له":balance<0?"عليه":"صفر",name,date,document,number,notes,id,kind);
            }
            if(previous.Length>0&&!f.NoPreviousAmount)
            {
                decimal amount=previous.Sum(r=>ReportsBackendService.Amount(r["Amount"])),mc=previous.Sum(r=>ReportsBackendService.Amount(r["MCAmount"]));
                Add(mc<0?Math.Abs(amount):0,mc>0?Math.Abs(amount):0,amount,"","","","رصيد سابق","opening");
            }
            if(f.ReportKind==1)
            {
                foreach(var day in current.GroupBy(r=>Convert.ToDateTime(r["thed"]).Date).OrderBy(g=>g.Key))
                {
                    decimal amount=day.Sum(r=>ReportsBackendService.Amount(r["Amount"])),mc=day.Sum(r=>ReportsBackendService.Amount(r["MCAmount"]));
                    Add(mc<0?Math.Abs(amount):0,mc>0?Math.Abs(amount):0,amount,day.Key.ToString("dd/MM/yyyy"),"","","إجمالي اليوم","data");
                }
            }
            else foreach(var row in current)
            {
                decimal amount=ReportsBackendService.Amount(row["Amount"]),mc=ReportsBackendService.Amount(row["MCAmount"]);
                Add(mc<0?Math.Abs(amount):0,mc>0?Math.Abs(amount):0,amount,Convert.ToDateTime(row["thed"]).ToString("dd/MM/yyyy"),ReportsBackendService.Text(row["doctype"]),ReportsBackendService.Text(row["docid"]),ReportsBackendService.Text(row["notes"]),"data");
            }
            if(current.Length>0||previous.Length>0)
            {
                var totalsRows=current.Concat(f.NoPreviousAmount?Array.Empty<DataRow>():previous).ToArray();
                debit=totalsRows.Where(r=>ReportsBackendService.Amount(r["MCAmount"])<0).Sum(r=>Math.Abs(ReportsBackendService.Amount(r["Amount"])));
                credit=totalsRows.Where(r=>ReportsBackendService.Amount(r["MCAmount"])>0).Sum(r=>Math.Abs(ReportsBackendService.Amount(r["Amount"])));
                table.Rows.Add(debit,credit,Math.Abs(balance),balance>0?"له":balance<0?"عليه":"صفر",name,"","","","الإجمالي",id,"total");
                table.Rows.Add(Math.Max(debit-credit,0),Math.Max(credit-debit,0),Math.Abs(balance),balance>0?"له":balance<0?"عليه":"صفر",name,"","","",credit>debit?"الرصيد لكم":credit<debit?"الرصيد عليكم":"الرصيد",id,"closing");
            }
        }
        return table;
    }
}
