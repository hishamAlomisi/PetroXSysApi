using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;
using static PetroX.Api.Infrastructure.Backend.BackendSql;

namespace PetroX.Api.Features.SystemBackend;

public sealed partial class SystemService(Db db, BackendWriteRunner writes, BackendCache cache)
{
    private static void Confirm(bool confirm) { if(!confirm) throw new ApiException(4000,"تأكيد العملية مطلوب.","confirm"); }
    private static async Task Admin(SqlConnection c,SqlTransaction? t,UserContext actor,CancellationToken ct)
    {
        using var cmd=Command(c,t,"SELECT COUNT_BIG(*) FROM dbo.tbl_PermissionsGroup_users WHERE UserID=@user AND GroupID=1;");
        Parameter(cmd,"@user",SqlDbType.BigInt,actor.UserId);
        if(Id(await cmd.ExecuteScalarAsync(ct))==0) throw new ApiException(4030,"هذه العملية مخصصة لمدير النظام.",null,403);
    }
    private static SystemSnapshot Snapshot(long id,IReadOnlyDictionary<string,object> values) => new(id,Version(values),values);
    private static async Task<IReadOnlyList<IReadOnlyDictionary<string,object>>> Rows(SqlConnection c,SqlTransaction? t,string sql,CancellationToken ct,long? id=null)
    {
        using var cmd=Command(c,t,sql); if(id.HasValue) Parameter(cmd,"@id",SqlDbType.BigInt,id.Value); return await RowsAsync(cmd,ct);
    }
    private static SystemSnapshot Single(IReadOnlyList<IReadOnlyDictionary<string,object>> rows,long id=1) => rows.Count==1?Snapshot(id,rows[0]):throw new ApiException(4040,"السجل لم يعد موجوداً؛ حدّث القائمة.","id",404);

    public async Task<SystemSnapshot> BasicAsync(UserContext actor,CancellationToken ct)
    {
        actor.Demand("frm_BasicSystemSettings");
        await using var c=await db.OpenAsync(ct);
        return Single(await Rows(c,null,"SELECT * FROM dbo.tblBasicSystemSettings WHERE id=1;",ct));
    }
    public Task<SystemSnapshot> SaveBasicAsync(BasicSettingsWrite r,UserContext actor,string key,CancellationToken ct)
    {
        actor.Demand("frm_BasicSystemSettings","btnSave"); Confirm(r.Confirm);
        if(r.DisplayDecimalPlaces is < 0 or > 9) throw new ApiException(4000,"عدد المنازل العشرية المسموح من 0 إلى 9.","displayDecimalPlaces");
        if(r.Accounts is null || r.Accounts.Count!=SystemCatalog.BasicAccounts.Length || r.Accounts.Keys.Any(k=>!SystemCatalog.BasicAccounts.Any(f=>f.Name==k))) throw new ApiException(4000,"أرسل جميع حقول التهيئة الأساسية بأسمائها الصحيحة.","accounts");
        return writes.ExecuteAsync(actor,"system:basic-settings:save",key,r,async(c,t,token)=>
        {
            var old=Single(await Rows(c,t,"SELECT * FROM dbo.tblBasicSystemSettings WITH(UPDLOCK,HOLDLOCK) WHERE id=1;",token)); DemandVersion(r.Version,old.Version);
            var accounts=await Rows(c,t,"SELECT accountNumber,accountType,fatherNumber FROM dbo.tblAccounts WITH(HOLDLOCK);",token);
            var byNumber=accounts.GroupBy(a=>Text(a["accountNumber"]).Trim()).ToDictionary(g=>g.Key,g=>g.First(),StringComparer.Ordinal);
            using var cmd=Command(c,t,"UPDATE dbo.tblBasicSystemSettings SET "+string.Join(",",SystemCatalog.BasicAccounts.Select((f,i)=>f.Name+"=@p"+i))+",DisplayDecimalPlaces=COALESCE(@places,DisplayDecimalPlaces),UpdatedAt=GETDATE() WHERE id=1;");
            Parameter(cmd,"@places",SqlDbType.TinyInt,r.DisplayDecimalPlaces);
            for(int i=0;i<SystemCatalog.BasicAccounts.Length;i++)
            {
                var field=SystemCatalog.BasicAccounts[i]; var value=(r.Accounts[field.Name]??"").Trim();
                if(value.Length>150) throw new ApiException(4000,"رقم الحساب أطول من الحد المسموح.",field.Name);
                if(value.Length>0 && !accounts.Any(a=>Text(a["accountNumber"]).Trim()==value && value.StartsWith(field.Prefix,StringComparison.Ordinal) && Text(a["accountType"]).Trim()==(field.Parent?"رئيسي":"فرعي") && (!field.Parent || AccountLevel(value,byNumber)>=3))) throw new ApiException(4000,"الحساب المحدد غير صالح لحقل: "+field.Label,field.Name);
                Parameter(cmd,"@p"+i,SqlDbType.NVarChar,value.Length==0?null:value,150);
            }
            await cmd.ExecuteNonQueryAsync(token);
            return Single(await Rows(c,t,"SELECT * FROM dbo.tblBasicSystemSettings WHERE id=1;",token));
        },["settings","accounts","reports"],ct);
    }
    private static int AccountLevel(string number,IReadOnlyDictionary<string,IReadOnlyDictionary<string,object>> accounts)
    {
        if(number.Length==0||number=="0")return 0;
        var visited=new HashSet<string>(StringComparer.Ordinal);var current=number;var level=0;
        while(visited.Add(current)&&accounts.TryGetValue(current,out var account))
        {
            level++;current=Text(account["fatherNumber"]).Trim();if(current=="0")return level;
        }
        return 0;
    }
    public async Task<object> DiagnosticsAsync(UserContext actor,CancellationToken ct)
    {
        actor.Demand("frm_Sql"); await using var c=await db.OpenAsync(ct);await Admin(c,null,actor,ct);
        // Fixed read-only diagnostics preserve the posting rules; clients never submit SQL.
        return new { database=c.Database,utc=DateTimeOffset.UtcNow,checks=await Rows(c,null,"SELECT N'entry-balance' AS kind,CONVERT(nvarchar(50),ParentID) AS document,SUM(ISNULL(MCAmount,0)) AS difference FROM dbo.tblEntriesDetails GROUP BY ParentID HAVING SUM(ISNULL(MCAmount,0))<>0 UNION ALL SELECT N'orphan-entry',CONVERT(nvarchar(50),d.ParentID),COUNT_BIG(*) FROM dbo.tblEntriesDetails d LEFT JOIN dbo.tblEntries e ON e.id=d.ParentID WHERE e.id IS NULL GROUP BY d.ParentID UNION ALL SELECT N'orphan-account',CONVERT(nvarchar(50),d.AccountID),COUNT_BIG(*) FROM dbo.tblEntriesDetails d LEFT JOIN dbo.tblAccounts a ON a.id=d.AccountID WHERE a.id IS NULL GROUP BY d.AccountID;",ct),cache=cache.Status(db.CacheScope) };
    }
}
