using System.Data;
using System.Text;
using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;
using static PetroX.Api.Infrastructure.Backend.BackendSql;

namespace PetroX.Api.Features.SystemBackend;

public sealed partial class SystemService
{
    public static string NormalizePhone(string? value)
    {
        if(string.IsNullOrWhiteSpace(value)) throw new ApiException(4000,"أدخل رقم الهاتف.","phoneNumbers");
        var raw=value.Trim();var digits=new StringBuilder();bool plus=false;
        for(int i=0;i<raw.Length;i++)
        {
            char ch=raw[i];var n=(int)char.GetNumericValue(ch);
            if(char.IsDigit(ch)&&n>=0&&n<=9) digits.Append((char)('0'+n));
            else if(ch=='+'&&i==0) plus=true;
            else if(char.IsWhiteSpace(ch)||ch is '-' or '(' or ')') { }
            else throw new ApiException(4000,"رقم الهاتف يحتوي على محارف غير صحيحة.","phoneNumbers");
        }
        var result=digits.ToString();if(result.StartsWith("00",StringComparison.Ordinal)){plus=true;result=result[2..];}
        if(result.Length is <5 or >20) throw new ApiException(4000,"رقم الهاتف يجب أن يحتوي على 5 إلى 20 رقماً.","phoneNumbers");
        return (plus?"+":"")+result;
    }
    private static async Task<IReadOnlyList<SystemSnapshot>> NotificationRows(SqlConnection c,SqlTransaction? t,CancellationToken ct)
    {
        var records=await Rows(c,t,"SELECT n.*,a.AccountNumber,a.AccountName FROM dbo.tblAccountNotifications n INNER JOIN dbo.tblAccounts a ON a.id=n.accountID ORDER BY n.id;",ct);
        var phones=await Rows(c,t,"SELECT notificationID,phoneNumber FROM dbo.tblAccountNotificationPhones ORDER BY phoneNumber;",ct);
        var documents=await Rows(c,t,"SELECT notificationID,documentType FROM dbo.tblAccountNotificationDocuments ORDER BY documentType;",ct);
        return records.Select(r=>
        {
            var id=Id(r["id"]);var values=new Dictionary<string,object>(r,StringComparer.OrdinalIgnoreCase);
            values["phoneNumbers"]=phones.Where(p=>Id(p["notificationID"])==id).Select(p=>Text(p["phoneNumber"])).ToArray();
            values["documentTypes"]=documents.Where(p=>Id(p["notificationID"])==id).Select(p=>Text(p["documentType"])).ToArray();
            return Snapshot(id,values);
        }).ToArray();
    }
    public async Task<IReadOnlyList<SystemSnapshot>> NotificationsAsync(UserContext actor,CancellationToken ct)
    {actor.Demand("frm_AccountNotifications");await using var c=await db.OpenAsync(ct);return await NotificationRows(c,null,ct);}
    public Task<SystemSnapshot> SaveNotificationAsync(long id,NotificationWrite r,UserContext actor,string key,CancellationToken ct)
    {
        actor.Demand("frm_AccountNotifications",id==0?"btnSave":"btnEdit"); if(id>0) Confirm(r.Confirm);PositiveId(r.AccountId,"accountId");
        var group=(r.GroupName??"").Trim();if(group.Length>200)throw new ApiException(4000,"اسم المجموعة لا يزيد على 200 حرف.","groupName");
        if(!r.WhatsAppEnabled&&(r.SendDocumentImage||r.GroupOnly))throw new ApiException(4000,"فعّل واتساب قبل إرسال صورة المستند أو الإرسال للمجموعة فقط.","whatsAppEnabled");
        if(r.GroupOnly&&group.Length==0)throw new ApiException(4000,"أدخل اسم مجموعة واتساب.","groupName");
        if(r.PhoneNumbers?.Count>100||r.DocumentTypes?.Count>SystemCatalog.Documents.Length)throw new ApiException(4000,"القائمة تتجاوز الحدود المسموح بها.");
        var phones=(r.PhoneNumbers??[]).Select(NormalizePhone).ToArray();
        if(phones.Select(p=>p.TrimStart('+')).Distinct().Count()!=phones.Length)throw new ApiException(4000,"رقم الهاتف مكرر في القائمة.","phoneNumbers");
        if(phones.Length==0&&!r.GroupOnly)throw new ApiException(4000,"أضف رقم هاتف واحداً على الأقل.","phoneNumbers");
        var docs=(r.DocumentTypes??[]).Select(d=>(d??"").Trim()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if(docs.Any(d=>!SystemCatalog.Documents.Contains(d)))throw new ApiException(4000,"نوع المستند غير صحيح.","documentTypes");
        if(!r.AllDocuments&&docs.Length==0)throw new ApiException(4000,"حدد مستنداً واحداً على الأقل أو كافة المستندات.","documentTypes");
        if(r.AllDocuments)docs=[];
        var normalized=r with{GroupName=group,PhoneNumbers=phones,DocumentTypes=docs};
        return writes.ExecuteAsync(actor,"system:account-notifications:"+(id==0?"create":"edit"),key,new{id,request=normalized,r.ConfirmDuplicate},async(c,t,token)=>
        {
            await Infrastructure.Backend.BackendWriteRunner.LockAsync(c,t,"petrox-api:notification-settings",token);
            using(var account=Command(c,t,"SELECT id FROM dbo.tblAccounts WITH(HOLDLOCK) WHERE id=@id AND LTRIM(RTRIM(AccountType))=N'فرعي';"))
            {Parameter(account,"@id",SqlDbType.BigInt,r.AccountId);if(Id(await account.ExecuteScalarAsync(token))==0)throw new ApiException(4000,"الحساب غير موجود أو ليس حساباً فرعياً.","accountId");}
            var records=await NotificationRows(c,t,token);
            if(id>0)DemandVersion(r.Version,records.SingleOrDefault(x=>x.Id==id)?.Version??throw new ApiException(4040,"السجل لم يعد موجوداً.","id",404));
            foreach(var old in records.Where(x=>x.Id!=id&&Id(x.Values["accountID"])==r.AccountId))
            {
                var oldPhones=(string[])old.Values["phoneNumbers"];var oldDocs=(string[])old.Values["documentTypes"];
                if(oldPhones.Select(p=>p.TrimStart('+')).Intersect(phones.Select(p=>p.TrimStart('+')),StringComparer.Ordinal).Any())throw new ApiException(4090,"يوجد سجل للحساب بأحد أرقام الهواتف نفسها.","phoneNumbers",409);
                if((Boolean(old.Values["allDocuments"])&&r.AllDocuments)||(!Boolean(old.Values["allDocuments"])&&!r.AllDocuments&&new HashSet<string>(oldDocs).SetEquals(docs)))throw new ApiException(4090,"يمكن تكرار الحساب بأرقام هواتف مختلفة فقط إذا اختلفت المستندات أيضاً.","documentTypes",409);
            }
            using var cmd=Command(c,t,id==0?"INSERT dbo.tblAccountNotifications(accountID,groupName,allDocuments,smsEnabled,whatsAppEnabled,sendDocumentImage,groupOnly,sendBalance) VALUES(@account,@group,@all,@sms,@wa,@image,@groupOnly,@balance); SELECT CONVERT(bigint,SCOPE_IDENTITY());":"UPDATE dbo.tblAccountNotifications SET accountID=@account,groupName=@group,allDocuments=@all,smsEnabled=@sms,whatsAppEnabled=@wa,sendDocumentImage=@image,groupOnly=@groupOnly,sendBalance=@balance,updatedAt=GETDATE() WHERE id=@id; SELECT @id;");
            Parameter(cmd,"@id",SqlDbType.BigInt,id);Parameter(cmd,"@account",SqlDbType.BigInt,r.AccountId);Parameter(cmd,"@group",SqlDbType.NVarChar,group,200);
            Parameter(cmd,"@all",SqlDbType.Bit,r.AllDocuments);Parameter(cmd,"@sms",SqlDbType.Bit,r.SmsEnabled);Parameter(cmd,"@wa",SqlDbType.Bit,r.WhatsAppEnabled);Parameter(cmd,"@image",SqlDbType.Bit,r.SendDocumentImage);Parameter(cmd,"@groupOnly",SqlDbType.Bit,r.GroupOnly);Parameter(cmd,"@balance",SqlDbType.Bit,r.SendBalance);
            var saved=Id(await cmd.ExecuteScalarAsync(token));
            using(var clear=Command(c,t,"DELETE dbo.tblAccountNotificationPhones WHERE notificationID=@id; DELETE dbo.tblAccountNotificationDocuments WHERE notificationID=@id;")) {Parameter(clear,"@id",SqlDbType.BigInt,saved);await clear.ExecuteNonQueryAsync(token);}
            foreach(var phone in phones){using var child=Command(c,t,"INSERT dbo.tblAccountNotificationPhones(notificationID,accountID,phoneNumber) VALUES(@id,@account,@value);");Parameter(child,"@id",SqlDbType.BigInt,saved);Parameter(child,"@account",SqlDbType.BigInt,r.AccountId);Parameter(child,"@value",SqlDbType.VarChar,phone,25);await child.ExecuteNonQueryAsync(token);}
            foreach(var doc in docs){using var child=Command(c,t,"INSERT dbo.tblAccountNotificationDocuments(notificationID,documentType) VALUES(@id,@value);");Parameter(child,"@id",SqlDbType.BigInt,saved);Parameter(child,"@value",SqlDbType.NVarChar,doc,50);await child.ExecuteNonQueryAsync(token);}
            return (await NotificationRows(c,t,token)).Single(x=>x.Id==saved);
        },["settings"],ct);
    }
    public Task<object> DeleteNotificationAsync(long id,SystemDelete r,UserContext actor,string key,CancellationToken ct)
    {
        actor.Demand("frm_AccountNotifications","btnDelete");Confirm(r.Confirm);PositiveId(id,"id");
        return writes.ExecuteAsync<object>(actor,"system:account-notifications:delete",key,new{id,request=r},async(c,t,token)=>
        {
            await Infrastructure.Backend.BackendWriteRunner.LockAsync(c,t,"petrox-api:notification-settings",token);
            var old=(await NotificationRows(c,t,token)).SingleOrDefault(x=>x.Id==id)??throw new ApiException(4040,"السجل لم يعد موجوداً.","id",404);DemandVersion(r.Version,old.Version);
            using var cmd=Command(c,t,"DELETE dbo.tblAccountNotifications WHERE id=@id;");Parameter(cmd,"@id",SqlDbType.BigInt,id);await cmd.ExecuteNonQueryAsync(token);return new{id,deleted=true};
        },["settings"],ct);
    }
}
