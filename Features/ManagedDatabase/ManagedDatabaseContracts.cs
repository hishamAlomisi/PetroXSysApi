using PetroX.Api.Infrastructure.Backend;

namespace PetroX.Api.Features.ManagedDatabase;

public sealed record ManagedBackupRequest;
public sealed record ManagedRestoreRequest(Guid BackupId);
public sealed record ManagedDatabaseOperation(Guid Id,string Kind,string State,DateTimeOffset CreatedAt,string SourceDatabase,Guid? BackupId=null,string? RestoredDatabase=null,int? FailureCode=null);

public static class ManagedDatabaseCatalog
{
    public static IReadOnlyList<BackendScreenDescriptor> DescribeScreens()=>[
        new("managed-database","النسخ الاحتياطي والاستعادة المعزولة","administration","frm_container",["tS_Backup","tS_restor"],[
            new("backups","النسخ والعمليات المحفوظة","GET","/api/v1/system/database/operations","list",[],"tS_Backup"),
            new("backup","إنشاء نسخة احتياطية من قاعدة الخادم الحالية","POST","/api/v1/system/database/backups","create",[],"tS_Backup"),
            new("restore","استعادة نسخة محفوظة إلى قاعدة جديدة معزولة","POST","/api/v1/system/database/restores","create",[new("backupId","معرف النسخة المحفوظة","text",true)],"tS_restor"),
            new("operation","حالة عملية النسخ أو الاستعادة","GET","/api/v1/system/database/operations/{id}","read",[new("id","معرف العملية","text",true)])])];
}
