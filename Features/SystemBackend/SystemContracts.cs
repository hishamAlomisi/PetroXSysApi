using PetroX.Api.Infrastructure.Backend;

namespace PetroX.Api.Features.SystemBackend;

public sealed record SystemSnapshot(long Id, string Version, IReadOnlyDictionary<string, object> Values);
public sealed record SystemDelete(string Version, bool Confirm = false);
public sealed record BasicSettingsWrite(Dictionary<string, string>? Accounts, string Version, bool Confirm = false, int? DisplayDecimalPlaces = null);
public sealed record NotificationWrite(long AccountId, string GroupName, IReadOnlyList<string>? PhoneNumbers,
    IReadOnlyList<string>? DocumentTypes, bool AllDocuments, bool SmsEnabled, bool WhatsAppEnabled,
    bool SendDocumentImage, bool GroupOnly, bool SendBalance, string Version = "", bool Confirm = false, bool ConfirmDuplicate = false);
public sealed record DashboardItemWrite(string Title, string DisplayKind, string SourceKind, string BuiltinKey,
    bool IsDebit, string IconKey, string Description, int SortOrder, IReadOnlyList<long>? AccountIds,
    string Version = "", bool Confirm = false, bool ConfirmDuplicate = false);
public sealed record DashboardAccessWrite(bool ShowDashboard, IReadOnlyList<long>? EnabledItemIds, string Version, bool Confirm = false);
public sealed record BasicAccountRule(string Name, string Label, string Prefix, bool Parent, string DefaultNumber);

