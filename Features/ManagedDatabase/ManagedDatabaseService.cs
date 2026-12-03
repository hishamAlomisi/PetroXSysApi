using System.Collections.Concurrent;
using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;

namespace PetroX.Api.Features.ManagedDatabase;

/// <summary>Fixed SQL backup/restore commands. Restores always create a separate database.</summary>
public sealed class ManagedDatabaseService
{
    private sealed record SavedOperation(ManagedDatabaseOperation Result,long ActorId,string Scope,string BackupPath,string DataDirectory,string Payload);
    private readonly string stateRoot;
    private readonly IConfiguration configuration;
    private readonly ConcurrentDictionary<Guid,SavedOperation> operations=new();
    private readonly ConcurrentDictionary<string,SemaphoreSlim> scopeLocks=new();
    private readonly SemaphoreSlim stateLock=new(1);
    private readonly ConcurrentDictionary<Guid,Task> running=new();
    public ManagedDatabaseService(IConfiguration configuration,IWebHostEnvironment environment)
    {
        this.configuration=configuration;
        stateRoot=Path.Combine(environment.ContentRootPath,".local","database-maintenance");
        if(Directory.Exists(stateRoot))foreach(var path in Directory.EnumerateFiles(stateRoot,"*.json"))
        {
            try
            {
                var saved=JsonSerializer.Deserialize<SavedOperation>(File.ReadAllText(path));if(saved is null)continue;
                // An interrupted RESTORE is never automatically repeated or switched into service.
                if(saved.Result.State is "pending" or "running")saved=saved with{Result=saved.Result with{State="interrupted"}};
                operations.TryAdd(saved.Result.Id,saved);
            }
            catch(JsonException){}
        }
    }
    private static async Task DemandAdministrator(SqlConnection c,UserContext actor,CancellationToken ct)
    {
        await using var command=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.tbl_PermissionsGroup_users WHERE UserID=@user AND GroupID=1",c);
        command.Parameters.Add("@user",SqlDbType.BigInt).Value=actor.UserId;
        if(Convert.ToInt64(await command.ExecuteScalarAsync(ct))==0)throw new ApiException(4030,"هذه العملية مخصصة لمدير النظام.",null,403);
    }
    private async Task<SqlConnection> Authorized(Db db,UserContext actor,CancellationToken ct)
    {
        var c=await db.OpenAsync(ct);try{await DemandAdministrator(c,actor,ct);return c;}catch{await c.DisposeAsync();throw;}
    }
    public async Task<IReadOnlyList<ManagedDatabaseOperation>> ListAsync(Db db,UserContext actor,CancellationToken ct=default)
    {
        await using var c=await Authorized(db,actor,ct);return operations.Values.Where(x=>x.Scope==db.CacheScope).Select(x=>x.Result).OrderByDescending(x=>x.CreatedAt).Take(200).ToArray();
    }
    public async Task<ManagedDatabaseOperation> GetAsync(Guid id,Db db,UserContext actor,CancellationToken ct=default)
    {
        await using var c=await Authorized(db,actor,ct);
        if(!operations.TryGetValue(id,out var saved)||saved.Scope!=db.CacheScope)throw new ApiException(4040,"عملية الصيانة غير موجودة.","id",404);
        return saved.Result;
    }
    public Task<ManagedDatabaseOperation> BackupAsync(Db db,UserContext actor,string key,CancellationToken ct=default)=>StartAsync("backup",null,db,actor,key,ct);
    public Task<ManagedDatabaseOperation> RestoreAsync(ManagedRestoreRequest request,Db db,UserContext actor,string key,CancellationToken ct=default)
    {
        if(request.BackupId==Guid.Empty)throw new ApiException(4000,"حدد معرف نسخة احتياطية محفوظة.","backupId");
        return StartAsync("restore",request.BackupId,db,actor,key,ct);
    }
    private async Task<ManagedDatabaseOperation> StartAsync(string kind,Guid? backupId,Db db,UserContext actor,string key,CancellationToken ct)
    {
        actor.Demand("frm_container",kind=="backup"?"tS_Backup":"tS_restor");
        if(!configuration.GetValue("DatabaseMaintenance:Enabled",false))throw new ApiException(4096,"فعّل صيانة قواعد البيانات المُدارة في إعدادات الخادم أولاً.",null,409);
        if(!Guid.TryParse(key,out var id)||id==Guid.Empty)throw new ApiException(4000,"معرف UUID للعملية مطلوب.","Idempotency-Key");
        await using var c=await Authorized(db,actor,ct);var payload=kind+":"+backupId?.ToString("D");
        var guard=scopeLocks.GetOrAdd(db.CacheScope,_=>new SemaphoreSlim(1));await guard.WaitAsync(ct);
        try
        {
            if(operations.TryGetValue(id,out var previous))
            {
                if(previous.Scope!=db.CacheScope||previous.ActorId!=actor.UserId||previous.Payload!=payload)throw new ApiException(4091,"معرف العملية مستخدم لطلب مختلف.","Idempotency-Key",409);
                return previous.Result;
            }
            if(operations.Values.Any(x=>x.Scope==db.CacheScope&&x.Result.State is "pending" or "running"))throw new ApiException(4091,"توجد عملية صيانة قيد التنفيذ؛ تابع حالتها أولاً.",null,409);
            var directories=await Directories(c,ct);var database=c.Database;var backupPath=Path.Combine(directories.Backup,"PetroXBackup_"+id.ToString("N")+".bak");
            if(kind=="restore")
            {
                if(!operations.TryGetValue(backupId!.Value,out var backup)||backup.Scope!=db.CacheScope||backup.Result.Kind!="backup"||backup.Result.State!="completed"||backup.Result.SourceDatabase!=database)throw new ApiException(4000,"اختر نسخة مكتملة من قاعدة الخادم الحالية.","backupId");
                backupPath=backup.BackupPath;
            }
            var restored=kind=="restore"?"PetroXRestore_"+id.ToString("N"):null;
            var saved=new SavedOperation(new(id,kind,"pending",DateTimeOffset.UtcNow,database,backupId,restored),actor.UserId,db.CacheScope,backupPath,directories.Data,payload);
            await Persist(saved,ct);operations[id]=saved;
            var builder=new SqlConnectionStringBuilder(c.ConnectionString){InitialCatalog="master",Pooling=false};
            var task=Run(saved,builder.ConnectionString);running[id]=task;
            return saved.Result;
        }
        finally{guard.Release();}
    }
    private async Task<(string Backup,string Data)> Directories(SqlConnection c,CancellationToken ct)
    {
        await using var command=new SqlCommand("SELECT CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultBackupPath')),CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultDataPath'))",c);
        await using var reader=await command.ExecuteReaderAsync(ct);await reader.ReadAsync(ct);
        var backup=configuration["DatabaseMaintenance:BackupDirectory"]??(reader.IsDBNull(0)?"":reader.GetString(0));
        var data=configuration["DatabaseMaintenance:RestoreDirectory"]??(reader.IsDBNull(1)?"":reader.GetString(1));
        if(!Path.IsPathFullyQualified(backup)||!Path.IsPathFullyQualified(data))throw new ApiException(4096,"حدد مجلدات SQL Server لصيانة النسخ والاستعادة.",null,409);
        return(Path.GetFullPath(backup),Path.GetFullPath(data));
    }
    private async Task Persist(SavedOperation saved,CancellationToken ct=default)
    {
        await stateLock.WaitAsync(ct);try
        {
            Directory.CreateDirectory(stateRoot);var path=Path.Combine(stateRoot,saved.Result.Id.ToString("N")+".json");var temporary=path+".tmp";
            await File.WriteAllTextAsync(temporary,JsonSerializer.Serialize(saved),ct);File.Move(temporary,path,true);
        }
        finally{stateLock.Release();}
    }
    private async Task Set(SavedOperation saved,string state,int? failure=null)
    {
        var next=saved with{Result=saved.Result with{State=state,FailureCode=failure}};await Persist(next);operations[saved.Result.Id]=next;
    }
    private async Task Run(SavedOperation saved,string connectionString)
    {
        try
        {
            await Set(saved,"running");await using var c=new SqlConnection(connectionString);await c.OpenAsync();
            await using(var applicationLock=new SqlCommand("DECLARE @r int;EXEC @r=sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Session',@LockTimeout=0;SELECT @r;",c))
            {
                applicationLock.Parameters.Add("@resource",SqlDbType.NVarChar,255).Value="PetroX.DatabaseMaintenance."+saved.Scope;
                if(Convert.ToInt32(await applicationLock.ExecuteScalarAsync())<0)throw new ApiException(4091,"توجد عملية صيانة على الخادم.",null,409);
            }
            if(saved.Result.Kind=="backup")await Backup(c,saved);else await Restore(c,saved);
            await Set(saved,"completed");
        }
        catch(SqlException error){await Set(saved,"failed",error.Number);}
        catch(ApiException error){await Set(saved,"failed",error.StatusCode);}
        catch(Exception){await Set(saved,"failed",5000);}
        finally{running.TryRemove(saved.Result.Id,out _);}
    }
    private static async Task Backup(SqlConnection c,SavedOperation saved)
    {
        await using var command=new SqlCommand("BACKUP DATABASE @database TO DISK=@path WITH COPY_ONLY,CHECKSUM; RESTORE VERIFYONLY FROM DISK=@path WITH CHECKSUM;",c){CommandTimeout=3600};
        command.Parameters.Add("@database",SqlDbType.NVarChar,128).Value=saved.Result.SourceDatabase;command.Parameters.Add("@path",SqlDbType.NVarChar,4000).Value=saved.BackupPath;await command.ExecuteNonQueryAsync();
    }
    private static string Literal(string value)=>"N'"+value.Replace("'","''")+"'";
    private static async Task Restore(SqlConnection c,SavedOperation saved)
    {
        var target=saved.Result.RestoredDatabase!;
        if(target!="PetroXRestore_"+saved.Result.Id.ToString("N")||target==saved.Result.SourceDatabase)throw new ApiException(4091,"الاستعادة تتطلب قاعدة جديدة معزولة.",null,409);
        await using(var exists=new SqlCommand("SELECT COUNT_BIG(*) FROM sys.databases WHERE name=@name",c))
        {exists.Parameters.Add("@name",SqlDbType.NVarChar,128).Value=target;if(Convert.ToInt64(await exists.ExecuteScalarAsync())!=0)throw new ApiException(4091,"قاعدة الاستعادة موجودة؛ لن يتم استبدالها.",null,409);}
        await using(var header=new SqlCommand("RESTORE HEADERONLY FROM DISK=@path",c))
        {
            header.Parameters.Add("@path",SqlDbType.NVarChar,4000).Value=saved.BackupPath;await using var reader=await header.ExecuteReaderAsync();
            if(!await reader.ReadAsync()||Convert.ToString(reader["DatabaseName"])!=saved.Result.SourceDatabase||await reader.ReadAsync())throw new ApiException(4000,"هوية النسخة الاحتياطية لا تطابق قاعدة المصدر.","backupId");
        }
        var moves=new List<string>();await using(var files=new SqlCommand("RESTORE FILELISTONLY FROM DISK=@path",c))
        {
            files.Parameters.Add("@path",SqlDbType.NVarChar,4000).Value=saved.BackupPath;await using var reader=await files.ExecuteReaderAsync();var count=0;
            while(await reader.ReadAsync())
            {
                var type=Convert.ToString(reader["Type"]);if(type is not("D" or "L"))throw new ApiException(4000,"نوع ملف النسخة غير مدعوم للاستعادة المعزولة.","backupId");
                var logical=Convert.ToString(reader["LogicalName"])!;var physical=Path.Combine(saved.DataDirectory,target+"_"+(++count)+(type=="L"?".ldf":".mdf"));
                moves.Add("MOVE "+Literal(logical)+" TO "+Literal(physical));
            }
        }
        if(moves.Count==0||moves.Count>64)throw new ApiException(4000,"عدد ملفات النسخة غير مدعوم.","backupId");
        // No REPLACE, active database change, SINGLE_USER or arbitrary SQL is accepted.
        await using var restore=new SqlCommand("RESTORE DATABASE ["+target+"] FROM DISK=@path WITH CHECKSUM,RECOVERY,"+string.Join(',',moves),c){CommandTimeout=3600};
        restore.Parameters.Add("@path",SqlDbType.NVarChar,4000).Value=saved.BackupPath;await restore.ExecuteNonQueryAsync();
        await using var verify=new SqlCommand("SELECT state_desc FROM sys.databases WHERE name=@name",c);verify.Parameters.Add("@name",SqlDbType.NVarChar,128).Value=target;
        if(Convert.ToString(await verify.ExecuteScalarAsync())!="ONLINE")throw new ApiException(4091,"لم تكتمل الاستعادة المعزولة.",null,409);
    }
}
