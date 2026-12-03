using System.Data;
using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;
using static PetroX.Api.Infrastructure.Backend.BackendSql;

namespace PetroX.Api.Features.SystemBackend;

public sealed partial class SystemService
{
    private static async Task<IReadOnlyList<SystemSnapshot>> DashboardRows(SqlConnection c,SqlTransaction? t,CancellationToken ct)
    {
        var rows=await Rows(c,t,"SELECT * FROM dbo.tblDashboardItems ORDER BY SortOrder,id;",ct);
        var accounts=await Rows(c,t,"SELECT ItemID,AccountID FROM dbo.tblDashboardItemAccounts ORDER BY AccountID;",ct);
        return rows.Select(r=>{var id=Id(r["ID"]);var values=new Dictionary<string,object>(r,StringComparer.OrdinalIgnoreCase);values["accountIds"]=accounts.Where(a=>Id(a["ItemID"])==id).Select(a=>Id(a["AccountID"])).ToArray();return Snapshot(id,values);}).ToArray();
    }
    public async Task<IReadOnlyList<SystemSnapshot>> DashboardItemsAsync(UserContext actor,CancellationToken ct)
    {
        actor.Demand("frm_DashboardItems");await using var c=await db.OpenAsync(ct);await Admin(c,null,actor,ct);return await DashboardRows(c,null,ct);
    }
    public async Task<SystemSnapshot> DashboardAccessAsync(long id,UserContext actor,CancellationToken ct)
    {
        if(id!=actor.UserId)actor.Demand("frm_DashboardPermissions");await using var c=await db.OpenAsync(ct);if(id!=actor.UserId)await Admin(c,null,actor,ct);return await AccessRow(c,null,id,ct);
    }
    private static async Task<SystemSnapshot> AccessRow(SqlConnection c,SqlTransaction? t,long id,CancellationToken ct)
    {
        var user=await Rows(c,t,"SELECT id FROM dbo.tblUsers WHERE id=@id;",ct,id);if(user.Count!=1)throw new ApiException(4040,"المستخدم لم يعد موجوداً.","id",404);
        var rows=await Rows(c,t,"SELECT ShowDashboard,UpdatedAt FROM dbo.tblDashboardUserAccess WHERE UserID=@id;",ct,id);
        var enabled=await Rows(c,t,rows.Count==0?"SELECT id AS ItemID FROM dbo.tblDashboardItems ORDER BY id;":"SELECT ItemID FROM dbo.tblDashboardUserItems WHERE UserID=@id AND Enabled=1 ORDER BY ItemID;",ct,id);
        return Snapshot(id,new Dictionary<string,object>{{"showDashboard",rows.Count==0||Boolean(rows[0]["ShowDashboard"])},{"hasExplicitPolicy",rows.Count>0},{"enabledItemIds",enabled.Select(x=>Id(x["ItemID"])).ToArray()},{"updatedAt",rows.Count==0?"":rows[0]["UpdatedAt"]}});
    }
    public Task<SystemSnapshot> SaveDashboardAccessAsync(long id,DashboardAccessWrite r,UserContext actor,string key,CancellationToken ct)
    {
        actor.Demand("frm_DashboardPermissions","btnSave");Confirm(r.Confirm);PositiveId(id,"id");
        var requested=(r.EnabledItemIds??[]).Distinct().Order().ToArray();if(requested.Length>1000||requested.Any(x=>x<=0))throw new ApiException(4000,"قائمة العناصر غير صحيحة.","enabledItemIds");
        return writes.ExecuteAsync(actor,"system:dashboard-access:save",key,new{id,request=r},async(c,t,token)=>
        {
            await BackendWriteRunner.LockAsync(c,t,"petrox-api:dashboard-settings",token);await Admin(c,t,actor,token);var old=await AccessRow(c,t,id,token);DemandVersion(r.Version,old.Version);
            var items=await DashboardRows(c,t,token);if(requested.Except(items.Select(x=>x.Id)).Any())throw new ApiException(4090,"أحد العناصر لم يعد موجوداً؛ حدّث القائمة.","enabledItemIds",409);
            using var cmd=Command(c,t,"UPDATE dbo.tblDashboardUserAccess SET ShowDashboard=@show,UpdatedAt=GETDATE() WHERE UserID=@id; IF @@ROWCOUNT=0 INSERT dbo.tblDashboardUserAccess(UserID,ShowDashboard) VALUES(@id,@show); DELETE dbo.tblDashboardUserItems WHERE UserID=@id;");Parameter(cmd,"@id",SqlDbType.BigInt,id);Parameter(cmd,"@show",SqlDbType.Bit,r.ShowDashboard);await cmd.ExecuteNonQueryAsync(token);
            foreach(var item in items){using var child=Command(c,t,"INSERT dbo.tblDashboardUserItems(UserID,ItemID,Enabled) VALUES(@id,@item,@enabled);");Parameter(child,"@id",SqlDbType.BigInt,id);Parameter(child,"@item",SqlDbType.BigInt,item.Id);Parameter(child,"@enabled",SqlDbType.Bit,requested.Contains(item.Id));await child.ExecuteNonQueryAsync(token);}
            return await AccessRow(c,t,id,token);
        },["settings","permissions"],ct);
    }
    public Task<SystemSnapshot> SaveDashboardItemAsync(long id,DashboardItemWrite r,UserContext actor,string key,CancellationToken ct)
    {
        actor.Demand("frm_DashboardItems",id==0?"btnSave":"btnModify");if(id>0)Confirm(r.Confirm);RequiredText(r.Title,"title",150);
        if(!SystemCatalog.DisplayKinds.Contains(r.DisplayKind)||!SystemCatalog.SourceKinds.Contains(r.SourceKind)||!SystemCatalog.Icons.Contains(r.IconKey))throw new ApiException(4000,"اختر طريقة العرض والمصدر والأيقونة من القوائم.");
        if(r.Description is null||r.Description.Length>500||r.SortOrder is <0 or >1000000)throw new ApiException(4000,"الوصف أو ترتيب العرض غير صالح.");
        var accounts=(r.AccountIds??[]).Distinct().Order().ToArray();if(accounts.Length>10000||accounts.Any(x=>x<=0)||(r.SourceKind=="Accounts"&&accounts.Length==0))throw new ApiException(4000,"اختر حساباً صحيحاً واحداً على الأقل.","accountIds");
        return writes.ExecuteAsync(actor,"system:dashboard-items:"+(id==0?"create":"edit"),key,new{id,request=r,r.ConfirmDuplicate},async(c,t,token)=>
        {
            await BackendWriteRunner.LockAsync(c,t,"petrox-api:dashboard-settings",token);await Admin(c,t,actor,token);var items=await DashboardRows(c,t,token);var old=items.SingleOrDefault(x=>x.Id==id);
            if(id>0)DemandVersion(r.Version,old?.Version??throw new ApiException(4040,"العنصر لم يعد موجوداً.","id",404));
            if(r.SourceKind=="Builtin"&&(old is null||Text(old.Values["BuiltinKey"])!=r.BuiltinKey||r.BuiltinKey.Length==0))throw new ApiException(4000,"المصدر الحالي متاح للعنصر الافتراضي نفسه فقط.","builtinKey");
            if(r.SourceKind=="Accounts") {var available=await Rows(c,t,"SELECT id FROM dbo.tblAccounts WITH(HOLDLOCK);",token);if(accounts.Except(available.Select(x=>Id(x["id"]))).Any())throw new ApiException(4090,"أحد الحسابات لم يعد موجوداً.","accountIds",409);}
            using var cmd=Command(c,t,id==0?"INSERT dbo.tblDashboardItems(Title,DisplayKind,SourceKind,BuiltinKey,IsDebit,IconKey,Description,SortOrder) VALUES(@title,@display,@source,@builtin,@debit,@icon,@description,@sort); SELECT CONVERT(bigint,SCOPE_IDENTITY());":"UPDATE dbo.tblDashboardItems SET Title=@title,DisplayKind=@display,SourceKind=@source,BuiltinKey=@builtin,IsDebit=@debit,IconKey=@icon,Description=@description,SortOrder=@sort,UpdatedAt=GETDATE() WHERE id=@id; SELECT @id;");
            Parameter(cmd,"@id",SqlDbType.BigInt,id);Parameter(cmd,"@title",SqlDbType.NVarChar,r.Title.Trim(),150);Parameter(cmd,"@display",SqlDbType.NVarChar,r.DisplayKind,20);Parameter(cmd,"@source",SqlDbType.NVarChar,r.SourceKind,20);Parameter(cmd,"@builtin",SqlDbType.NVarChar,r.SourceKind=="Builtin"?r.BuiltinKey:"",50);Parameter(cmd,"@debit",SqlDbType.Bit,r.IsDebit);Parameter(cmd,"@icon",SqlDbType.NVarChar,r.IconKey,30);Parameter(cmd,"@description",SqlDbType.NVarChar,r.Description.Trim(),500);Parameter(cmd,"@sort",SqlDbType.Int,r.SortOrder);
            var saved=Id(await cmd.ExecuteScalarAsync(token));using(var clear=Command(c,t,"DELETE dbo.tblDashboardItemAccounts WHERE ItemID=@id;")){Parameter(clear,"@id",SqlDbType.BigInt,saved);await clear.ExecuteNonQueryAsync(token);}
            if(r.SourceKind=="Accounts")foreach(var account in accounts){using var child=Command(c,t,"INSERT dbo.tblDashboardItemAccounts(ItemID,AccountID) VALUES(@id,@account);");Parameter(child,"@id",SqlDbType.BigInt,saved);Parameter(child,"@account",SqlDbType.BigInt,account);await child.ExecuteNonQueryAsync(token);}
            return (await DashboardRows(c,t,token)).Single(x=>x.Id==saved);
        },["settings","reports"],ct);
    }
    public Task<object> DeleteDashboardItemAsync(long id,SystemDelete r,UserContext actor,string key,CancellationToken ct)
    {
        actor.Demand("frm_DashboardItems","btnDelete");Confirm(r.Confirm);PositiveId(id,"id");
        return writes.ExecuteAsync<object>(actor,"system:dashboard-items:delete",key,new{id,request=r},async(c,t,token)=>
        {
            await BackendWriteRunner.LockAsync(c,t,"petrox-api:dashboard-settings",token);await Admin(c,t,actor,token);var old=(await DashboardRows(c,t,token)).SingleOrDefault(x=>x.Id==id)??throw new ApiException(4040,"العنصر لم يعد موجوداً.","id",404);DemandVersion(r.Version,old.Version);
            using var cmd=Command(c,t,"DELETE dbo.tblDashboardItems WHERE id=@id;");Parameter(cmd,"@id",SqlDbType.BigInt,id);await cmd.ExecuteNonQueryAsync(token);return new{id,deleted=true};
        },["settings","reports"],ct);
    }
    public async Task<IReadOnlyList<SystemSnapshot>> VisibleDashboardAsync(UserContext actor,CancellationToken ct)
    {
        actor.Demand("frm_dashboard");await using var c=await db.OpenAsync(ct);var policy=await AccessRow(c,null,actor.UserId,ct);if(!Boolean(policy.Values["showDashboard"]))return [];
        var ids=(long[])policy.Values["enabledItemIds"];var rows=(await DashboardRows(c,null,ct)).Where(x=>ids.Contains(x.Id)).ToArray();
        if(Boolean(policy.Values["hasExplicitPolicy"]))return rows;
        using(var admin=Command(c,null,"SELECT COUNT_BIG(*) FROM dbo.tbl_PermissionsGroup_users WHERE UserID=@id AND GroupID=1;")){Parameter(admin,"@id",SqlDbType.BigInt,actor.UserId);if(Id(await admin.ExecuteScalarAsync(ct))>0)return rows;}
        bool Can(string form,string menu)
        {
            try{actor.Demand(form);if(actor.Permissions.Any(p=>p.ObjectName.Equals(form,StringComparison.OrdinalIgnoreCase)&&!p.Allowed))return false;return actor.Permissions.Any(p=>p.ObjectName.Equals("frm_container",StringComparison.OrdinalIgnoreCase)&&p.ControlName==menu&&p.Allowed);}catch(ApiException ex)when(ex.HttpStatus==403){return false;}
        }
        var sales=Can("frmDailySalse3","شاشةالمبيعات3ToolStripMenuItem")||Can("frmGeneralReport","تقريرعامالحركةاليوميةToolStripMenuItem");
        var stock=Can("frmStoreReport","تقريرالمخزونToolStripMenuItem");var accounts=Can("frmAccountsReports","كشفحسابToolStripMenuItem");
        var cash=Can("frm_FoundAmounts","نقديةالصندوقToolStripMenuItem");var pumps=Can("frmPumps","تهيئةنظامالمحطاتToolStripMenuItem");
        return rows.Where(x=>Text(x.Values["SourceKind"]) switch{
            "Accounts"=>accounts,"Tanks" or "Stock"=>stock,_=>Text(x.Values["BuiltinKey"]) switch{
                "metric:0" or "metric:1" or "metric:3" or "section:sales" or "section:shifts"=>sales,
                "metric:2" or "section:tanks"=>stock,"section:pumps"=>pumps,"section:payments"=>cash,
                "metric:4" or "metric:5" or "metric:6" or "metric:7" or "section:debts"=>accounts,_=>false}}).ToArray();
    }
}
