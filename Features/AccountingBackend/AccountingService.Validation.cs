using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;

namespace PetroX.Api.Features.AccountingBackend;

public sealed partial class AccountingService
{
    private static async Task PrepareAsync(AccountingEntity entity,long? id,Dictionary<string,object> values,AccountingRecord? previous,UserContext actor,SqlConnection connection,SqlTransaction transaction,CancellationToken ct)
    {
        if(entity.Key is "users" or "permission-groups" or "protected-account-exceptions") await DemandAdministratorAsync(actor,connection,transaction,ct);
        foreach(var field in entity.Fields.Where(x=>x.Type=="id"&&x.Lookup.Length>0))
        {
            var reference=Convert.ToInt64(values[field.Name]); if(reference==0&&!field.Required) continue;
            var target=AccountingCatalog.Get(field.Lookup);
            if(Convert.ToInt64(await ScalarAsync("SELECT COUNT(*) FROM dbo."+Q(target.Table)+" WITH (UPDLOCK,HOLDLOCK) WHERE ID=@id;",connection,transaction,ct,("@id",reference)))!=1) throw new ApiException(4000,"السجل المرتبط غير موجود.",field.Name);
        }
        if(entity.Key=="accounts")
        {
            await ExecuteAsync("DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'petrox_api.accounts.numbering',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000; IF @r<0 RAISERROR(N'Cannot lock account numbering.',16,1);",connection,transaction,ct);
            var father=Convert.ToString(values["FatherNumber"],CultureInfo.InvariantCulture)??"";
            if(!long.TryParse(father,NumberStyles.None,CultureInfo.InvariantCulture,out _)) throw new ApiException(4000,"رقم الحساب الأب غير صحيح.","FatherNumber");
            var parentType=Convert.ToString(await ScalarAsync("SELECT AccountType FROM dbo.tblAccounts WITH (UPDLOCK,HOLDLOCK) WHERE AccountNumber=@father;",connection,transaction,ct,("@father",father)));
            if(parentType is null||parentType.Length==0) throw new ApiException(4000,"الحساب الأب غير موجود.","FatherNumber");
            if(parentType=="فرعي") throw new ApiException(4000,"لا يمكن إضافة حساب تحت حساب فرعي.","FatherNumber");
            string number=Convert.ToString(values["AccountNumber"],CultureInfo.InvariantCulture)??"";
            if(number.Length==0)
            {
                number = await NextAccountNumberAsync(father, connection, transaction, ct);
                values["AccountNumber"] = number;
            }
            if(number.Length>50||!number.All(char.IsAsciiDigit)||father!="0"&&(!number.StartsWith(father,StringComparison.Ordinal)||number.Length<=father.Length)) throw new ApiException(4000,"يجب أن يبدأ رقم الحساب برقم الأب وأن يحتوي على أرقام فقط.","AccountNumber");
            if(new[]{"1","2","3","4","11","12","121","122","123","1233","22","23","31","41"}.Contains(father)&&Convert.ToString(values["AccountType"])!="رئيسي") throw new ApiException(4000,"هذا الأب يتطلب حساباً رئيسياً.","AccountType");
            if((number.StartsWith('3')||number.StartsWith('4'))!=(Convert.ToString(values["AccountReference"])=="حساب الأرباح والخسائر")) throw new ApiException(4000,"المصروفات والإيرادات تتبع حساب الأرباح والخسائر، وبقية الحسابات تتبع الميزانية العمومية.","AccountReference");
            if(previous is not null)
            {
                if(Convert.ToInt32(previous.Values["System"])==1) throw new ApiException(4032,"لا يمكن تغيير حساب نظام محمي.","id",403);
                var oldNumber=Convert.ToString(previous.Values["AccountNumber"])??"";
                bool structureChanged=oldNumber!=number||Convert.ToString(previous.Values["FatherNumber"])!=father||Convert.ToString(previous.Values["AccountType"])!=Convert.ToString(values["AccountType"]);
                if(structureChanged&&Convert.ToInt64(await ScalarAsync("SELECT COUNT(*) FROM dbo.tblAccounts WHERE FatherNumber=@number;",connection,transaction,ct,("@number",oldNumber)))>0) throw new ApiException(4094,"الحساب له فروع؛ لا يمكن تغيير هيكله قبل نقل الفروع.","FatherNumber",409);
                if(Convert.ToString(previous.Values["AccountType"])!=Convert.ToString(values["AccountType"])&&Convert.ToInt64(await ScalarAsync("SELECT COUNT(*) FROM dbo.tblEntriesDetails WHERE AccountID=@id;",connection,transaction,ct,("@id",id!.Value)))>0) throw new ApiException(4094,"الحساب له حركات؛ لا يمكن تحويله إلى حساب رئيسي.","AccountType",409);
                if(structureChanged&&Convert.ToInt64(await ScalarAsync("SELECT COUNT(*) FROM dbo.tbl_Accounts_permessions WHERE accountId=@id AND @number NOT LIKE fathernumber+'%';",connection,transaction,ct,("@id",id!.Value),("@number",number)))>0) throw new ApiException(4094,"الحساب مرتبط بإعدادات فرع؛ لا يمكن نقله خارج أب الربط.","FatherNumber",409);
            }
        }
        if(entity.Key=="currencies")
        {
            decimal rate=Convert.ToDecimal(values["ExchangePrice"]),minimum=Convert.ToDecimal(values["MinPrice"]),maximum=Convert.ToDecimal(values["MaxPrice"]);
            if(rate<=0||minimum<=0||maximum<minimum||rate<minimum||rate>maximum||Convert.ToDecimal(values["BuyPrice"])<=0||Convert.ToDecimal(values["SellPrice"])<=0) throw new ApiException(4000,"أسعار العملة يجب أن تكون موجبة وسعر التحويل ضمن الحدود.","ExchangePrice");
            if(id==1&&rate!=1m) throw new ApiException(4000,"سعر العملة الأساسية يجب أن يساوي واحداً.","ExchangePrice");
            if(id is <=5&&previous is not null&&Convert.ToString(previous.Values["CurrencyName"])!=Convert.ToString(values["CurrencyName"])) throw new ApiException(4032,"اسم العملة الأساسية محمي.","CurrencyName",403);
        }
        if(entity.Key=="account-groups")
        {
            if(previous is not null&&Convert.ToString(previous.Values["TheType"])=="نظام") throw new ApiException(4032,"مجموعة الحسابات النظامية محمية.","id",403);
            var forbidden=await PetroX.Api.Services.LookupService.LoadForbiddenAccountIdsAsync(connection,transaction,actor,"report",ct);
            foreach(var account in (Convert.ToString(values["AccountsList"])??"").Split(',',StringSplitOptions.RemoveEmptyEntries))
            {
                var accountId=long.Parse(account,CultureInfo.InvariantCulture);
                if(forbidden.Contains(accountId)) throw new ApiException(4030,"الاختيار يتضمن حساباً غير مسموح.","AccountsList",403);
                if(Convert.ToInt64(await ScalarAsync("SELECT COUNT(*) FROM dbo.tblAccounts WHERE ID=@id;",connection,transaction,ct,("@id",accountId)))!=1) throw new ApiException(4000,"تحتوي المجموعة على معرف حساب غير موجود.","AccountsList");
            }
            if((Convert.ToString(values["AccountsList"])??"").Length>0||previous is not null&&Convert.ToString(values["AccountsList"])!=string.Join(",",(long[])previous.Values["AccountsList"])) actor.Demand("frm_AddAccountsToGroups","btn_save");
        }
        if(entity.Key=="users"&&id==actor.UserId&&Convert.ToString(values["UserState"])!="ممكن") throw new ApiException(4094,"لا يمكن حجب المستخدم الحالي أثناء جلسته.","UserState",409);
        if(entity.Key=="users"&&id==3&&previous is not null&&(Convert.ToInt64(values["PermissionGroupId"])!=Convert.ToInt64(previous.Values["PermissionGroupId"])||Convert.ToString(values["UserState"])!="ممكن")) throw new ApiException(4032,"مستخدم النظام الأساسي محمي.","id",403);
        if(entity.Key=="document-funds")
        {
            if(Convert.ToInt64(await ScalarAsync("SELECT COUNT(*) FROM dbo.tblAccounts WHERE ID=@id AND AccountType=N'فرعي' AND AccountNumber LIKE '1211%';",connection,transaction,ct,("@id",values["AccountID"])))!=1) throw new ApiException(4000,"اختر حساب صندوق فرعياً صالحاً.","AccountID");
        }
        if(entity.Key=="employees")
        {
            var accountId=Convert.ToInt64(values["AccountID"]);
            var forbidden=await PetroX.Api.Services.LookupService.LoadForbiddenAccountIdsAsync(connection,transaction,actor,"report",ct);
            if(forbidden.Contains(accountId)||previous is not null&&forbidden.Contains(Convert.ToInt64(previous.Values["AccountID"]))) throw new ApiException(4030,"ليس لديك صلاحية حساب الموظف.","AccountID",403);
            if(Convert.ToInt64(await ScalarAsync("SELECT COUNT(*) FROM dbo.tblAccounts a JOIN dbo.tblAccounts p ON p.AccountNumber=a.FatherNumber WHERE a.ID=@id AND a.AccountType=N'فرعي' AND p.AccountName LIKE N'%جاري العمال والموظفين%';",connection,transaction,ct,("@id",accountId)))!=1) throw new ApiException(4000,"اختر حساباً فرعياً من جاري العمال والموظفين؛ يمكن إنشاء الحساب أولاً بواسطة دليل الحسابات.","AccountID");
            if(Convert.ToDecimal(values["Salary"])<=0) throw new ApiException(4000,"الراتب يجب أن يكون موجباً.","Salary");
        }
        if(entity.Key=="reconciliations")
        {
            var balance=Convert.ToDecimal(values["Balance"]);var state=Convert.ToString(values["State"]);
            if((state=="صفر")!=(balance==0)) throw new ApiException(4000,"حالة صفر تتطلب رصيداً صفرياً، وحالة له أو عليه تتطلب رصيداً موجباً.","Balance");
            var forbidden=await PetroX.Api.Services.LookupService.LoadForbiddenAccountIdsAsync(connection,transaction,actor,"report",ct);
            if(forbidden.Contains(Convert.ToInt64(values["AccountID"]))) throw new ApiException(4030,"ليس لديك صلاحية هذا الحساب.","AccountID",403);
        }
        foreach(string field in entity.UniqueFields)
            if(Convert.ToInt64(await ScalarAsync("SELECT COUNT(*) FROM dbo."+Q(entity.Table)+" WITH (UPDLOCK,HOLDLOCK) WHERE "+Q(field)+"=@value AND ID<>@id;",connection,transaction,ct,("@value",values[field]),("@id",id??0)))>0) throw new ApiException(4099,"توجد قيمة مطابقة مسجلة مسبقاً.",field,409);
        if(entity.Key is "account-ceilings" or "protected-account-exceptions" or "document-funds" or "account-info")
        {
            var unique=entity.Key switch {"account-ceilings"=>new[]{"AccountsGroupID","AccountID"},"protected-account-exceptions"=>["AuthUserid","pername","AccountsGroupID"],"document-funds"=>["DocumentType","TheUserID"],_=>["AccountID"]};
            var parameters=unique.Select(field=>("@"+field,values[field])).ToList();
            if(id.HasValue) parameters.Add(("@id",id.Value));
            var excludeCurrent=id.HasValue ? " AND ID<>@id" : "";
            if(Convert.ToInt64(await ScalarAsync("SELECT COUNT(*) FROM dbo."+Q(entity.Table)+" WITH (UPDLOCK,HOLDLOCK) WHERE "+string.Join(" AND ",unique.Select(field=>Q(field)+"=@"+field))+excludeCurrent+";",connection,transaction,ct,parameters.ToArray()))>0) throw new ApiException(4099,"الإعداد نفسه موجود مسبقاً.","values",409);
        }
    }

