using PetroX.Api.Infrastructure.Backend;

namespace PetroX.Api.Features.AccountingBackend;

public sealed record JournalLineWrite(long AccountId, long CurrencyId, decimal Amount, string Side, decimal ExchangeRate = 0, string Notes = "");
public sealed record JournalWriteRequest(DateOnly Date, string Notes, IReadOnlyList<JournalLineWrite>? Lines, string Version = "", bool Confirm = false, bool ConfirmDuplicate = false, bool ConfirmCreditLimit = false, bool ConfirmDate = false);
public sealed record JournalStateRequest(string Version, bool Confirm = false, bool ConfirmCreditLimit = false);
public sealed record JournalLine(long Id,long AccountId,string AccountName,long CurrencyId,string CurrencyName,decimal Amount,decimal McAmount,decimal ExchangeRate,string Side,string Notes);
public sealed record JournalRecord(long Id,string Kind,long Number,DateOnly Date,string Notes,bool Posted,long UserId,string Version,IReadOnlyList<JournalLine> Lines,decimal DebitTotal,decimal CreditTotal,decimal Balance);
public sealed record JournalSummary(long Id,long Number,DateOnly Date,string Notes,bool Posted,long UserId);
public sealed record JournalPage(string Kind,int Page,int PageSize,long Total,IReadOnlyList<JournalSummary> Rows);
public sealed record JournalDeleted(long Id,bool Deleted);
internal sealed record FinancialLine(long AccountId,long CurrencyId,decimal Amount,decimal McAmount,string Notes);

public static class AccountingJournalCatalog
{
    public static IReadOnlyList<BackendScreenDescriptor> DescribeScreens() => new[]{("mixed","قيد مزدوج","frmMixTies"),("opening","رصيد افتتاحي","frmFirstAmounts")}.Select(spec=>
    {
        var route="/api/v1/accounting/journals/"+spec.Item1;
        BackendFieldDescriptor[] body=[new("date","التاريخ","date",true),new("notes","البيان",MaximumLength:1500),new("lines","بنود القيد","array",true,Fields:[new("accountId","الحساب","id",true,Lookup:"accounts"),new("currencyId","العملة","id",true,Lookup:"currencies"),new("amount","المبلغ","decimal",true),new("side","الطرف","choice",true,Choices:[new("debit","مدين"),new("credit","دائن")]),new("exchangeRate","سعر التحويل: 0 لاستخدام السعر الحالي","decimal"),new("notes","البيان",MaximumLength:1500)]),new("confirmDate","تأكيد تاريخ مختلف","boolean"),new("confirmDuplicate","تأكيد عملية متشابهة","boolean"),new("confirmCreditLimit","تأكيد تجاوز السقف","boolean")];
        BackendFieldDescriptor[] state=[new("id","القيد","id",true),new("version","نسخة القيد","text",true),new("confirm","تأكيد","boolean",true),new("confirmCreditLimit","تأكيد تجاوز السقف","boolean")];
        return new BackendScreenDescriptor("accounting:journal:"+spec.Item1,spec.Item2,"accounting",spec.Item3,[],[
            new("list","عرض القيود","GET",route,"list",[new("from","من تاريخ","date"),new("to","إلى تاريخ","date"),new("posted","مرحل","boolean"),new("page","الصفحة","integer"),new("pageSize","حجم الصفحة","integer")]),
            new("get","تفاصيل القيد","GET",route+"/{id}","record",[new("id","القيد","id",true)]),
            new("create","إنشاء قيد غير مرحل","POST",route,"create",body,"buttonX1"),
            new("edit","تعديل البنود","PUT",route+"/{id}","edit",body.Concat([new BackendFieldDescriptor("id","القيد","id",true),new("version","نسخة القيد","text",true),new("confirm","تأكيد","boolean",true)]).ToArray(),"btnEdit",true,true),
            new("post","ترحيل","POST",route+"/{id}/post","action",state,"btnSend",true,true),
            new("unpost","إلغاء الترحيل","POST",route+"/{id}/unpost","action",state,"btnUnSend",true,true),
            new("delete","حذف القيد","DELETE",route+"/{id}","delete",state.Where(field=>field.Name!="confirmCreditLimit").ToArray(),"btnRemoveAll",true,true)
        ]);
    }).ToArray();
}
