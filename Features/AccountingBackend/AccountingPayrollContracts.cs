using PetroX.Api.Infrastructure.Backend;

namespace PetroX.Api.Features.AccountingBackend;

public sealed record PayrollWrite(DateOnly Date,long ExpenseAccountId,long CurrencyId,IReadOnlyList<long>? EmployeeIds,string Version="",bool Confirm=false,bool ConfirmDate=false,bool ConfirmCreditLimit=false);
public sealed record PayrollRow(long EmployeeId,long AccountId,string AccountName,string Job,decimal Salary,long ExistingEntryId);
public sealed record PayrollPreview(DateOnly Date,long ExpenseAccountId,long CurrencyId,decimal ExchangeRate,string Version,IReadOnlyList<PayrollRow> Rows,decimal Total,decimal PendingTotal,int PendingCount);
public sealed record PayrollPosted(DateOnly Date,IReadOnlyList<long> EntryIds,int PostedCount,int AlreadyPostedCount,decimal PostedTotal);

public static class AccountingPayrollCatalog
{
    public static IReadOnlyList<BackendOperationDescriptor> Operations()
    {
        BackendFieldDescriptor[] fields=[new("date","تاريخ ترحيل الرواتب والشهر","date",true),new("expenseAccountId","حساب المرتبات والأجور","id",true,Lookup:"accounts"),new("currencyId","عملة الرواتب","id",true,Lookup:"currencies"),new("employeeIds","الموظفون: معرفات السجلات في الدليل","ids",true,Lookup:"employees"),new("confirmDate","تأكيد تاريخ مختلف","boolean")];
        return [new("payroll.preview","فحص رواتب الشهر","POST","/api/v1/accounting/payroll/preview","preview",fields,"btn_check"),new("payroll.post","ترحيل رواتب الموظفين المحددين","POST","/api/v1/accounting/payroll","action",fields.Concat([new BackendFieldDescriptor("version","نسخة الفحص","text",true),new("confirm","تأكيد","boolean",true),new("confirmCreditLimit","تأكيد تجاوز السقف","boolean")]).ToArray(),"btn_sendSalaries",true,true)];
    }
}
