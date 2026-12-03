using System.Text.Json;
using PetroX.Api.Infrastructure.Backend;

namespace PetroX.Api.Features.AccountingBackend;

public sealed record AccountingField(string Name, string Label, string Type, bool Required = false, int MaximumLength = 255, string Lookup = "", string[]? Options = null);
public sealed record AccountingEntity(string Key, string Label, string FormName, string Table, AccountingField[] Fields, string[] UniqueFields, string Family, string[]? ReadOnlyFields = null, bool ReadOnly = false, bool AllowCreate = true);
public sealed record AccountingRecord(long Id, string Version, IReadOnlyDictionary<string, object> Values);
public sealed record AccountingPage(string Entity, int Page, int PageSize, long Total, IReadOnlyList<AccountingRecord> Rows);
public sealed record AccountingWriteRequest(Dictionary<string, JsonElement>? Values, string Version = "", bool Confirm = false, bool ConfirmDuplicate = false);
public sealed record AccountingDeleteRequest(string Version = "", bool Confirm = false);
public sealed record AccountingMutationResult(string Entity, long Id, bool Deleted, AccountingRecord? Record);
public sealed record PermissionChange(long PermissionId, bool Allowed);
public sealed record PermissionWriteRequest(IReadOnlyList<PermissionChange>? Permissions, string Version = "", bool Confirm = false);
public sealed record BranchAccountAssignment(string FatherNumber, long AccountId);
public sealed record BranchAccountsWriteRequest(long AccountGroupId, IReadOnlyList<BranchAccountAssignment>? Assignments, string Version = "", bool Confirm = false, bool ConfirmDuplicate = false);
public sealed record AccountGroupMembershipWrite(IReadOnlyList<long>? AccountIds,string Version="",bool Confirm=false);
public sealed record PasswordChangeRequest(string CurrentPassword, string NewPassword, string ConfirmPassword, bool Confirm = false);
public sealed record PasswordResetRequest(string AdministratorPassword, string NewPassword, string ConfirmPassword, bool Confirm = false);
public sealed record PermissionRecord(long PermissionId, string Form, string Control, string FormLabel, string ControlLabel, bool Allowed);
public sealed record PermissionSnapshot(long GroupId, string Version, IReadOnlyList<PermissionRecord> Permissions);
public sealed record BranchAccountsSnapshot(long BranchId, long AccountGroupId, string Version, IReadOnlyList<BranchAccountAssignment> Assignments);
public sealed record PasswordMutationResult(long UserId, bool Changed);

