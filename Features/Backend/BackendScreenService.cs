using PetroX.Api.Features.AccountingBackend;
using PetroX.Api.Features.ReportsBackend;
using PetroX.Api.Features.StationBackend;
using PetroX.Api.Features.SystemBackend;
using PetroX.Api.Features.DocumentPrinting;
using PetroX.Api.Features.ManagedDatabase;
using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;

namespace PetroX.Api.Features.Backend;

public static class BackendScreenService
{
    public static IReadOnlyList<BackendScreenDescriptor> Screens(UserContext actor)
    {
        var descriptors=AccountingCatalog.DescribeScreens()
            .Concat(AccountingJournalCatalog.DescribeScreens()).Concat(AccountingTradeCatalog.DescribeScreens())
            .Concat(AccountingFundCatalog.DescribeScreens()).Concat(AccountingClosureCatalog.DescribeScreens())
            .Concat(StationService.DescribeScreens(actor)).Concat(SystemCatalog.DescribeScreens()).Concat(ReportsBackendScreens.DescribeScreens()).Concat(LegacyScreens()).Concat(BackendLegacyCatalog.DescribeScreens()).Concat(DocumentPrintCatalog.DescribeScreens()).Concat(ManagedDatabaseCatalog.DescribeScreens());
        return descriptors.Where(d=>Can(actor,d.PermissionForm)).Select(d=>d with {Operations=d.Operations.Select(o=>o with{RequiresAdministrator=RequiresAdministrator(o)}).Where(o=>(!o.RequiresAdministrator||actor.PermissionGroupId==1)&&Can(actor,d.PermissionForm,o.PermissionControl)&&(o.AdditionalPermissionControls??[]).All(c=>Can(actor,d.PermissionForm,c))).ToArray()}).Where(d=>d.Operations.Count>0).ToArray();
    }
    private static bool RequiresAdministrator(BackendOperationDescriptor operation)
    {
        var path=operation.Route;
        if(path.StartsWith("/api/v1/system/database/",StringComparison.Ordinal)||path.StartsWith("/api/v1/system/dashboard-access/",StringComparison.Ordinal)||path=="/api/v1/system/diagnostics"||path.StartsWith("/api/v1/system/dashboard-items",StringComparison.Ordinal)&&!path.EndsWith("/visible",StringComparison.Ordinal))return true;
        if(path.EndsWith("/permissions",StringComparison.Ordinal)&&path.StartsWith("/api/v1/accounting/permission-groups/",StringComparison.Ordinal))return true;
        if(operation.Method=="GET")return false;
        return path.StartsWith("/api/v1/accounting/entities/users",StringComparison.Ordinal)||path.StartsWith("/api/v1/accounting/entities/permission-groups",StringComparison.Ordinal)||path.StartsWith("/api/v1/accounting/entities/protected-account-exceptions",StringComparison.Ordinal)||path.StartsWith("/api/v1/accounting/branches/",StringComparison.Ordinal)&&path.EndsWith("/accounts",StringComparison.Ordinal)||path.StartsWith("/api/v1/accounting/users/",StringComparison.Ordinal)&&path.EndsWith("/password",StringComparison.Ordinal)||path=="/api/v1/accounting/closures";
    }
    private static bool Can(UserContext actor,string form,string control="") {try{actor.Demand(form,control);return true;}catch(ApiException ex)when(ex.HttpStatus==403){return false;}}
    private static IReadOnlyList<BackendScreenDescriptor> LegacyScreens()
    {
        return new[]{("simple","القيود البسيطة","frmSimpleTies"),("payment","سند صرف عملاء","frmSpending"),("receipt","سند قبض عملاء","frmRecivingFound")}.Select(spec=>
        {
            var route="/api/v1/vouchers/"+spec.Item1;
            BackendFieldDescriptor[] fields=[new("date","التاريخ","date",true),new("amount","المبلغ","decimal",true),new("currencyId","العملة","id",true,Lookup:"currencies"),new("fromAccountId","من حساب","id",Lookup:"accounts"),new("toAccountId","إلى حساب","id",Lookup:"accounts"),new("accountId","الحساب","id",Lookup:"accounts"),new("fundAccountId","الصندوق","id",Lookup:"accounts"),new("notes","البيان"),new("handedBy","بواسطة"),new("confirmDifferentDate","تأكيد التاريخ","boolean"),new("confirmCreditLimit","تأكيد السقف","boolean"),new("confirmDuplicate","تأكيد التكرار","boolean")];
            return new BackendScreenDescriptor("voucher:"+spec.Item1,spec.Item2,"accounting",spec.Item3,[],[new("list","عرض","GET",route,"list",[new("from","من تاريخ","date"),new("to","إلى تاريخ","date")]),new("get","عرض السند","GET",route+"/{id}","record",[new("id","معرف القيد","id",true)]),new("create","إضافة","POST",route,"create",fields,"btnAdd"),new("edit","تعديل","PUT",route+"/{id}","edit",fields.Concat([new("id","معرف القيد","id",true),new("version","نسخة السجل","text",true)]).ToArray(),"btnEdit",true),new("delete","حذف","DELETE",route+"/{id}","delete",[new("id","معرف القيد","id",true),new("version","نسخة السجل","text",true),new("confirmed","تأكيد","boolean",true)],"btnDelete",true,true),new("print","طباعة السند","POST","/api/v1/print/vouchers/"+spec.Item1+"/{entryId}","pdf",[new("entryId","معرف القيد","id",true)],"buttonX1")]);
        }).ToArray();
    }
}
