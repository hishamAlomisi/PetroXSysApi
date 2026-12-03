using PetroX.Api.Infrastructure.Backend;

namespace PetroX.Api.Features.AccountingBackend;

public sealed record CurrencyTradeWrite(DateOnly Date,long AccountId,long SourceCurrencyId,long TargetCurrencyId,decimal SourceAmount,decimal Price,string Notes="",string CashCustomerName="",long DifferenceAccountId=0,string Version="",bool Confirm=false,bool ConfirmDuplicate=false,bool ConfirmCreditLimit=false,bool ConfirmDate=false);
public sealed record CurrencyTradeRecord(long Id,long EntryId,string Kind,DateOnly Date,long AccountId,long SourceCurrencyId,long TargetCurrencyId,decimal SourceAmount,decimal TargetAmount,decimal Price,string Notes,string CashCustomerName,string Version,JournalRecord Journal);
public sealed record CurrencyTradePreview(decimal TargetAmount,long DifferenceAccountId,decimal Difference,decimal BaseCurrencyBalance);
public sealed record CurrencyTradePage(string Kind,int Page,int PageSize,long Total,IReadOnlyList<CurrencyTradeRecord> Rows);

public static class AccountingTradeCatalog
{
    public static IReadOnlyList<BackendScreenDescriptor> DescribeScreens()=>new[]{("buy","شراء العملات","frmBuyCurrencies"),("sell","بيع العملات","frmSellCurrencies")}.Select(spec=>
    {
        var route="/api/v1/accounting/currency-trades/"+spec.Item1;
        BackendFieldDescriptor[] fields=[new("date","التاريخ","date",true),new("accountId","الحساب","id",true,Lookup:"accounts"),new("sourceCurrencyId","عملة المبلغ","id",true,Lookup:"currencies"),new("targetCurrencyId","عملة القيمة","id",true,Lookup:"currencies"),new("sourceAmount","المبلغ","decimal",true),new("price","السعر مقابل عملة القيمة","decimal",true),new("cashCustomerName","زبون النقد",MaximumLength:150),new("notes","البيان",MaximumLength:1500),new("differenceAccountId","حساب الفارق: 0 لاستخدام الربط الحالي","id",Lookup:"accounts"),new("confirmDate","تأكيد التاريخ","boolean"),new("confirmDuplicate","تأكيد التكرار المقصود","boolean"),new("confirmCreditLimit","تأكيد تجاوز السقف","boolean")];
        return new BackendScreenDescriptor("accounting:currency-trade:"+spec.Item1,spec.Item2,"accounting",spec.Item3,[],[
            new("list","عرض العمليات","GET",route,"list",[new("from","من تاريخ","date"),new("to","إلى تاريخ","date"),new("page","الصفحة","integer"),new("pageSize","حجم الصفحة","integer")]),
            new("get","تفاصيل العملية","GET",route+"/{id}","record",[new("id","رقم القيد","id",true)]),
            new("preview","حساب القيمة والفارق","POST",route+"/preview","preview",fields),
            new("create","إضافة","POST",route,"create",fields,"btnAdd"),
            new("edit","تعديل","PUT",route+"/{id}","edit",fields.Concat([new BackendFieldDescriptor("id","رقم القيد","id",true),new("version","نسخة العملية","text",true),new("confirm","تأكيد","boolean",true)]).ToArray(),"btnEdit",true,true),
            new("delete","حذف","DELETE",route+"/{id}","delete",[new("id","رقم القيد","id",true),new("version","نسخة العملية","text",true),new("confirm","تأكيد","boolean",true)],"btnDelete",true,true)
        ]);
    }).ToArray();
}
