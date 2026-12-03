using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;
using PetroX.Api.Services;

namespace PetroX.Api.Features.AccountingBackend;

public sealed partial class AccountingService(Db db, BackendWriteRunner writes, BackendCache cache)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static bool IsVirtual(AccountingEntity entity,string field) => entity.Key == "users" && field is "PermissionGroupId" or "InitialPassword";
    private static string[] ChangedFamilies(AccountingEntity entity) => entity.Key switch { "account-groups" => [entity.Family,"account-groups","accounts"], "permission-groups" => [entity.Family,"user-groups","permissions"], _ => [entity.Family] };
    private static string Q(string name) => "[" + name.Replace("]", "]]") + "]";
    private static string SelectColumns(AccountingEntity entity)
    {
        var columns = new List<string> { "a.ID" };
        foreach(var field in entity.Fields)
        {
            if(entity.Key == "users" && field.Name == "PermissionGroupId") columns.Add("(SELECT MIN(gu.GroupID) FROM dbo.tbl_PermissionsGroup_users gu WHERE gu.UserID=a.ID) AS PermissionGroupId");
            else if(entity.Key == "users" && field.Name == "InitialPassword") continue;
            else columns.Add("a."+Q(field.Name));
        }
        columns.Add("a.UserID AS UpdatedBy"); columns.Add("a.EnterTime AS UpdatedAt");
        if(entity.Key=="accounts") columns.AddRange(["a.[System]", "(SELECT TOP (1) p.AccountName FROM dbo.tblAccounts p WHERE p.AccountNumber=a.FatherNumber AND p.ID<>a.ID ORDER BY p.ID) AS FatherName"]);
        if(entity.Key=="account-groups") columns.Add("a.TheType");
        return string.Join(",",columns);
    }
    private static string From(AccountingEntity entity,bool locked=false) => "dbo."+Q(entity.Table)+" a"+(locked?" WITH (UPDLOCK,HOLDLOCK)":"");

    public IReadOnlyList<AccountingEntity> Describe(UserContext actor) => AccountingCatalog.Entities.Where(x=>CanRead(actor,x)).ToArray();
    private static bool CanRead(UserContext actor,AccountingEntity entity) { try { Demand(actor,entity); return true; } catch(ApiException) { return false; } }
    private static void Demand(UserContext actor,AccountingEntity entity,string control="")
    {
        actor.Demand(entity.FormName,control);
    }

    public async Task<AccountingPage> ListAsync(string key,UserContext actor,string? search,int page,int pageSize,CancellationToken ct=default)
    {
        var entity=AccountingCatalog.Get(key); Demand(actor,entity);
        if(page<1||pageSize<1||pageSize>200) throw new ApiException(4000,"حجم الصفحة غير صحيح.","pageSize");
        search=search?.Trim()??""; if(search.Length>150) throw new ApiException(4000,"نص البحث طويل.","search");
        if(key=="reconciliations") return await LiveListAsync(entity,search,page,pageSize,actor,ct);
        // Cache immutable complete reference rows; user authorization is checked on every request.
        var all=await cache.GetAsync(db.CacheScope,entity.Family,"accounting:"+key,async token=>
        {
            await using var connection=await db.OpenAsync(token);
            var order = key == "operation-locks" ? "a.LockDate,a.ID" : "a.ID";
            await using var command=new SqlCommand("SELECT "+SelectColumns(entity)+" FROM "+From(entity)+" ORDER BY "+order+";",connection);
            return await ReadRecordsAsync(entity,command,token);
        },ct);
        IEnumerable<AccountingRecord> visible=all;
        if(key=="accounts")
        {
            await using var connection=await db.OpenAsync(ct);
            var forbidden=await LookupService.LoadForbiddenAccountIdsAsync(connection,null,actor,"report",ct);
            visible=visible.Where(x=>!forbidden.Contains(x.Id));
        }
        if(key=="employees")
        {
            await using var connection=await db.OpenAsync(ct);
            var forbidden=await LookupService.LoadForbiddenAccountIdsAsync(connection,null,actor,"report",ct);
            visible=visible.Where(x=>!forbidden.Contains(Convert.ToInt64(x.Values["AccountID"])));
        }
        if(search.Length>0) visible=visible.Where(row=>row.Id.ToString(CultureInfo.InvariantCulture).Contains(search,StringComparison.OrdinalIgnoreCase)||row.Values.Values.Any(value=>Convert.ToString(value,CultureInfo.InvariantCulture)?.Contains(search,StringComparison.OrdinalIgnoreCase)==true));
        var filtered=visible.ToArray();
        return new(key,page,pageSize,filtered.LongLength,filtered.Skip(checked((page-1)*pageSize)).Take(pageSize).ToArray());
    }

    public async Task<AccountingRecord> GetAsync(string key,long id,UserContext actor,CancellationToken ct=default)
    {
        var entity=AccountingCatalog.Get(key); Demand(actor,entity);
        await using var connection=await db.OpenAsync(ct);
        if(key=="accounts"&&(await LookupService.LoadForbiddenAccountIdsAsync(connection,null,actor,"report",ct)).Contains(id)) throw new ApiException(4030,"ليس لديك صلاحية عرض هذا الحساب.","id",403);
        var result=await GetRecordAsync(entity,id,connection,null,ct);
        if(key=="employees"&&(await LookupService.LoadForbiddenAccountIdsAsync(connection,null,actor,"report",ct)).Contains(Convert.ToInt64(result.Values["AccountID"]))) throw new ApiException(4030,"ليس لديك صلاحية حساب الموظف.","id",403);
        if(key=="reconciliations"&&(await LookupService.LoadForbiddenAccountIdsAsync(connection,null,actor,"report",ct)).Contains(Convert.ToInt64(result.Values["AccountID"]))) throw new ApiException(4030,"ليس لديك صلاحية هذا الحساب.","id",403);
        return result;
    }

    public Task<AccountingMutationResult> SaveAsync(string key,long? id,AccountingWriteRequest request,UserContext actor,string requestKey,CancellationToken ct=default)
    {
        var entity=AccountingCatalog.Get(key); Demand(actor,entity,id.HasValue?"btn_update":"btn_add");
        if(entity.ReadOnly) throw new ApiException(4050,"هذه البيانات مرجع للقراءة فقط.","entity",405);
        if(!id.HasValue&&!entity.AllowCreate) throw new ApiException(4050,"الشاشة المستخدمة تتيح عرض وتعديل وحذف السجلات القائمة فقط.","entity",405);
        if(id.HasValue&&!request.Confirm) throw new ApiException(4090,"يجب تأكيد تعديل السجل.","confirm",409);
        var values=Validate(entity,request.Values,id.HasValue);
        return writes.ExecuteAsync(actor,"accounting:"+key+":"+(id.HasValue?"edit":"create")+":"+id,requestKey,request,async(connection,transaction,token)=>
        {
            if(key=="operation-locks") await BackendWriteRunner.LockAsync(connection,transaction,"Station_System.TankDailySales.events",token);
            AccountingRecord? previous=null;
            if(id.HasValue) { previous=await GetRecordAsync(entity,id.Value,connection,transaction,token); RequireVersion(previous,request.Version); }
            await PrepareAsync(entity,id,values,previous,actor,connection,transaction,token);
            if(!id.HasValue) await EnsureReferenceIdentityAsync(entity,connection,transaction,token);
            var fields=entity.Fields.Where(field=>!IsVirtual(entity,field.Name)).Select(field=>field.Name).ToList();
            var columns=fields.Select(Q).ToList(); var parameters=fields.Select(name=>"@"+name).ToList();
            if(!id.HasValue&&key=="accounts") { columns.AddRange(["GroupID","[System]","FatherID"]); parameters.AddRange(["1","0","@FatherNumber"]); }
            if(!id.HasValue&&key=="account-groups") { columns.Add("TheType"); parameters.Add("N'مستخدم'"); }
            if(!id.HasValue&&key=="users") { columns.AddRange(["UserPassword","ComputersList"]); parameters.AddRange(["@encodedPassword","''"]); }
            columns.AddRange(["UserID","EnterTime"]); parameters.AddRange(["@actor","@timestamp"]);
            var sql=id.HasValue?"UPDATE dbo."+Q(entity.Table)+" SET "+string.Join(",",fields.Select(name=>Q(name)+"=@"+name))+",UserID=@actor,EnterTime=@timestamp"+(key=="accounts"?",FatherID=@FatherNumber":"")+" WHERE ID=@id; SELECT @id;":"INSERT INTO dbo."+Q(entity.Table)+" ("+string.Join(",",columns)+") OUTPUT INSERTED.ID VALUES ("+string.Join(",",parameters)+");";
            long savedId;
            await using(var command=new SqlCommand(sql,connection,transaction))
            {
                BindValues(command,entity,values); command.Parameters.Add("@actor",SqlDbType.BigInt).Value=actor.UserId;
                command.Parameters.Add("@timestamp",SqlDbType.VarChar,50).Value=DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff",CultureInfo.InvariantCulture);
                command.Parameters.Add("@id",SqlDbType.BigInt).Value=id??0;
                if(!id.HasValue&&key=="users") command.Parameters.Add("@encodedPassword",SqlDbType.VarChar,50).Value=AuthService.EncodeLegacyPassword(Convert.ToString(values["InitialPassword"],CultureInfo.InvariantCulture)??"");
                savedId=Convert.ToInt64(await command.ExecuteScalarAsync(token));
            }
            if(key=="users") await SaveUserPermissionGroupAsync(savedId,Convert.ToInt64(values["PermissionGroupId"]),connection,transaction,token);
            if(key=="permission-groups"&&!id.HasValue) await InitializeRolesAsync(savedId,connection,transaction,token);
            return new AccountingMutationResult(key,savedId,false,await GetRecordAsync(entity,savedId,connection,transaction,token));
        },ChangedFamilies(entity),ct);
    }

    public Task<AccountingMutationResult> DeleteAsync(string key,long id,AccountingDeleteRequest request,UserContext actor,string requestKey,CancellationToken ct=default)
    {
        var entity=AccountingCatalog.Get(key); Demand(actor,entity,key=="operation-locks"?"button1":"btn_delete");
        if(entity.ReadOnly) throw new ApiException(4050,"هذه البيانات مرجع للقراءة فقط.","entity",405);
        if(!request.Confirm) throw new ApiException(4090,"يجب تأكيد حذف السجل.","confirm",409);
        return writes.ExecuteAsync(actor,"accounting:"+key+":delete:"+id,requestKey,request,async(connection,transaction,token)=>
        {
            if(key=="operation-locks") await BackendWriteRunner.LockAsync(connection,transaction,"Station_System.TankDailySales.events",token);
            var previous=await GetRecordAsync(entity,id,connection,transaction,token); RequireVersion(previous,request.Version);
            await GuardDeleteAsync(entity,previous,actor,connection,transaction,token);
            if(key=="users") await ExecuteAsync("DELETE FROM dbo.tbl_PermissionsGroup_users WHERE UserID=@id;",connection,transaction,token,("@id",id));
            if(key=="permission-groups") await ExecuteAsync("DELETE FROM dbo.tblRols WHERE GroupID=@id;",connection,transaction,token,("@id",id));
            var count=await ExecuteAsync("DELETE FROM dbo."+Q(entity.Table)+" WHERE ID=@id;",connection,transaction,token,("@id",id));
            if(count!=1) throw new ApiException(4093,"تغير السجل أثناء الحذف.","version",409);
            return new AccountingMutationResult(key,id,true,null);
        },ChangedFamilies(entity),ct);
    }

    internal static Dictionary<string,object> Validate(AccountingEntity entity,Dictionary<string,JsonElement>? supplied,bool edit)
    {
        if(supplied is null) throw new ApiException(4000,"أرسل حقول السجل المطلوبة.","values");
        if(supplied.Keys.Any(name=>!entity.Fields.Any(field=>field.Name==name))) throw new ApiException(4000,"يتضمن الطلب حقولاً غير معروفة أو حقول خادم محمية.","values");
        if(edit&&supplied.ContainsKey("InitialPassword")) throw new ApiException(4000,"استخدم عملية تغيير كلمة المرور المخصصة.","InitialPassword");
        var values=new Dictionary<string,object>(StringComparer.Ordinal);
        foreach(var field in entity.Fields)
        {
            supplied.TryGetValue(field.Name,out var element); bool empty=element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined;
            if(field.Required&&empty) throw new ApiException(4000,"هذا الحقل مطلوب.",field.Name);
            if(!empty&&field.Type is "text" or "password" or "choice" or "date"&&element.ValueKind!=JsonValueKind.String) throw new ApiException(4000,"أرسل قيمة نصية لهذا الحقل.",field.Name);
            if(field.Type=="ids")
            {
                if(empty) { values[field.Name]=""; continue; }
                if(element.ValueKind!=JsonValueKind.Array) throw new ApiException(4000,"أرسل قائمة معرفات الحسابات.",field.Name);
                var ids=new List<long>(); foreach(var item in element.EnumerateArray()) { if(item.ValueKind!=JsonValueKind.Number||!item.TryGetInt64(out var itemId)||itemId<=0) throw new ApiException(4000,"معرف حساب غير صحيح.",field.Name); ids.Add(itemId); }
                if(ids.Count>1000) throw new ApiException(4000,"قائمة الحسابات طويلة.",field.Name);
                values[field.Name]=string.Join(",",ids.Distinct().Order()); continue;
            }
            string text=empty?"":element.ValueKind==JsonValueKind.String?element.GetString()??"":element.GetRawText(); if(field.Type!="password") text=text.Trim();
            if(field.Required&&text.Length==0) throw new ApiException(4000,"هذا الحقل مطلوب.",field.Name);
            if(text.Length>field.MaximumLength) throw new ApiException(4000,"قيمة الحقل تتجاوز الطول المسموح.",field.Name);
            if(field.Type=="id") { if(text.Length==0) { values[field.Name]=0L; continue; } if(!long.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out var value)||value<0||field.Required&&value==0) throw new ApiException(4000,"معرف غير صحيح.",field.Name); values[field.Name]=value; }
            else if(field.Type=="decimal") { if(!decimal.TryParse(text,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var value)||value<0||value>1_000_000_000_000m) throw new ApiException(4000,"أدخل قيمة رقمية غير سالبة.",field.Name); values[field.Name]=value; }
            else if(field.Type=="date") { if(text.Length==0) values[field.Name]=DBNull.Value; else if(DateOnly.TryParseExact(text,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)) values[field.Name]=date.ToDateTime(TimeOnly.MinValue); else throw new ApiException(4000,"تاريخ غير صحيح؛ الصيغة المطلوبة yyyy-MM-dd.",field.Name); }
            else { if(field.Options is not null&&!field.Options.Contains(text,StringComparer.Ordinal)) throw new ApiException(4000,"القيمة غير موجودة في الخيارات.",field.Name); values[field.Name]=text; }
        }
        if(entity.Key=="users"&&!edit) ValidatePassword(Convert.ToString(values["InitialPassword"])??"","InitialPassword");
        return values;
    }

    private static void BindValues(SqlCommand command,AccountingEntity entity,Dictionary<string,object> values)
    {
        foreach(var field in entity.Fields.Where(x=>!IsVirtual(entity,x.Name)))
        {
            var type=field.Type switch { "id"=>SqlDbType.BigInt,"decimal"=>SqlDbType.Decimal,"date"=>SqlDbType.DateTime,_=>SqlDbType.NVarChar };
            var parameter=command.Parameters.Add("@"+field.Name,type,field.MaximumLength); if(type==SqlDbType.Decimal) {parameter.Precision=28;parameter.Scale=10;} parameter.Value=values[field.Name];
        }
    }
    private static async Task<List<AccountingRecord>> ReadRecordsAsync(AccountingEntity entity,SqlCommand command,CancellationToken ct)
    {
        var result=new List<AccountingRecord>(); await using var reader=await command.ExecuteReaderAsync(ct);
        while(await reader.ReadAsync(ct))
        {
            var id=Convert.ToInt64(reader["ID"]); var values=new SortedDictionary<string,object>(StringComparer.Ordinal);
            for(int i=1;i<reader.FieldCount;i++)
            {
                var value=reader.IsDBNull(i)?(object)"":reader.GetValue(i);
                if(value is DateTime date) value=date.ToString(reader.GetName(i)=="UpdatedAt"?"O":"yyyy-MM-dd",CultureInfo.InvariantCulture);
                if(value is double number) value=double.IsFinite(number)?(object)Convert.ToDecimal(number):"";
                if(reader.GetName(i)=="AccountsList") value=(Convert.ToString(value)??"").Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Select(x=>long.TryParse(x,out var n)?n:0).Where(x=>x>0).Distinct().Order().ToArray();
                values[reader.GetName(i)]=value;
            }
            string version=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {id,values},JsonOptions)));
            result.Add(new(id,version,values));
        }
        return result;
    }
    private static async Task<AccountingRecord> GetRecordAsync(AccountingEntity entity,long id,SqlConnection connection,SqlTransaction? transaction,CancellationToken ct)
    {
        // Legacy document-fund tables can contain a real row with ID 0.
        if(id<0 || (id==0 && entity.Key!="document-funds")) throw new ApiException(4000,"معرف السجل غير صحيح.","id");
        await using var command=new SqlCommand("SELECT "+SelectColumns(entity)+" FROM "+From(entity,transaction is not null)+" WHERE a.ID=@id;",connection,transaction); command.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
        return (await ReadRecordsAsync(entity,command,ct)).SingleOrDefault()??throw new ApiException(4040,"السجل غير موجود.","id",404);
    }
    private static void RequireVersion(AccountingRecord row,string version) { if(string.IsNullOrWhiteSpace(version)||!string.Equals(row.Version,version,StringComparison.Ordinal)) throw new ApiException(4093,"تغير السجل؛ حدّث البيانات قبل متابعة العملية.","version",409); }
    internal static async Task<int> ExecuteAsync(string sql,SqlConnection connection,SqlTransaction transaction,CancellationToken ct,params (string Name,object Value)[] parameters)
    {
        await using var command=new SqlCommand(sql,connection,transaction); foreach(var parameter in parameters) command.Parameters.AddWithValue(parameter.Name,parameter.Value); return await command.ExecuteNonQueryAsync(ct);
    }
    internal static async Task<object?> ScalarAsync(string sql,SqlConnection connection,SqlTransaction? transaction,CancellationToken ct,params (string Name,object Value)[] parameters)
    {
        await using var command=new SqlCommand(sql,connection,transaction); foreach(var parameter in parameters) command.Parameters.AddWithValue(parameter.Name,parameter.Value); return await command.ExecuteScalarAsync(ct);
    }
    private static async Task EnsureReferenceIdentityAsync(AccountingEntity entity,SqlConnection connection,SqlTransaction transaction,CancellationToken ct)
    {
        await BackendWriteRunner.LockAsync(connection,transaction,"petrox_api.reference-identity:"+entity.Table,ct);
        var sql="DECLARE @maximum bigint=(SELECT ISNULL(MAX(ID),0) FROM dbo."+Q(entity.Table)+" WITH(UPDLOCK,HOLDLOCK)); IF CONVERT(bigint,IDENT_CURRENT(N'dbo."+entity.Table+"'))<@maximum BEGIN DECLARE @identityCommand nvarchar(300)=N'DBCC CHECKIDENT (''dbo."+entity.Table+"'',RESEED,'+CONVERT(varchar(30),@maximum)+') WITH NO_INFOMSGS'; EXEC(@identityCommand); END;";
        await ExecuteAsync(sql,connection,transaction,ct);
    }
}
