using PetroX.Api.Infrastructure.Backend;

namespace PetroX.Api.Features.ReportsBackend;

public static class ReportsBackendScreens
{
    public static IReadOnlyList<BackendScreenDescriptor> DescribeScreens() => ReportsBackendCatalog.Definitions.Select(d=>
    {
        var fields=d.Filters.Select(name=>Field(name,d)).ToArray();
        List<BackendOperationDescriptor> operations=[new("query","عرض التقرير","POST",d.QueryRoute,"report",fields.Concat([new("page","الصفحة","integer",Minimum:1),new("pageSize","حجم الصفحة","integer",Minimum:1,Maximum:500)]).ToArray(),ReportsBackendCatalog.PermissionControl(d.Key))];
        if(d.PdfSupported)
        {
            operations.Add(new("pdf","طباعة الكل","POST",d.PdfRoute!,"pdf",fields,ReportsBackendCatalog.PermissionControl(d.Key,true)));
            operations.Add(new("pdf-selected","طباعة المحدد","POST",d.PdfRoute!,"pdf",fields.Concat([new("rowIndexes","أرقام الصفوف المحددة","array",true,Fields:[new("value","رقم الصف","integer",true,Minimum:0)])]).ToArray(),ReportsBackendCatalog.PermissionControl(d.Key,true,true)));
        }
        return new BackendScreenDescriptor("report-"+d.Key,d.Title,d.Domain,d.FormName,ReportsBackendCatalog.MenuControls(d.Key),operations);
    }).ToArray();

    private static BackendFieldDescriptor Field(string name,BackendReportDefinition d) => name switch
    {
        "dateMode" => Choice(name,"الفترة",[new("through","حتى يوم"),new("day","خلال يوم"),new("range","خلال الفترة"),new("month","خلال شهر"),new("year","خلال سنة")]),
        "date"=>new(name,"التاريخ","date"),"from"=>new(name,"من تاريخ","date"),"to"=>new(name,"إلى تاريخ","date"),
        "level"=>Choice(name,"المستوى",Enumerable.Range(0,d.Key=="profit-loss"?5:6).Select(i=>new BackendChoice(i.ToString(),i==0?"كافة المستويات":i==5?"الحسابات الفرعية":"المستوى "+i)).ToArray()),
        "year"=>new(name,"السنة","integer",Minimum:1753,Maximum:9999),
        "reportKind"=>Choice(name,"نوع التقرير",d.Variants.Select(v=>new BackendChoice(v.Value.ToString(),v.Title)).ToArray()),
        "accountId"=>Id(name,"الحساب","accounts"),"accountIds"=>new(name,"الحسابات المحددة","array",Fields:[Id("value","الحساب","accounts")]),
        "materialId"=>Id(name,"المادة","materials"),"tankId"=>Id(name,"الخزان","tanks"),"pumpId"=>Id(name,"المضخة","pumps"),
        "workerId"=>Id(name,"العامل","workers"),"timeId"=>Id(name,"الوردية","times"),"storageAccountId"=>Id(name,"حساب المخزن","accounts"),
        "supplierAccountId"=>Id(name,"حساب المورد","accounts"),"currencyId"=>Id(name,d.Key=="branch-accounts"?"العملة / عملة التحويل":"العملة","currencies"),
        "accountGroupId"=>Id(name,"مجموعة الحسابات","account-groups"),"permissionGroupId"=>Id(name,"الفرع","branches"),
        "side"=>Choice(name,"حالة الرصيد",[new("all","مدين ودائن"),new("debit","مدين"),new("credit","دائن")]),
        "documentType"=>new(name,"نوع المستند",MaximumLength:100),
        "userId"=>Id(name,"المستخدم","users"),"historyId"=>new(name,"رقم عملية السجل","integer",Minimum:1),"operationType"=>Choice(name,"نوع العملية",[new("","الكل"),new("حذف","حذف"),new("تعديل","تعديل")]),
        "hideZero"=>new(name,"إخفاء الحسابات الصفرية","boolean"),"groupTotals"=>new(name,"تجميع الإجماليات","boolean"),
        "groupByAccount"=>new(name,"تجميع حسب الحساب","boolean"),"groupByDocument"=>new(name,"تجميع حسب المستند","boolean"),"groupByDate"=>new(name,"تجميع حسب التاريخ","boolean"),
        "noPreviousAmount"=>new(name,"بدون رصيد سابق","boolean"),"includeUnassigned"=>new(name,"تضمين الحسابات التي لا تنتمي إلى فرع","boolean"),
        "mergeProfitLoss"=>new(name,"دمج الأرباح والخسائر ضمن أرصدة الفرع","boolean"),"hideIncomeExpense"=>new(name,"إخفاء المصروفات والإيرادات","boolean"),
        _=>new(name,name)
    };
    private static BackendFieldDescriptor Id(string name,string title,string lookup)=>new(name,title,"id",Lookup:lookup,Minimum:0);
    private static BackendFieldDescriptor Choice(string name,string title,BackendChoice[] choices)=>new(name,title,"choice",Choices:choices);
}
