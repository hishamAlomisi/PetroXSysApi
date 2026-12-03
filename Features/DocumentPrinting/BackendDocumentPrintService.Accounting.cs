using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;
using PetroX.Api.Services;

namespace PetroX.Api.Features.DocumentPrinting;

public sealed partial class BackendDocumentPrintService
{
    public async Task<DocumentPrintData> JournalDataAsync(string kind,long entryId,UserContext actor,CancellationToken ct=default)
    {
        string F(decimal value) => value == 0 ? "" : actor.DisplayNumber(value);
        var (form,type)=kind switch{"mixed"=>("frmMixTies","قيد مزدوج"),"opening"=>("frmFirstAmounts","رصيد افتتاحي"),_=>throw new ApiException(4040,"نوع قيد الطباعة غير موجود.","kind",404)};
        actor.Demand(form,"btnPrint");BackendSql.PositiveId(entryId,"entryId");await using var c=await db.OpenAsync(ct);await using var t=(SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var header=await ReadEntry(c,t,entryId,type,ct);var lines=await Rows(c,t,"SELECT d.*,a.AccountName,c.CurrencyName FROM dbo.tblEntriesDetails d JOIN dbo.tblAccounts a ON a.ID=d.AccountID JOIN dbo.tblCurrencies c ON c.ID=d.CurrencyID WHERE d.ParentID=@id ORDER BY d.ID",ct,("@id",entryId));
        await DemandAccounts(c,t,lines.Select(x=>I(x,"AccountID")),actor,ct);var output=new List<IReadOnlyDictionary<string,string>>();
        foreach(var line in lines)
        {
            var debit=N(line,"Amount")<0;output.Add(new Dictionary<string,string>
            {
                ["number"]=S(header,"DocNumber"),[debit?"amount":"mcamount"]=F(Math.Abs(N(line,"Amount"))),[debit?"currency":"currency2"]=S(line,"CurrencyName"),
                [debit?"accountname":"accountname2"]=S(line,"AccountName"),["username"]=actor.UserName,["date"]=Date(header,"TheDate"),["prints"]="قيد "+(N(header,"Debited")==1?"مرحل":"غير مرحل"),["notes"]=S(line,"Notes")
            });
        }
        var result=Data("mixed-journal",type,new{header,lines},output,actor);await t.CommitAsync(ct);return result;
    }
    public async Task<DocumentPrintData> TradeDataAsync(string kind,long entryId,UserContext actor,CancellationToken ct=default)
    {
        string F(decimal value) => value == 0 ? "" : actor.DisplayNumber(value);
        var (form,type,table)=kind switch{"buy"=>("frmBuyCurrencies","شراء العملات","tblBuyCurrencies"),"sell"=>("frmSellCurrencies","بيع العملات","tblSellCurrencies"),_=>throw new ApiException(4040,"نوع عملية العملات غير موجود.","kind",404)};
        actor.Demand(form,"buttonX1");BackendSql.PositiveId(entryId,"entryId");await using var c=await db.OpenAsync(ct);await using var t=(SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var header=await ReadEntry(c,t,entryId,type,ct);var documents=await Rows(c,t,$"SELECT * FROM dbo.{table} WHERE EntryID=@id ORDER BY ID",ct,("@id",entryId));
        if(documents.Count!=1)throw new ApiException(4040,"تفاصيل مستند العملات غير موجودة أو مكررة.","entryId",404);var doc=documents[0];
        var journal=await Rows(c,t,"SELECT ID,AccountID,Amount,CurrencyID,MCAmount,Notes FROM dbo.tblEntriesDetails WHERE ParentID=@id ORDER BY ID",ct,("@id",entryId));await DemandAccounts(c,t,journal.Select(x=>I(x,"AccountID")).Append(I(doc,"accountnumber")),actor,ct);
        var sourceCurrency=await Name(c,t,"currencies",I(doc,"SourceCurrencyID"),ct);var targetCurrency=await Name(c,t,"currencies",I(doc,"TargetCurrencyID"),ct);var amount=Math.Abs(N(doc,"SourceAmount"));
        var row=new Dictionary<string,string>
        {
            ["number"]=S(doc,"ID"),["amount"]=F(amount),["currency"]=sourceCurrency,["accountname"]=await Name(c,t,"accounts",I(doc,"accountnumber"),ct),["accountname2"]=S(doc,"CashCustomerName"),
            ["notes"]=type+": "+F(amount)+" "+sourceCurrency+"، القيمة "+F(Math.Abs(N(doc,"TargetAmount")))+" "+targetCurrency+"، السعر "+actor.DisplayNumber(N(doc,"Price"))+". "+S(doc,"Notes"),
            ["date"]=Date(header,"TheDate"),["username"]=await Name(c,t,"users",I(header,"UserID"),ct),["stringAmount"]=MoneyWords(amount,sourceCurrency),["mcamount"]=F(Math.Abs(N(doc,"TargetAmount"))),["currency2"]=targetCurrency,["price"]=actor.DisplayNumber(N(doc,"Price"))
        };
        var result=Data("simple-trade",type,new{header,doc,journal},[row],actor);await t.CommitAsync(ct);return result;
    }
    public async Task<DocumentPrintData> AccountDirectoryDataAsync(AccountDirectoryPrintFilter filter,UserContext actor,CancellationToken ct=default)
    {
        var selected=filter.AccountIds?.ToArray()??[];if(selected.Length>10000||selected.Any(id=>id<=0)||selected.Distinct().Count()!=selected.Length)throw new ApiException(4000,"أرقام الحسابات المحددة غير صحيحة أو مكررة.","accountIds");
        var search=filter.Search?.Trim()??"";if(search.Length>150)throw new ApiException(4000,"نص البحث طويل.","search");actor.Demand("frm_accounts",selected.Length==0?"button3":"button4");
        await using var c=await db.OpenAsync(ct);await using var t=(SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var source=await Rows(c,t,"SELECT a.ID,p.AccountName parentName,a.AccountName,a.AccountNumber,a.AccountType,a.AccountReference,u.UserName,a.EnterTime FROM dbo.tblAccounts a LEFT JOIN dbo.tblAccounts p ON p.AccountNumber=a.FatherNumber LEFT JOIN dbo.tblUsers u ON u.ID=a.UserID WHERE a.FatherNumber IS NOT NULL ORDER BY a.FatherNumber,a.ID",ct);
        var denied=await LookupService.LoadForbiddenAccountIdsAsync(c,t,actor,"report",ct);if(selected.Any(denied.Contains))throw new ApiException(4030,"ليس لديك صلاحية أحد الحسابات المحددة.","accountIds",403);
        if(selected.Any(id=>!source.Any(r=>I(r,"ID")==id)))throw new ApiException(4040,"أحد الحسابات المحددة لم يعد موجوداً.","accountIds",404);
        var visible=source.Where(r=>!denied.Contains(I(r,"ID"))&&(selected.Length==0||selected.Contains(I(r,"ID")))&&(search.Length==0||r.Values.Any(v=>BackendSql.Text(v).Contains(search,StringComparison.OrdinalIgnoreCase)))).ToArray();
        var output=visible.Select(r=>(IReadOnlyDictionary<string,string>)new Dictionary<string,string>
        {
            ["number"]=S(r,"ID"),["amount"]=S(r,"parentName"),["currency"]=S(r,"AccountName"),["accountname"]=S(r,"AccountNumber"),["accountname2"]=S(r,"AccountType"),["date"]=S(r,"AccountReference"),["notes"]=S(r,"UserName"),
            ["username"]=actor.UserName,["time"]=Time(r,"EnterTime"),["type"]="كشف تفاصيل الحسابات",["ExchangeNameA"]=config["Printing:ArabicName"]??"بترو إكس",["ExchangeNameE"]=config["Printing:EnglishName"]??"PetroX",
            ["AddressA"]=config["Printing:ArabicAddress"]??"",["AddressE"]=config["Printing:EnglishAddress"]??"",["Tell"]=config["Printing:Telephone"]??""
        }).ToArray();
        var result=Data(filter.IncludeHeader?"account-directory":"account-directory-plain","كشف تفاصيل الحسابات",visible,output,actor);await t.CommitAsync(ct);return result;
    }
    private static async Task<IReadOnlyDictionary<string,object>> ReadEntry(SqlConnection c,SqlTransaction t,long entryId,string type,CancellationToken ct)
    {
        var entries=await Rows(c,t,"SELECT * FROM dbo.tblEntries WHERE ID=@id AND DocType=@type",ct,("@id",entryId),("@type",type));
        if(entries.Count!=1)throw new ApiException(4040,"القيد المحفوظ غير موجود.","entryId",404);return entries[0];
    }
}
