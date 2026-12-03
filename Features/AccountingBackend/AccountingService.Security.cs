using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;
using PetroX.Api.Services;

namespace PetroX.Api.Features.AccountingBackend;

public sealed partial class AccountingService
{
    private static string SnapshotVersion(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value,JsonOptions)));
    private static void ValidatePassword(string password,string field)
    {
        if(password is null||password.Length is <8 or >128||password=="0"||password.Any(c=>c<32||c>126))
            throw new ApiException(4000,"كلمة المرور تتطلب 8 إلى 128 حرفاً إنجليزياً أو رقماً أو رمزاً؛ الترميز القديم لا يدعم الأحرف العربية.",field);
    }
    private static async Task DemandAdministratorAsync(UserContext actor,SqlConnection connection,SqlTransaction? transaction,CancellationToken ct)
    {
        if(Convert.ToInt64(await ScalarAsync("SELECT COUNT_BIG(*) FROM dbo.tbl_PermissionsGroup_users WHERE userID=@user AND groupID=1;",connection,transaction,ct,("@user",actor.UserId)))==0)
            throw new ApiException(4030,"هذه العملية تتطلب عضوية مجموعة مدراء النظام.",null,403);
    }
    public async Task<PermissionSnapshot> GetPermissionsAsync(long id,UserContext actor,CancellationToken ct=default)
    {
        actor.Demand("frm_permissions"); await using var connection=await db.OpenAsync(ct);
        await DemandAdministratorAsync(actor,connection,null,ct); return await PermissionSnapshotAsync(id,connection,null,ct);
    }
    private static async Task<PermissionSnapshot> PermissionSnapshotAsync(long id,SqlConnection connection,SqlTransaction? transaction,CancellationToken ct)
    {
        if(id<=0||Convert.ToInt64(await ScalarAsync("SELECT COUNT(*) FROM dbo.tbl_PermissionsGroup WHERE ID=@id;",connection,transaction,ct,("@id",id)))!=1) throw new ApiException(4040,"مجموعة الصلاحيات غير موجودة.","id",404);
        var rows=new List<PermissionRecord>();
        await using var command=new SqlCommand("SELECT p.ID,ISNULL(p.ObjectName,'') ObjectName,ISNULL(p.TheValues,'') TheValues,ISNULL(p.objectArabic,'') objectArabic,ISNULL(p.valueArabic,'') valueArabic,COALESCE(MIN(r.RolStatu),0) Allowed FROM dbo.tblPermissions p LEFT JOIN dbo.tblRols r ON r.PermissionID=p.ID AND r.GroupID=@id GROUP BY p.ID,p.ObjectName,p.TheValues,p.objectArabic,p.valueArabic ORDER BY p.ID;",connection,transaction);
        command.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
        await using var reader=await command.ExecuteReaderAsync(ct); while(await reader.ReadAsync(ct)) rows.Add(new(Convert.ToInt64(reader[0]),Convert.ToString(reader[1])??"",Convert.ToString(reader[2])??"",Convert.ToString(reader[3])??"",Convert.ToString(reader[4])??"",Convert.ToInt64(reader[5])==1));
        return new(id,SnapshotVersion(new{id,rows}),rows);
    }
    public Task<PermissionSnapshot> SavePermissionsAsync(long id,PermissionWriteRequest request,UserContext actor,string requestKey,CancellationToken ct=default)
    {
        actor.Demand("frm_permissions","btn_lock");
        if(!request.Confirm) throw new ApiException(4090,"يجب تأكيد تحديث الصلاحيات.","confirm",409);
        if(request.Permissions is null||request.Permissions.Count==0||request.Permissions.Count>5000||request.Permissions.Any(p=>p is null||p.PermissionId<=0)||request.Permissions.Select(p=>p.PermissionId).Distinct().Count()!=request.Permissions.Count) throw new ApiException(4000,"أرسل قائمة صلاحيات صحيحة دون تكرار.","permissions");
        return writes.ExecuteAsync(actor,"accounting:permissions:"+id,requestKey,request,async(connection,transaction,token)=>
        {
            await DemandAdministratorAsync(actor,connection,transaction,token);
            if(id==1) throw new ApiException(4032,"صلاحيات مجموعة مدراء النظام محمية.","id",403);
            await BackendWriteRunner.LockAsync(connection,transaction,"petrox_api.permissions:"+id,token);
            var current=await PermissionSnapshotAsync(id,connection,transaction,token);
            if(current.Version!=request.Version) throw new ApiException(4093,"تغيرت الصلاحيات؛ حدّثها أولاً.","version",409);
            var known=current.Permissions.Select(p=>p.PermissionId).ToHashSet();
            if(request.Permissions.Any(p=>!known.Contains(p.PermissionId))) throw new ApiException(4000,"صلاحية غير موجودة.","permissions");
            foreach(var change in request.Permissions)
                await ExecuteAsync("DELETE FROM dbo.tblRols WHERE GroupID=@group AND PermissionID=@permission; INSERT dbo.tblRols(PermissionID,GroupID,RolStatu) VALUES(@permission,@group,@allowed);",connection,transaction,token,("@group",id),("@permission",change.PermissionId),("@allowed",change.Allowed?1:0));
            return await PermissionSnapshotAsync(id,connection,transaction,token);
        },["permissions"],ct);
    }
    public async Task<BranchAccountsSnapshot> GetBranchAccountsAsync(long id,UserContext actor,CancellationToken ct=default)
    {
        actor.Demand("frm_BranshesAccounts"); await using var connection=await db.OpenAsync(ct); return await BranchSnapshotAsync(id,connection,null,ct);
    }
    private static async Task<BranchAccountsSnapshot> BranchSnapshotAsync(long id,SqlConnection connection,SqlTransaction? transaction,CancellationToken ct)
    {
        if(id<=0||Convert.ToInt64(await ScalarAsync("SELECT COUNT(*) FROM dbo.tblUserGroup WHERE ID=@id;",connection,transaction,ct,("@id",id)))!=1) throw new ApiException(4040,"الفرع غير موجود.","id",404);
        var mappings=new List<BranchAccountAssignment>();
        await using(var command=new SqlCommand("SELECT ISNULL(fathernumber,''),COALESCE(accountId,0) FROM dbo.tbl_Accounts_permessions WHERE groupId=@id ORDER BY fathernumber,id;",connection,transaction))
        {
            command.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
            await using var reader=await command.ExecuteReaderAsync(ct); while(await reader.ReadAsync(ct)) mappings.Add(new(Convert.ToString(reader[0])??"",Convert.ToInt64(reader[1])));
        }
        var group=Convert.ToInt64(await ScalarAsync("SELECT COALESCE(MIN(accountgroupID),0) FROM dbo.tbl_users_accounts WHERE usergroupID=@id;",connection,transaction,ct,("@id",id)));
        return new(id,group,SnapshotVersion(new{id,group,mappings}),mappings);
    }
    public Task<BranchAccountsSnapshot> SaveBranchAccountsAsync(long id,BranchAccountsWriteRequest request,UserContext actor,string requestKey,CancellationToken ct=default)
        =>WriteBranchAccountsAsync(id,request,actor,requestKey,false,ct);
    public Task<BranchAccountsSnapshot> CreateBranchAccountsAsync(long id,BranchAccountsWriteRequest request,UserContext actor,string requestKey,CancellationToken ct=default)
        =>WriteBranchAccountsAsync(id,request,actor,requestKey,true,ct);
    private Task<BranchAccountsSnapshot> WriteBranchAccountsAsync(long id,BranchAccountsWriteRequest request,UserContext actor,string requestKey,bool create,CancellationToken ct)
    {
        actor.Demand("frm_BranshesAccounts",create?"btn_add":"btn_update");
        if(!request.Confirm) throw new ApiException(4090,"يجب تأكيد تحديث حسابات الفرع.","confirm",409);
        if(request.AccountGroupId<=0||request.Assignments is null||request.Assignments.Count is <1 or >30||request.Assignments.Any(a=>a is null||a.AccountId<=0||a.FatherNumber is null||a.FatherNumber.Length is <1 or >50||!a.FatherNumber.All(char.IsAsciiDigit))||request.Assignments.Select(a=>a.FatherNumber).Distinct().Count()!=request.Assignments.Count) throw new ApiException(4000,"أرسل مجموعة الحسابات وربطاً صحيحاً للحسابات دون تكرار الآباء.","assignments");
        return writes.ExecuteAsync(actor,create?"accounting:branch-accounts:create:"+id:"accounting:branch-accounts:"+id,requestKey,request,async(connection,transaction,token)=>
        {
            await DemandAdministratorAsync(actor,connection,transaction,token);
            await BackendWriteRunner.LockAsync(connection,transaction,"petrox_api.branch-accounts",token);
            var current=await BranchSnapshotAsync(id,connection,transaction,token);
            if(current.Version!=request.Version) throw new ApiException(4093,"تغير الربط؛ حدّث البيانات أولاً.","version",409);
            if(create&&(current.AccountGroupId>0||current.Assignments.Count>0))throw new ApiException(4099,"حسابات هذا الفرع مضافة مسبقاً؛ استخدم التعديل.","id",409);
            if(Convert.ToInt64(await ScalarAsync("SELECT COUNT(*) FROM dbo.tblAccountsGroups WHERE ID=@id;",connection,transaction,token,("@id",request.AccountGroupId)))!=1) throw new ApiException(4000,"مجموعة الحسابات غير موجودة.","accountGroupId");
            if(Convert.ToInt64(await ScalarAsync("SELECT COUNT(*) FROM dbo.tbl_users_accounts WITH(UPDLOCK,HOLDLOCK) WHERE accountgroupID=@group AND usergroupID<>@branch;",connection,transaction,token,("@group",request.AccountGroupId),("@branch",id)))>0) throw new ApiException(4099,"مجموعة الحسابات مرتبطة بفرع آخر.","accountGroupId",409);
            foreach(var assignment in request.Assignments)
            {
                // Legacy 4121..4127 values identify financial roles; their canonical
                // account numbers can differ after renumbering (90 is 412006).
                bool financialRole=new[]{"4121","4122","4123","4124","4125","4126","4127"}.Contains(assignment.FatherNumber);
                if(Convert.ToInt64(await ScalarAsync("SELECT COUNT(*) FROM dbo.tblAccounts WHERE ID=@id AND AccountType=N'فرعي' AND ((@role=1 AND AccountReference=N'حساب الأرباح والخسائر') OR (@role=0 AND AccountNumber LIKE @parent+'%' AND AccountNumber<>@parent));",connection,transaction,token,("@id",assignment.AccountId),("@parent",assignment.FatherNumber),("@role",financialRole?1:0)))!=1) throw new ApiException(4000,"الحساب لا يطابق نوع دور الربط أو الحساب الأب المطلوب.","assignments");
            }
            await ExecuteAsync("DELETE FROM dbo.tbl_users_accounts WHERE usergroupID=@branch; INSERT dbo.tbl_users_accounts(usergroupID,accountgroupID) VALUES(@branch,@group); DELETE dbo.tbl_Accounts_permessions WHERE groupId=@branch;",connection,transaction,token,("@branch",id),("@group",request.AccountGroupId));
            foreach(var assignment in request.Assignments) await ExecuteAsync("INSERT dbo.tbl_Accounts_permessions(groupId,accountId,fathernumber) VALUES(@branch,@account,@father);",connection,transaction,token,("@branch",id),("@account",assignment.AccountId),("@father",assignment.FatherNumber));
            return await BranchSnapshotAsync(id,connection,transaction,token);
        },["accounts","branches","permissions"],ct);
    }
    public Task<BranchAccountsSnapshot> DeleteBranchAccountsAsync(long id,AccountingDeleteRequest request,UserContext actor,string requestKey,CancellationToken ct=default)
    {
        actor.Demand("frm_BranshesAccounts","btn_delete");if(!request.Confirm) throw new ApiException(4090,"يجب تأكيد حذف الربط.","confirm",409);
        return writes.ExecuteAsync(actor,"accounting:branch-accounts:delete:"+id,requestKey,request,async(connection,transaction,token)=>
        {
            await DemandAdministratorAsync(actor,connection,transaction,token);await BackendWriteRunner.LockAsync(connection,transaction,"petrox_api.branch-accounts",token);var current=await BranchSnapshotAsync(id,connection,transaction,token);BackendSql.DemandVersion(request.Version,current.Version);
            await ExecuteAsync("DELETE dbo.tbl_Accounts_permessions WHERE groupId=@id;DELETE dbo.tbl_users_accounts WHERE usergroupID=@id;",connection,transaction,token,("@id",id));return await BranchSnapshotAsync(id,connection,transaction,token);
        },["accounts","branches","permissions"],ct);
    }
    public async Task<AccountingRecord> GetAccountMembershipAsync(long id,UserContext actor,CancellationToken ct=default)
    {
        actor.Demand("frm_AddAccountsToGroups");await using var connection=await db.OpenAsync(ct);return await GetRecordAsync(AccountingCatalog.Get("account-groups"),id,connection,null,ct);
    }
    public Task<AccountingRecord> SaveAccountMembershipAsync(long id,AccountGroupMembershipWrite request,UserContext actor,string requestKey,CancellationToken ct=default)
    {
        actor.Demand("frm_AddAccountsToGroups","btn_save");if(!request.Confirm) throw new ApiException(4090,"يجب تأكيد تحديث حسابات المجموعة.","confirm",409);
        if(request.AccountIds is null||request.AccountIds.Count>1000||request.AccountIds.Any(account=>account<=0)||request.AccountIds.Distinct().Count()!=request.AccountIds.Count) throw new ApiException(4000,"أرسل قائمة حسابات صحيحة دون تكرار.","accountIds");
        return writes.ExecuteAsync(actor,"accounting:membership:"+id,requestKey,request,async(connection,transaction,token)=>
        {
            var entity=AccountingCatalog.Get("account-groups");var previous=await GetRecordAsync(entity,id,connection,transaction,token);RequireVersion(previous,request.Version);if(Convert.ToString(previous.Values["TheType"])=="نظام") throw new ApiException(4032,"مجموعة الحسابات النظامية محمية.","id",403);
            var forbidden=await LookupService.LoadForbiddenAccountIdsAsync(connection,transaction,actor,"report",token);foreach(var account in request.AccountIds) {if(forbidden.Contains(account)) throw new ApiException(4030,"الاختيار يتضمن حساباً غير مسموح.","accountIds",403);if(Convert.ToInt64(await ScalarAsync("SELECT COUNT(*) FROM dbo.tblAccounts WHERE ID=@id;",connection,transaction,token,("@id",account)))!=1) throw new ApiException(4000,"الاختيار يتضمن حساباً غير موجود.","accountIds");}
            await ExecuteAsync("UPDATE dbo.tblAccountsGroups SET AccountsList=@accounts,UserID=@actor,EnterTime=@time WHERE ID=@id;",connection,transaction,token,("@accounts",string.Join(",",request.AccountIds.Order())),("@actor",actor.UserId),("@time",Stamp()),("@id",id));return await GetRecordAsync(entity,id,connection,transaction,token);
        },["accounts","account-groups"],ct);
    }
    public Task<PasswordMutationResult> ChangePasswordAsync(PasswordChangeRequest request,UserContext actor,string requestKey,CancellationToken ct=default)
    {
        actor.Demand("frm_ChangePassword","btn_accept");
        return PasswordAsync(actor.UserId,request.CurrentPassword,request.NewPassword,request.ConfirmPassword,request.Confirm,false,actor,requestKey,ct);
    }
    public Task<PasswordMutationResult> ResetPasswordAsync(long id,PasswordResetRequest request,UserContext actor,string requestKey,CancellationToken ct=default)
    {
        actor.Demand("frm_Users","btn_DelPass");
        return PasswordAsync(id,request.AdministratorPassword,request.NewPassword,request.ConfirmPassword,request.Confirm,true,actor,requestKey,ct);
    }
    private Task<PasswordMutationResult> PasswordAsync(long id,string currentPassword,string newPassword,string confirmPassword,bool confirm,bool reset,UserContext actor,string requestKey,CancellationToken ct)
    {
        if(!confirm) throw new ApiException(4090,"يجب تأكيد تغيير كلمة المرور.","confirm",409);
        ValidatePassword(newPassword,"newPassword");
        if(newPassword!=confirmPassword) throw new ApiException(4000,"كلمتا المرور غير متطابقتين.","confirmPassword");
        if(currentPassword is null||currentPassword.Length>128||currentPassword.Any(c=>c>127)) throw new ApiException(4000,"كلمة المرور الحالية غير صحيحة.","currentPassword");
        return writes.ExecuteAsync(actor,"accounting:password:"+(reset?"reset:":"change:")+id,requestKey,new{id,currentPassword,newPassword},async(connection,transaction,token)=>
        {
            if(reset) await DemandAdministratorAsync(actor,connection,transaction,token);
            var encoded=Convert.ToString(await ScalarAsync("SELECT UserPassword FROM dbo.tblUsers WITH(UPDLOCK,HOLDLOCK) WHERE ID=@id;",connection,transaction,token,("@id",reset?actor.UserId:id)));
            var expected=encoded=="0"?"0":AuthService.EncodeLegacyPassword(currentPassword);
            if(encoded is null||encoded.Length==0||encoded=="0"&&currentPassword.Length!=0&&currentPassword!="0"||!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(encoded),Encoding.UTF8.GetBytes(expected))) throw new ApiException(4030,"كلمة المرور الحالية غير صحيحة.","currentPassword",403);
            if(await ExecuteAsync("UPDATE dbo.tblUsers SET UserPassword=@password,UserID=@actor,EnterTime=@time WHERE ID=@id;",connection,transaction,token,("@password",AuthService.EncodeLegacyPassword(newPassword)),("@actor",actor.UserId),("@time",DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff",CultureInfo.InvariantCulture)),("@id",id))!=1) throw new ApiException(4040,"المستخدم غير موجود.","id",404);
            return new PasswordMutationResult(id,true);
        },["permissions"],ct);
    }
}
