using System.Data;
using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;

namespace PetroX.Api.Features.DocumentPrinting;

public sealed partial class BackendDocumentPrintService
{
    public async Task<DocumentPrintData> StationDataAsync(string kind,long entryId,UserContext actor,CancellationToken ct=default)
    {
        string F(decimal value) => value == 0 ? "" : actor.DisplayNumber(value);
        var definition=DocumentPrintCatalog.FindStation(kind);actor.Demand(definition.Form,definition.Control);BackendSql.PositiveId(entryId,"entryId");
        await using var c=await db.OpenAsync(ct);await using var t=(SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await BackendWriteRunner.LockAsync(c,t,"Station_System.TankDailySales.events",ct);
        var headers=await Rows(c,t,$"SELECT e.ID __entry,e.DocID __document,e.TheDate __date,e.Notes __notes,e.UserID __user,e.EnterTime __time,d.* FROM dbo.tblEntries e JOIN dbo.{definition.Table} d ON d.EntryID=e.ID WHERE e.ID=@id AND e.DocType=@type",ct,("@id",entryId),("@type",definition.DocumentType));
        if(headers.Count==0)throw new ApiException(4040,"المستند المحفوظ غير موجود.","entryId",404);
        if(headers.Count!=1)throw new ApiException(4090,"يوجد أكثر من مستند مرتبط بالقيد؛ تحقق من البيانات.","entryId",409);
        var header=headers[0];var documentId=I(header,"__document");
        var source=await Rows(c,t,$"SELECT * FROM dbo.{definition.RowsTable} WHERE {definition.RowsKey}=@id ORDER BY id",ct,("@id",definition.RowsKey is "BuyEntryID" or "st_EntryID"?documentId:entryId));
        var journal=await Rows(c,t,"SELECT ID,AccountID,Amount,CurrencyID,MCAmount,Notes FROM dbo.tblEntriesDetails WHERE ParentID=@id ORDER BY ID",ct,("@id",entryId));
        var accountIds=journal.Select(r=>I(r,"AccountID")).Concat(header.Where(x=>x.Key.EndsWith("AccountID",StringComparison.OrdinalIgnoreCase)).Select(x=>BackendSql.Id(x.Value))).Concat(kind=="special-purchases"?source.Select(r=>I(r,"accountID")):[]).Where(x=>x>0);
        await DemandAccounts(c,t,accountIds,actor,ct);
        var currency=await Name(c,t,"currencies",I(header,"currencyID"),ct);var supplier=await Name(c,t,"accounts",I(header,"moredAccountID"),ct);
        var payment=await Name(c,t,"accounts",I(header,kind=="special-purchases"?"invoicePushAccountID":"pushAccountID"),ct);
        var difference=kind is "purchases" or "supplies"?supplier:await Name(c,t,"accounts",I(header,"deffAccountID"),ct);
        var output=new List<IReadOnlyDictionary<string,string>>();
        if(kind=="special-purchases")
        {
            var chargesPayment=await Name(c,t,"accounts",I(header,"ajoorPushAccountID"),ct);
            var row=new Dictionary<string,string>
            {
                ["param0"]=supplier,["param1"]=currency,["param2"]=await Name(c,t,"materials",I(header,"materialID"),ct),["param3"]=F(N(header,"quantity")),["param4"]="لتر",
                ["param5"]=F(N(header,"salePrice")),["param6"]=F(N(header,"materialAmount")),["param7"]=N(header,"ajoorTotal")==0?"0":F(N(header,"ajoorTotal")),["param8"]=F(N(header,"buyPrice")),
                ["param9"]=F(N(header,"invoiceTotalAmount")),["param10"]=F(N(header,"payAmount")),["param11"]=F(N(header,"paidAmount")),["param12"]=S(header,"__notes"),
                ["param16"]=documentId.ToString(),["param17"]=Date(header,"__date"),["param18"]=N(header,"ajoorTotal")>0?"("+S(header,"ajoorPushType")+")":"",
                ["param19"]=N(header,"ajoorTotal")>0?"حساب دفع الاجور : "+chargesPayment:"",["param20"]=N(header,"payAmount")>0?"حساب دفع القيمة : "+payment:""
            };
            var charges=source.Where(x=>N(x,"amount")!=0).ToArray();
            if(charges.Length==0)output.Add(row);
            for(var i=0;i<charges.Length;i++)
            {
                var printed=i==0?row:new Dictionary<string,string>();printed["param13"]=await Name(c,t,"accounts",I(charges[i],"accountID"),ct);printed["param14"]=F(N(charges[i],"amount"));printed["param15"]=S(charges[i],"notes");output.Add(printed);
            }
        }
        else
        {
            foreach(var sourceRow in source)
            {
                var sale=kind=="quick-sales";var quantity=N(sourceRow,sale?"deff":"quantity");var amount=N(sourceRow,sale?"totalAmount":kind=="sales-returns"?"totalSaleAmount":"total");
                var row=new Dictionary<string,string>
                {
                    ["param0"]=currency,["param2"]=await Name(c,t,"materials",I(sourceRow,"materialID"),ct),["param5"]=F(quantity),["param6"]=F(N(sourceRow,kind=="sales-returns"?"salePrice":"price")),["param7"]=F(amount),
                    ["param8"]=sale?await Name(c,t,"workers",I(sourceRow,"workerID"),ct):I(sourceRow,"materialID").ToString(),["param10"]=actor.UserName,["param11"]=Time(header,"__time"),["param12"]=S(header,"__notes"),
                    ["param13"]=difference,["param14"]=payment,["param15"]=F(N(header,"paidAmount")),["param16"]=F(N(header,kind is "purchases" or "supplies"?"puyAmount":"payAmount")),
                    ["param18"]=F(N(header,"billTotal")),["param19"]=Date(header,"__date"),["param20"]=documentId.ToString()
                };
                if(sale){row["param1"]=await Name(c,t,"pumps",I(sourceRow,"pumpID"),ct);row["param3"]=F(N(sourceRow,"perRead"));row["param4"]=F(N(sourceRow,"currentRead"));row["param9"]=F(N(sourceRow,"currentRead")-N(sourceRow,"perRead"));row["param17"]=F(N(sourceRow,"amanat"));}
                else{row["param3"]=S(header,"trakNumber");row["param4"]=S(header,"driverName");row["param9"]=supplier;}
                output.Add(row);
            }
            if(kind!="sales-returns"&&source.Count>0)
            {
                var total=new Dictionary<string,string>{[kind=="quick-sales"?"param1":"param2"]="الاجمالي",["param5"]=F(source.Sum(x=>N(x,kind=="quick-sales"?"deff":"quantity"))),["param7"]=F(source.Sum(x=>N(x,kind=="quick-sales"?"totalAmount":"total")))};
                output.Add(total);
            }
        }
        var result=Data(definition.Template,definition.Title,new{header,source,journal},output,actor);await t.CommitAsync(ct);return result;
    }
}