public static class AccountingCatalog
{
    private static AccountingField Text(string name, string label, int length = 255, bool required = false) => new(name, label, "text", required, length);
    private static AccountingField Id(string name, string label, string lookup, bool required = true) => new(name, label, "id", required, 20, lookup);
    private static AccountingField Money(string name, string label) => new(name, label, "decimal", true, 50);
    public static readonly AccountingEntity[] Entities = [
        new("accounts", "دليل الحسابات", "frm_accounts", "tblAccounts", [new("FatherNumber","الحساب الأب","text",true,50,"account-parents"), Text("AccountName","اسم الحساب",150,true),Text("AccountNumber","رقم الحساب",50),new("AccountType","نوع الحساب","choice",true,50,"",["رئيسي","فرعي"]),new("AccountReference","الحساب الختامي","choice",true,30,"",["الميزانية العمومية","حساب الأرباح والخسائر"])], ["AccountNumber","AccountName"], "accounts"),
        new("currencies", "دليل العملات", "frm_currencies", "tblCurrencies", [Text("CurrencyName","اسم العملة",50,true),Money("ExchangePrice","سعر التحويل"),Money("BuyPrice","سعر الشراء"),Money("SellPrice","سعر البيع"),Money("MinPrice","أدنى سعر"),Money("MaxPrice","أعلى سعر"),Text("ArabicCode","الرمز العربي",10),Text("EnglishCode","الرمز الإنجليزي",10)], ["CurrencyName"], "currencies"),
        new("account-groups", "مجموعات الحسابات", "frm_AccountsGroups", "tblAccountsGroups", [Text("AccountsGroupName","اسم المجموعة",50,true),Text("Notes","الملاحظات"),new("AccountsList","الحسابات","ids",true,8000,"accounts")], ["AccountsGroupName"], "account-groups"),
        new("account-ceilings", "سقوف الحسابات", "frm_AccountsCeiling", "tblAccountsSlating", [Id("AccountsGroupID","مجموعة الحسابات","account-groups"),Id("AccountID","الحساب","accounts"),Money("Amount","المبلغ"),Text("Notes","الملاحظات")], [], "accounts"),
        new("permission-groups", "مجموعات المستخدمين والصلاحيات", "frm_UsersGroups", "tbl_PermissionsGroup", [Text("groupName","اسم المجموعة",500,true),Text("Notes","الملاحظات",500)], ["groupName"], "user-groups"),
        new("branches", "مجموعات الفروع", "frm_BranchesGroups", "tblUserGroup", [Text("UserGroupName","اسم الفرع",50,true),Text("Notes","الملاحظات")], ["UserGroupName"], "branches"),
        new("users", "المستخدمون", "frm_Users", "tblUsers", [Text("UserName","اسم المستخدم",50,true),Id("UserGroupID","الفرع","branches"),new("UserState","الحالة","choice",true,5,"",["ممكن","محجوب"]),Text("Notes","الملاحظات"),Id("PermissionGroupId","مجموعة الصلاحيات","permission-groups"),new("InitialPassword","كلمة المرور الأولية","password",false,512)], ["UserName"], "permissions"),
        new("document-funds", "صناديق المستندات", "frm_DocumentFound", "tblDocumentsFunds", [Text("DocumentType","نوع المستند",50,true),Id("AccountID","حساب الصندوق","accounts"),Id("TheUserID","المستخدم","users"),Text("Notes","الملاحظات",250)], [], "accounts"),
        new("protected-account-exceptions", "استثناء الحسابات المحمية", "frm_ProtectedAccountException", "tblProtectedAccountsExceptions", [Id("AuthUserid","المستخدم","users"),new("pername","العملية","choice",true,30,"",["AllProcess","cmb_from_account","cmb_to_account","ShowAccounts"]),Id("AccountsGroupID","مجموعة الحسابات","account-groups"),Text("Notes","الملاحظات")], [], "permissions"),
        new("reconciliations", "مطابقة الأرصدة", "frm_AccountsMatching", "tblConforming", [Id("AccountID","الحساب","accounts"),Money("Balance","الرصيد"),Id("CurrencyID","العملة","currencies"),new("State","حالة الرصيد","choice",true,20,"",["له","عليه","صفر"]),new("TheDate","التاريخ","date",true,30),Text("Notes","الملاحظات",1500)], [], "reports",AllowCreate:false),
        new("personal-info", "معلومات شخصية", "frm_PersonalInfo", "tblPersonalInformation", [Text("TheType","النوع",50,true),Text("TheName","الاسم",50,true),Text("Mobile","الجوال",50),Text("Phone","الهاتف",50),Text("Fax","الفاكس",50),Text("Address","العنوان",100),Text("Email","البريد الإلكتروني",100),Text("CardNumber","رقم الهوية",50),Text("CardType","نوع الهوية",50),Text("CardSource","مصدر الهوية",50),new("CardDate","تاريخ الهوية","date",false,30),Text("Nationality","الجنسية",50),Text("Identifier","المعرّف",50),Text("Notes","الملاحظات"),Text("Resident","الإقامة",100),Text("Country","الدولة",100)], [], "settings"),
        new("employees", "دليل الموظفين والرواتب", "frm_Emploies", "tblEmployees", [Id("AccountID","حساب الموظف","accounts"),Text("Jop","الوظيفة",50,true),Money("Salary","الراتب"),Text("Notes","الملاحظات",255)], ["AccountID"], "accounts"),
        new("operation-locks", "قفل العمليات", "frm_LockProsesses", "tblLockProsesses", [new("LockDate","تاريخ الإقفال","date",true,30),Text("Notes","الملاحظات")], [], "settings")
    ];
    public static AccountingEntity Get(string key) => Entities.SingleOrDefault(x => x.Key == key) ?? throw new Infrastructure.ApiException(4040,"هذه البيانات غير موجودة.","entity",404);
    public static IReadOnlyList<BackendScreenDescriptor> DescribeScreens() => Entities.Where(x=>!x.ReadOnly).Select(entity =>
    {
        var route="/api/v1/accounting/entities/"+entity.Key;
        BackendFieldDescriptor[] fields=entity.Fields.Select(field=>new BackendFieldDescriptor(field.Name,field.Label,field.Type,field.Required,Lookup:field.Lookup,MaximumLength:field.MaximumLength,Choices:field.Options?.Select(option=>new BackendChoice(option,option)).ToArray())).ToArray();
        var operations=new List<BackendOperationDescriptor> {
            new("list", "عرض وبحث", "GET",route,"list",[new("search","بحث"),new("page","الصفحة","integer"),new("pageSize","حجم الصفحة","integer")]),
            new("get","عرض السجل","GET",route+"/{id}","record",[new("id","المعرف","id",true)]),
            new("create","إضافة","POST",route,"create",[new("values","البيانات","object",true,Fields:fields)],"btn_add"),
            new("edit","تعديل","PUT",route+"/{id}","edit",[new("id","المعرف","id",true),new("values","البيانات","object",true,Fields:fields.Where(f=>f.Type!="password").ToArray()),new("version","نسخة السجل","text",true),new("confirm","تأكيد","boolean",true)],"btn_update",true,true),
            new("delete","حذف","DELETE",route+"/{id}","delete",[new("id","المعرف","id",true),new("version","نسخة السجل","text",true),new("confirm","تأكيد","boolean",true)],entity.Key=="operation-locks"?"button1":"btn_delete",true,true)
        };
        if(!entity.AllowCreate) operations.RemoveAll(op=>op.Kind=="create");
        if(entity.Key=="employees") operations.AddRange(AccountingPayrollCatalog.Operations());
        if(entity.Key=="users")operations.Add(new("reset-password","تعيين كلمة مرور جديدة للمستخدم","POST","/api/v1/accounting/users/{id}/password","action",[new("id","المستخدم","id",true),new("administratorPassword","كلمة مرور المدير الحالية","password",true,MaximumLength:128),new("newPassword","كلمة المرور الجديدة","password",true,MaximumLength:128),new("confirmPassword","إعادة كلمة المرور","password",true,MaximumLength:128),new("confirm","تأكيد","boolean",true)],"btn_DelPass",false,true));
        return new BackendScreenDescriptor("accounting:"+entity.Key,entity.Label,"accounting",entity.FormName,[],operations);
    }).Concat(SecurityScreens()).ToArray();
    private static BackendScreenDescriptor[] SecurityScreens() => [
        new("accounting:permissions","الصلاحيات","accounting","frm_permissions",[],[
            new("get","عرض صلاحيات المجموعة","GET","/api/v1/accounting/permission-groups/{id}/permissions","record",[new("id","مجموعة الصلاحيات","id",true,Lookup:"permission-groups")]),
            new("save","حفظ الصلاحيات","PUT","/api/v1/accounting/permission-groups/{id}/permissions","edit",[new("id","مجموعة الصلاحيات","id",true,Lookup:"permission-groups"),new("permissions","الصلاحيات","array",true,Fields:[new("permissionId","الصلاحية","id",true),new("allowed","مسموح","boolean",true)]),new("version","نسخة الصلاحيات","text",true),new("confirm","تأكيد","boolean",true)],"btn_lock",true,true)]),
        new("accounting:branch-accounts","حسابات الفروع","accounting","frm_BranshesAccounts",[],[
            new("get","عرض الربط","GET","/api/v1/accounting/branches/{id}/accounts","record",[new("id","الفرع","id",true,Lookup:"branches")]),
            new("create","إضافة حسابات الفرع","POST","/api/v1/accounting/branches/{id}/accounts","create",[new("id","الفرع","id",true,Lookup:"branches"),new("accountGroupId","مجموعة الحسابات","id",true,Lookup:"account-groups"),new("assignments","الحسابات","array",true,Fields:[new("fatherNumber","رقم الحساب الأب أو مفتاح دوره","text",true),new("accountId","الحساب","id",true,Lookup:"accounts")]),new("version","نسخة الربط","text",true),new("confirm","تأكيد","boolean",true),new("confirmDuplicate","تأكيد إضافة مستقلة","boolean")],"btn_add",true,true),
new("save","حفظ الربط","PUT","/api/v1/accounting/branches/{id}/accounts","edit",[new("id","الفرع","id",true,Lookup:"branches"),new("accountGroupId","مجموعة الحسابات","id",true,Lookup:"account-groups"),new("assignments","الحسابات","array",true,Fields:[new("fatherNumber","رقم الحساب الأب أو مفتاح دوره","text",true),new("accountId","الحساب","id",true,Lookup:"accounts")]),new("version","نسخة الربط","text",true),new("confirm","تأكيد","boolean",true)],"btn_update",true,true),
            new("delete","حذف الربط","DELETE","/api/v1/accounting/branches/{id}/accounts","delete",[new("id","الفرع","id",true,Lookup:"branches"),new("version","نسخة الربط","text",true),new("confirm","تأكيد","boolean",true)],"btn_delete",true,true)]),
        new("accounting:account-group-membership","إضافة الحسابات إلى مجموعة","accounting","frm_AddAccountsToGroups",[],[
            new("get","عرض الحسابات المحددة","GET","/api/v1/accounting/account-groups/{id}/accounts","record",[new("id","المجموعة","id",true,Lookup:"account-groups")]),
            new("save","حفظ حسابات المجموعة","PUT","/api/v1/accounting/account-groups/{id}/accounts","edit",[new("id","المجموعة","id",true,Lookup:"account-groups"),new("accountIds","الحسابات","ids",true,Lookup:"accounts"),new("version","نسخة المجموعة","text",true),new("confirm","تأكيد","boolean",true)],"btn_save",true,true)]),
        new("accounting:password","تغيير كلمة المرور","accounting","frm_ChangePassword",[],[
            new("change","تغيير كلمة المرور","POST","/api/v1/accounting/me/password","action",[new("currentPassword","كلمة المرور الحالية","password",true,MaximumLength:128),new("newPassword","كلمة مرور جديدة: أحرف إنجليزية ورموز، 8–128","password",true,MaximumLength:128),new("confirmPassword","إعادة كلمة المرور","password",true,MaximumLength:128),new("confirm","تأكيد","boolean",true)],"btn_accept",false,true)])
    ];
}
