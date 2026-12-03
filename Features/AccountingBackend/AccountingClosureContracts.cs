using PetroX.Api.Infrastructure.Backend;

namespace PetroX.Api.Features.AccountingBackend;

public sealed record AccountingClosureWrite(DateOnly AsOf,DateOnly PostingDate,IReadOnlyList<long>? AccountIds,long ClosingAccountId,string Notes="",bool LockPeriod=false,string Version="",bool Confirm=false,bool ConfirmDate=false,bool ConfirmDuplicate=false,bool ConfirmCreditLimit=false);
public sealed record AccountingClosureRow(long AccountId,string AccountName,long CurrencyId,decimal Amount,decimal McAmount);
public sealed record AccountingClosurePreview(DateOnly AsOf,DateOnly PostingDate,long ClosingAccountId,bool LockPeriod,string Version,IReadOnlyList<AccountingClosureRow> Rows,decimal BalancingAmount);
public sealed record AccountingClosureResult(long EntryId,long LockId,JournalRecord Journal);
public sealed record ExchangeRevaluationWrite(DateOnly AsOf,DateOnly PostingDate,IReadOnlyList<long>? AccountIds,long DifferenceAccountId,string Notes="",string Version="",bool Confirm=false,bool ConfirmDate=false,bool ConfirmDuplicate=false,bool ConfirmCreditLimit=false,long? BranchId=null);
public sealed record ExchangeRevaluationRow(long AccountId,string AccountName,long CurrencyId,decimal ForeignAmount,decimal HistoricalAmount,decimal CurrentAmount,decimal Difference);
public sealed record ExchangeRevaluationPreview(string Version,IReadOnlyList<ExchangeRevaluationRow> Rows,decimal BalancingAmount);

public static class AccountingClosureCatalog
{
    public static IReadOnlyList<BackendScreenDescriptor> DescribeScreens()
    {
        BackendFieldDescriptor[] closing=[new("asOf","تاريخ الأرصدة","date",true),new("postingDate","تاريخ القيد","date",true),new("accountIds","الحسابات المحددة مع فروعها","ids",true,Lookup:"accounts"),new("closingAccountId","حساب الإقفال","id",true,Lookup:"accounts"),new("lockPeriod","قفل العمليات حتى تاريخ الأرصدة","boolean"),new("notes","البيان",MaximumLength:1500),new("version","نسخة الأرصدة من المعاينة","text"),new("confirm","تأكيد","boolean"),new("confirmDate","تأكيد التاريخ","boolean"),new("confirmDuplicate","تأكيد عملية متشابهة","boolean"),new("confirmCreditLimit","تأكيد السقف","boolean")];
        BackendFieldDescriptor[] exchange=[new("asOf","تاريخ الأرصدة","date",true),new("postingDate","تاريخ القيد","date",true),new("accountIds","الحسابات المحددة مع فروعها","ids",true,Lookup:"accounts"),new("differenceAccountId","حساب فروق الصرف","id",true,Lookup:"accounts"),new("notes","البيان",MaximumLength:1500),new("version","نسخة الأرصدة والأسعار من المعاينة","text"),new("confirm","تأكيد","boolean"),new("confirmDate","تأكيد التاريخ","boolean"),new("confirmDuplicate","تأكيد عملية متشابهة","boolean"),new("confirmCreditLimit","تأكيد السقف","boolean")];
        return [
            new("accounting:account-closure","إقفال الحسابات","accounting","frm_ConstLocks",[],[
                new("preview","معاينة عكس أرصدة الحسابات","POST","/api/v1/accounting/closures/preview","preview",closing,"btn_showR"),
                new("create","ترحيل الإقفال وقفل الفترة","POST","/api/v1/accounting/closures","create",closing,"btn_lock",true,true)]),
            new("accounting:exchange-revaluation","فروق صرف العملات","accounting","frm_ExchangeDefrent",[],[
                new("preview","احتساب فروق الصرف","POST","/api/v1/accounting/exchange-revaluations/preview","preview",exchange,"btn_show"),
                new("create","ترحيل فروق الصرف","POST","/api/v1/accounting/exchange-revaluations","create",exchange,"btn_sendDef",true,true)])
        ];
    }
}