    public async Task<string> PreviewAccountNumberAsync(string parent, UserContext actor, CancellationToken ct)
    {
        actor.Demand("frm_accounts");
        await using var connection = await db.OpenAsync(ct);
        var denied = await PetroX.Api.Services.LookupService.LoadForbiddenAccountIdsAsync(connection, null, actor, "report", ct);
        await using var command = new SqlCommand("SELECT ID FROM dbo.tblAccounts WHERE AccountNumber=@parent AND AccountType=N'رئيسي'",connection);
        if (parent.Length == 0 || parent.Length >= 50 || !parent.All(char.IsAsciiDigit))
            throw new ApiException(4000,"رقم الحساب الأب غير صحيح.","FatherNumber");
        command.Parameters.Add("@parent",SqlDbType.VarChar,50).Value=parent;
        var id = await command.ExecuteScalarAsync(ct);
        if (id is null || denied.Contains(Convert.ToInt64(id))) throw new ApiException(4000,"اختر حساباً رئيسياً متاحاً.","FatherNumber");
        return await NextAccountNumberAsync(parent, connection, null, ct);
    }

    private static async Task<string> NextAccountNumberAsync(string parent, SqlConnection connection, SqlTransaction? transaction, CancellationToken ct)
    {
        // Consider all numbers with this prefix. A deeper branch can already own a candidate.
        var prefix = parent == "0" ? "" : parent;
        var used = new HashSet<string>(StringComparer.Ordinal);
        await using var command = new SqlCommand("SELECT AccountNumber FROM dbo.tblAccounts WHERE AccountNumber LIKE @prefix+'%'",connection,transaction);
        command.Parameters.Add("@prefix",SqlDbType.VarChar,50).Value=prefix;
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) used.Add(Convert.ToString(reader[0], CultureInfo.InvariantCulture) ?? "");
        for (long suffix=1;;suffix++)
        {
            var candidate = prefix + suffix.ToString(CultureInfo.InvariantCulture);
            if (!used.Contains(candidate)) return candidate;
        }
    }

    private static async Task SaveUserPermissionGroupAsync(long id,long group,SqlConnection connection,SqlTransaction transaction,CancellationToken ct) =>
        _=await ExecuteAsync("DELETE FROM dbo.tbl_PermissionsGroup_users WHERE UserID=@id; INSERT INTO dbo.tbl_PermissionsGroup_users(groupID,userID) VALUES(@group,@id);",connection,transaction,ct,("@id",id),("@group",group));
    private static async Task InitializeRolesAsync(long id,SqlConnection connection,SqlTransaction transaction,CancellationToken ct) =>
        _=await ExecuteAsync("INSERT INTO dbo.tblRols(PermissionID,GroupID,RolStatu) SELECT ID,@id,0 FROM dbo.tblPermissions WHERE NOT EXISTS(SELECT 1 FROM dbo.tblRols r WHERE r.PermissionID=tblPermissions.ID AND r.GroupID=@id);",connection,transaction,ct,("@id",id));

    private static async Task GuardDeleteAsync(AccountingEntity entity,AccountingRecord row,UserContext actor,SqlConnection connection,SqlTransaction transaction,CancellationToken ct)
    {
        if(entity.Key is "users" or "permission-groups" or "protected-account-exceptions") await DemandAdministratorAsync(actor,connection,transaction,ct);
        if(entity.Key=="reconciliations"&&(await PetroX.Api.Services.LookupService.LoadForbiddenAccountIdsAsync(connection,transaction,actor,"report",ct)).Contains(Convert.ToInt64(row.Values["AccountID"]))) throw new ApiException(4030,"ليس لديك صلاحية هذا الحساب.","id",403);
        if(entity.Key=="employees"&&(await PetroX.Api.Services.LookupService.LoadForbiddenAccountIdsAsync(connection,transaction,actor,"report",ct)).Contains(Convert.ToInt64(row.Values["AccountID"]))) throw new ApiException(4030,"ليس لديك صلاحية حساب الموظف.","id",403);
        if(entity.Key=="accounts"&&Convert.ToInt32(row.Values["System"])==1||entity.Key=="currencies"&&row.Id<=5||entity.Key is "branches" or "permission-groups"&&row.Id==1||entity.Key=="users"&&(row.Id==3||row.Id==actor.UserId)||entity.Key=="account-groups"&&Convert.ToString(row.Values["TheType"])=="نظام") throw new ApiException(4032,"لا يمكن حذف سجل نظام محمي أو المستخدم الحالي.","id",403);
        if(entity.Key=="accounts")
        {
            var number=Convert.ToString(row.Values["AccountNumber"])??"";
            if(Convert.ToInt64(await ScalarAsync("SELECT COUNT(*) FROM dbo.tblAccounts WITH (UPDLOCK,HOLDLOCK) WHERE FatherNumber=@number;",connection,transaction,ct,("@number",number)))>0) throw new ApiException(4094,"الحساب يحتوي على فروع.","id",409);
            if(Convert.ToInt64(await ScalarAsync("SELECT COUNT(*) FROM dbo.tblAccountsGroups WHERE ','+ISNULL(AccountsList,'')+',' LIKE '%,'+CONVERT(varchar(30),@id)+',%';",connection,transaction,ct,("@id",row.Id)))>0) throw new ApiException(4094,"الحساب مستخدم في مجموعة حسابات.","id",409);
        }
        var references=new List<(string Table,string Column)>();
        await using(var command=new SqlCommand("SELECT OBJECT_SCHEMA_NAME(f.parent_object_id)+'.'+OBJECT_NAME(f.parent_object_id),c.name FROM sys.foreign_key_columns f JOIN sys.columns c ON c.object_id=f.parent_object_id AND c.column_id=f.parent_column_id WHERE f.referenced_object_id=OBJECT_ID(@table);",connection,transaction))
        {
            command.Parameters.Add("@table",SqlDbType.NVarChar,150).Value="dbo."+entity.Table;
            await using var reader=await command.ExecuteReaderAsync(ct); while(await reader.ReadAsync(ct)) references.Add((reader.GetString(0),reader.GetString(1)));
        }
        // Legacy databases omit several foreign keys. Cover semantic references explicitly.
        if(entity.Key=="accounts") references.AddRange([("dbo.tblEntriesDetails","AccountID"),("dbo.tblEmployees","AccountID"),("dbo.tblAccountsInfo","AccountID"),("dbo.tblAccountsSlating","AccountID"),("dbo.tblAccountsRegions","AccountID"),("dbo.tblAccountsSettings","AccountID"),("dbo.tblDocumentsFunds","AccountID"),("dbo.tbl_Accounts_permessions","accountId")]);
        if(entity.Key=="currencies") references.AddRange([("dbo.tblEntriesDetails","CurrencyID"),("dbo.tblBuyCurrenciesCash","SourceCurrencyID"),("dbo.tblBuyCurrenciesCash","TargetCurrencyID"),("dbo.tblSellCurrenciesCash","SourceCurrencyID"),("dbo.tblSellCurrenciesCash","TargetCurrencyID")]);
        if(entity.Key=="branches") references.AddRange([("dbo.tblUsers","UserGroupID"),("dbo.tbl_users_accounts","usergroupID"),("dbo.tbl_Accounts_permessions","groupId")]);
        if(entity.Key=="account-groups") references.AddRange([("dbo.tbl_users_accounts","accountgroupID"),("dbo.tblProtectedAccountsExceptions","AccountsGroupID"),("dbo.tblAccountsSlating","AccountsGroupID")]);
        if(entity.Key=="permission-groups") references.Add(("dbo.tbl_PermissionsGroup_users","groupID"));
        if(entity.Key=="users") references.AddRange([("dbo.tblEntries","UserID"),("dbo.tblEntriesDetails","UserID"),("dbo.tblDocumentsFunds","TheUserID"),("dbo.tblProtectedAccountsExceptions","AuthUserid")]);
        foreach(var reference in references.Distinct())
        {
            if(reference.Table=="petrox_api.AccountProfiles"||entity.Key=="users"&&reference.Table=="dbo.tbl_PermissionsGroup_users"||entity.Key=="permission-groups"&&reference.Table=="dbo.tblRols") continue;
            var parts=reference.Table.Split('.');
            if(Convert.ToInt64(await ScalarAsync("IF OBJECT_ID(@table,N'U') IS NOT NULL SELECT COUNT(*) FROM "+Q(parts[0])+"."+Q(parts[1])+" WITH (UPDLOCK,HOLDLOCK) WHERE "+Q(reference.Column)+"=@id; ELSE SELECT 0;",connection,transaction,ct,("@table",reference.Table),("@id",row.Id)))>0) throw new ApiException(4094,"السجل مستخدم في عمليات أو إعدادات أخرى؛ لا يمكن حذفه.","id",409);
        }
    }
}
