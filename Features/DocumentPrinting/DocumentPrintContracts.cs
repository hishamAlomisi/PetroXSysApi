using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;

namespace PetroX.Api.Features.DocumentPrinting;

public sealed record AccountDirectoryPrintFilter(string? Search = null, IReadOnlyList<long>? AccountIds = null, bool IncludeHeader = true);
public sealed record ClosurePrintFilter(DateOnly AsOf,DateOnly PostingDate,IReadOnlyList<long>? AccountIds,long ClosingAccountId,IReadOnlyList<long>? SelectedAccountIds=null,bool IncludeHeader=true,IReadOnlyList<int>? SelectedRowIndexes=null,string? ExpectedVersion=null);
public sealed record DocumentPrintData(string Template, string Title, string Version,
    IReadOnlyList<IReadOnlyDictionary<string,string>> Rows, IReadOnlyDictionary<string,string> Parameters);
internal sealed record DocumentPrintDefinition(string Kind,string Title,string Form,string Control,string Table,string DocumentType,string RowsTable,string RowsKey,string Template);

public static class DocumentPrintCatalog
{
    internal static readonly DocumentPrintDefinition[] Station = [
        new("purchases","فاتورة مشتريات","frmBuies","buttonX7","tblBuiesEntries","فاتورة مشتريات","tblBuiesEntriesDetails","BuyEntryID","buy-bill"),
        new("supplies","فاتورة توريد مشتقات","frmImportMaterials","buttonX7","tblImportEntries","فاتورة توريد مشتقات","tblImportEntriesDetails","BuyEntryID","import-bill"),
        new("sales-returns","فاتورة مرتجع مبيعات","frmReturnsMaterials","buttonX7","tblStation_ReturnEntries","فاتورة مرتجع مبيعات","tblStation_ReturnDetails","EntryID","return-bill"),
        new("special-purchases","فاتورة مشتريات مشتقات وأجور","frmSpecialBuies","btnPrintInvoice","tblBuyMaterials","فاتورة مشتريات مشتقات","tblAjoor","EntryID","special-buy"),
        new("quick-sales","فاتورة البيع اليومية 2","frmDailySalse2","buttonX7","tblStation_Entries","عمليات البيع اليومية","tblStation_DailySalse","st_EntryID","sale-bill")];
    internal static DocumentPrintDefinition FindStation(string kind)=>Station.SingleOrDefault(x=>x.Kind==kind)
        ??throw new ApiException(4040,"نوع مستند الطباعة غير موجود.","kind",404);
    public static IReadOnlyList<BackendScreenDescriptor> DescribeScreens()
    {
        var screens=Station.Select(d=>Screen("station-"+d.Kind,d.Title,d.Form,"station",[Operation("/api/v1/document-print/station/"+d.Kind+"/{entryId}",d.Control)])).ToList();
        foreach(var (kind,form,title) in new[]{("mixed","frmMixTies","قيد مزدوج"),("opening","frmFirstAmounts","رصيد افتتاحي")})
            screens.Add(Screen("journal-"+kind,title,form,"accounting",[Operation("/api/v1/document-print/journals/"+kind+"/{entryId}","btnPrint")]));
        foreach(var (kind,form,title) in new[]{("buy","frmBuyCurrencies","شراء العملات"),("sell","frmSellCurrencies","بيع العملات")})
            screens.Add(Screen("trade-"+kind,title,form,"accounting",[Operation("/api/v1/document-print/currency-trades/"+kind+"/{entryId}","buttonX1")]));
        BackendFieldDescriptor[] directory=[new("search","بحث"),new("accountIds","الحسابات المحددة","array",Fields:[new("value","الحساب","id",true,Lookup:"accounts")]),new("includeHeader","طباعة الترويسة","boolean")];
        screens.Add(Screen("account-directory","دليل الحسابات","frm_accounts","accounting",[
            new("directory-pdf","طباعة الكل","POST","/api/v1/document-print/account-directory","pdf",directory,"button3"),
            new("directory-selected-pdf","طباعة المحدد","POST","/api/v1/document-print/account-directory","pdf",directory.Select(x=>x.Name=="accountIds"?x with{Required=true}:x).ToArray(),"button4")]));
        BackendFieldDescriptor[] closure=[new("asOf","تاريخ الأرصدة","date",true),new("postingDate","تاريخ التقرير","date",true),new("accountIds","حسابات المعاينة مع فروعها","ids",true,Lookup:"accounts"),new("closingAccountId","حساب الإقفال","id",true,Lookup:"accounts"),new("selectedAccountIds","طباعة حسابات محددة من المعاينة","ids",Lookup:"accounts"),new("includeHeader","طباعة الترويسة","boolean")];
        screens.Add(Screen("account-closure","كشف إقفال الحسابات","frm_ConstLocks","accounting",[
            new("closure-pdf","طباعة الكل","POST","/api/v1/document-print/account-closure","pdf",closure,"button2"),
            new("closure-selected-pdf","طباعة المحدد","POST","/api/v1/document-print/account-closure","pdf",closure.Select(x=>x.Name=="selectedAccountIds"?x with{Required=true}:x).ToArray(),"button6")]));
        return screens;
    }
    private static BackendOperationDescriptor Operation(string route,string control)=>new("document-pdf","طباعة المستند المحفوظ","POST",route,"pdf",[new("entryId","القيد المحفوظ","id",true)],control);
    private static BackendScreenDescriptor Screen(string key,string title,string form,string domain,IReadOnlyList<BackendOperationDescriptor> operations)=>new("document-print:"+key,title,domain,form,[],operations);
}
