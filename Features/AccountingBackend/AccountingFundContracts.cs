using PetroX.Api.Infrastructure.Backend;

namespace PetroX.Api.Features.AccountingBackend;

public sealed record FundInventoryWrite(DateOnly Date,long FundAccountId,long CounterpartAccountId,long CurrencyId,decimal CountedAmount,string Notes="",string BalanceVersion="",string Version="",bool Confirm=false,bool ConfirmDate=false,bool ConfirmDuplicate=false,bool ConfirmCreditLimit=false);
public sealed record FundInventoryPreview(decimal SystemAmount,decimal CountedAmount,decimal Difference,string BalanceVersion);
public sealed record FundInventoryRecord(long Id,long EntryId,DateOnly Date,long FundAccountId,long CounterpartAccountId,long CurrencyId,decimal SystemAmount,decimal CountedAmount,decimal Difference,string Notes,string Version,JournalRecord Journal);
public sealed record FundInventoryPage(int Page,int PageSize,long Total,IReadOnlyList<FundInventoryRecord> Rows);

public static class AccountingFundCatalog
{
    public static IReadOnlyList<BackendScreenDescriptor> DescribeScreens()
    {
        const string route="/api/v1/accounting/fund-inventories";
        BackendFieldDescriptor[] fields=[new("date","تاريخ الجرد","date",true),new("fundAccountId","الصندوق","id",true,Lookup:"accounts"),new("counterpartAccountId","حساب الجرد","id",true,Lookup:"accounts"),new("currencyId","العملة","id",true,Lookup:"currencies"),new("countedAmount","الرصيد الفعلي بعد العد","decimal",true),new("notes","البيان",MaximumLength:1500),new("balanceVersion","نسخة الرصيد من معاينة الجرد","text"),new("confirmDate","تأكيد التاريخ","boolean"),new("confirmDuplicate","تأكيد عملية متشابهة","boolean"),new("confirmCreditLimit","تأكيد تجاوز السقف","boolean")];
        BackendFieldDescriptor[] state=[new("id","رقم القيد","id",true),new("version","نسخة الجرد","text",true),new("confirm","تأكيد","boolean",true),new("confirmCreditLimit","تأكيد تجاوز السقف","boolean")];
        return [new("accounting:fund-inventory","جرد الصندوق","accounting","frm_Document_inventory",[],[
            new("list","عرض الجرد","GET",route,"list",[new("from","من تاريخ","date"),new("to","إلى تاريخ","date"),new("page","الصفحة","integer"),new("pageSize","حجم الصفحة","integer")]),
            new("get","تفاصيل الجرد","GET",route+"/{id}","record",[new("id","رقم القيد","id",true)]),
            new("preview","احتساب رصيد النظام والفارق","POST",route+"/preview","preview",fields),
            new("create","حفظ جرد غير مرحل","POST",route,"create",fields,"btn_add"),
            new("edit","تعديل","PUT",route+"/{id}","edit",fields.Concat([new BackendFieldDescriptor("id","رقم القيد","id",true),new("version","نسخة الجرد","text",true),new("confirm","تأكيد","boolean",true)]).ToArray(),"btn_update",true,true),
            new("post","ترحيل الجرد","POST",route+"/{id}/post","action",state,"tbn_send",true,true),
            new("unpost","إلغاء الترحيل","POST",route+"/{id}/unpost","action",state,"btn_unSend",true,true),
            new("delete","حذف","DELETE",route+"/{id}","delete",state.Where(field=>field.Name!="confirmCreditLimit").ToArray(),"btn_delete",true,true)
        ])];
    }
}