public static class SystemCatalog
{
    public static readonly BasicAccountRule[] BasicAccounts = [
        new("CashParentAccountNumber","الحساب الأب للصناديق","121",true,"1211"),
        new("BankParentAccountNumber","الحساب الأب للصرافين والبنوك","121",true,"1212"),
        new("WalletParentAccountNumber","الحساب الأب للمحافظ الإلكترونية","121",true,"1213"),
        new("SupplierParentAccountNumber","الحساب الأب للموردين","23",true,"232"),
        new("CustomerParentAccountNumber","الحساب الأب للعملاء","123",true,"1236"),
        new("SalesAccountNumber","حساب المبيعات","43",false,"431"),
        new("CostOfSalesAccountNumber","حساب تكلفة المبيعات","32",false,"328"),
        new("SalesReturnsAccountNumber","حساب مردود المبيعات","32",false,"326"),
        new("FuelPriceDifferenceAccountNumber","حساب فوارق أسعار المشتقات","32",false,"329"),
        new("SalesDiscountAccountNumber","حساب خصوم سعر البيع","3",false,""),
        new("SalesUnloadingDifferenceAccountNumber","حساب فوارق تفريغ البيع","3",false,""),
        new("PurchaseUnloadingDifferenceAccountNumber","حساب فوارق تفريغ الشراء","3",false,""),
        new("EvaporationDifferenceAccountNumber","حساب فوارق التبخر","3",false,""),
        new("SalesTransportIncomeAccountNumber","حساب أجور نقل البيع","4",false,""),
        new("MaterialShortageSurplusIncomeAccountNumber","حساب عجز ووفر المواد","42",false,"421"),
        new("CustomerPurchaseDifferenceAccountNumber","حساب فوارق شراء العملاء","3",false,""),
        new("CustomerSaleDifferenceAccountNumber","حساب فوارق بيع العملاء","3",false,""),
        new("CurrencyExchangeDifferenceAccountNumber","حساب فوارق تبديل العملات","3",false,""),
        new("PurchaseDifferenceAccountNumber","حساب فوارق المشتريات","3",false,"")];
    public static readonly string[] Documents = ["قيد بسيط","صرف عملاء","عمليات البيع اليومية","فاتورة مرتجع مبيعات","فاتورة مشتريات مشتقات","قيد مزدوج","رصيد افتتاحي"];
    public static readonly string[] DisplayKinds = ["Card","Donut","Tanks","Bars","Line","Table"];
    public static readonly string[] SourceKinds = ["Accounts","Tanks","Stock","Builtin"];
    public static readonly string[] Icons = ["sales","customers","suppliers","wallet","bank","stock","fuel","cost","income","expense","returns","chart"];
    private static BackendFieldDescriptor Choice(string name,string label,IEnumerable<string> choices) => new(name,label,"choice",true,Choices:choices.Select(x=>new BackendChoice(x,x)).ToArray());
    public static IReadOnlyList<BackendScreenDescriptor> DescribeScreens()
    {
        BackendFieldDescriptor[] notification = [new("accountId","الحساب","id",true,Lookup:"accounts"),new("groupName","مجموعة واتساب"),new("phoneNumbers","أرقام الهاتف","strings"),new("documentTypes","المستندات","choices",Choices:Documents.Select(x=>new BackendChoice(x,x)).ToArray()),new("allDocuments","كافة المستندات","boolean"),new("smsEnabled","رسائل SMS","boolean"),new("whatsAppEnabled","واتساب","boolean"),new("sendDocumentImage","إرسال صورة المستند","boolean"),new("groupOnly","المجموعة فقط","boolean"),new("sendBalance","إرسال الرصيد","boolean")];
        BackendFieldDescriptor[] dashboard = [new("title","عنوان العنصر","text",true,MaximumLength:150),Choice("displayKind","طريقة العرض",DisplayKinds),Choice("sourceKind","المصدر",SourceKinds),new("builtinKey","مفتاح المصدر الافتراضي"),new("isDebit","رصيد مدين","boolean"),Choice("iconKey","الأيقونة",Icons),new("description","الوصف"),new("sortOrder","الترتيب","integer",true),new("accountIds","الحسابات","ids",Lookup:"accounts")];
        return [
            new("basic-settings","التهيئة الأساسية للنظام","administration","frm_BasicSystemSettings",["basicSystemSettingsToolStripMenuItem"],[new("get","عرض","GET","/api/v1/system/basic-settings","record",[]),new("save","حفظ","PUT","/api/v1/system/basic-settings","edit",[new("accounts","الحسابات","object",true,Fields:BasicAccounts.Select(x=>new BackendFieldDescriptor(x.Name,x.Label,"text",Lookup:"account-numbers")).ToArray()),new("displayDecimalPlaces","عدد المنازل العشرية للعرض (0–9)","integer"),new("version","نسخة السجل","text",true),new("confirm","تأكيد","boolean",true)],"btnSave",true,true)]),
            Crud("account-notifications","إشعارات الحسابات","frm_AccountNotifications","accountNotificationsToolStripMenuItem",notification),
            Crud("dashboard-items","عناصر الإحصائية","frm_DashboardItems","dashboardItemsToolStripMenuItem",dashboard),
            new("dashboard-access","صلاحيات الإحصائية","administration","frm_DashboardPermissions",["dashboardPermissionsToolStripMenuItem"],[new("get","عرض صلاحيات المستخدم","GET","/api/v1/system/dashboard-access/{id}","record",[new("id","المستخدم","id",true,Lookup:"users")]),new("save","حفظ صلاحيات المستخدم","PUT","/api/v1/system/dashboard-access/{id}","edit",[new("id","المستخدم","id",true,Lookup:"users"),new("showDashboard","عرض الإحصائية","boolean"),new("enabledItemIds","العناصر المعروضة","ids",Lookup:"dashboard-items"),new("version","نسخة السجل","text",true),new("confirm","تأكيد","boolean",true)],"btnSave",true,true)]),
            new("system-diagnostics","تشخيص النظام","administration","frm_Sql",["sQLQUERYToolStripMenuItem"],[new("inspect","فحص سلامة البيانات","GET","/api/v1/system/diagnostics","report",[])])];
    }
    private static BackendScreenDescriptor Crud(string key,string title,string form,string menu,BackendFieldDescriptor[] fields) => new(key,title,"administration",form,[menu],[
        new("list","عرض","GET","/api/v1/system/"+key,"list",[]),
        new("get","عرض السجل","GET","/api/v1/system/"+key+"/{id}","record",[new("id","المعرف","id",true)]),
        new("create","إضافة","POST","/api/v1/system/"+key,"create",fields,key=="dashboard-items"?"btnSave":"btnSave"),
        new("edit","تعديل","PUT","/api/v1/system/"+key+"/{id}","edit",fields.Concat([new BackendFieldDescriptor("id","المعرف","id",true),new("version","نسخة السجل","text",true),new("confirm","تأكيد","boolean",true)]).ToArray(),key=="dashboard-items"?"btnModify":"btnEdit",true,true),
        new("delete","حذف","DELETE","/api/v1/system/"+key+"/{id}","delete",[new("id","المعرف","id",true),new("version","نسخة السجل","text",true),new("confirm","تأكيد","boolean",true)],"btnDelete",true,true)]);
}
