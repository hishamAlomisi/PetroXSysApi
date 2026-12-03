using PetroX.Api.Features.AccountingBackend;
using PetroX.Api.Infrastructure;

namespace PetroX.Api.Features.DocumentPrinting;

public sealed partial class BackendDocumentPrintService
{
    public async Task<DocumentPrintData> ClosureDataAsync(ClosurePrintFilter filter,UserContext actor,AccountingService accounting,CancellationToken ct=default)
    {
        string F(decimal value) => value == 0 ? "" : actor.DisplayNumber(value);
        var selected=filter.SelectedAccountIds?.ToArray()??[];
        if(selected.Length>20000||selected.Any(x=>x<=0)||selected.Distinct().Count()!=selected.Length)throw new ApiException(4000,"حدد حسابات الطباعة دون تكرار.","selectedAccountIds");
        var selectedRows=filter.SelectedRowIndexes?.ToHashSet();
        if(selectedRows?.Count==0)throw new ApiException(4000,"حدد صفوف الطباعة.","selectedRowIndexes");
        var snapshot=await accounting.ClosurePrintSnapshotAsync(new(filter.AsOf,filter.PostingDate,filter.AccountIds,filter.ClosingAccountId),actor,selected.Length==0&&selectedRows==null?"button2":"button6",ct);
        if(selected.Any(id=>!snapshot.Preview.Rows.Any(x=>x.AccountId==id)))throw new ApiException(4000,"الاختيار يتضمن حساباً خارج معاينة الإقفال.","selectedAccountIds");
        bool desktopGrid=filter.ExpectedVersion!=null;
        if((desktopGrid || selectedRows!=null) && filter.ExpectedVersion!=snapshot.Preview.Version ||
           selectedRows?.Any(i=>i<0 || i>snapshot.Preview.Rows.Count+1)==true)
            throw new ApiException(4093,"تغيرت الأرصدة؛ حدّث المعاينة وأعد تحديد الصفوف.","selectedRowIndexes",409);
        var entries=snapshot.Preview.Rows;
        var rows=new List<IReadOnlyDictionary<string,string>>();
        Dictionary<string,string> PrintRow(string name,string currency,string debit,string credit,string mcDebit,string mcCredit)=>new()
        {
            ["maden"]=debit,["daen"]=credit,["currency"]=currency,["accountname"]=name,
            ["notes"]=mcDebit,["date"]=mcCredit,["username"]=actor.UserName,["time"]=filter.PostingDate.ToString("dd/MM/yyyy"),["type"]="كشف إقفال الحسابات",
            ["ExchangeNameA"]=config["Printing:ArabicName"]??"بترو إكس",["ExchangeNameE"]=config["Printing:EnglishName"]??"PetroX",["AddressA"]=config["Printing:ArabicAddress"]??"",["AddressE"]=config["Printing:EnglishAddress"]??"",["Tell"]=config["Printing:Telephone"]??""
        };
        for(int i=0;i<entries.Count;i++)
        {
            var x=entries[i];
            if(selectedRows!=null && !selectedRows.Contains(i) || selected.Length>0 && !selected.Contains(x.AccountId) || desktopGrid && x.McAmount==0)continue;
            decimal side=desktopGrid?x.McAmount:x.Amount;
            rows.Add(PrintRow(x.AccountName,snapshot.CurrencyNames.GetValueOrDefault(x.CurrencyId,""),
                side<0?F(Math.Abs(x.Amount)):"",side>0?F(Math.Abs(x.Amount)):"",
                x.McAmount<0?F(-x.McAmount):"",x.McAmount>0?F(x.McAmount):""));
        }
        if(desktopGrid && selected.Length==0)
        {
            var balances=entries.GroupBy(x=>x.AccountId).Select(group=>group.Sum(x=>x.McAmount)).ToArray();
            if(selectedRows==null || selectedRows.Contains(entries.Count))
                rows.Add(PrintRow("الإجمالي","","","",F(-balances.Where(x=>x<0).Sum()),F(balances.Where(x=>x>0).Sum())));
            decimal net=balances.Sum();
            if(selectedRows==null || selectedRows.Contains(entries.Count+1))
                rows.Add(PrintRow("الرصيد","","","",net<0?F(-net):"",net>0?F(net):""));
        }
        return Data(filter.IncludeHeader?"account-closure":"account-closure-plain","كشف إقفال الحسابات",new{snapshot.Preview,selected,selectedRows=selectedRows?.Order(),desktopGrid,filter.IncludeHeader},rows,actor);
    }
}
