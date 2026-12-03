using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;
using PetroX.Api.Services;

namespace PetroX.Api.Features.AccountingBackend;

public sealed partial class AccountingService
{
    private static (string Type,string Form) JournalKind(string kind) => kind switch { "mixed"=>("قيد مزدوج","frmMixTies"),"opening"=>("رصيد افتتاحي","frmFirstAmounts"),_=>throw new ApiException(4040,"نوع القيد غير موجود.","kind",404) };
    private static string Stamp() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff",CultureInfo.InvariantCulture);
    private static decimal RoundMoney(decimal amount) => decimal.Round(amount,4,MidpointRounding.AwayFromZero);
    private static bool SeeOtherUsers(UserContext actor) => actor.UserId==3||actor.PermissionGroupId==1||actor.Permissions.Any(p=>p.ControlName=="tS_chkUser"&&p.Allowed);
    private static void FinancialDate(DateOnly date) { if(date.Year is <1900 or >2100) throw new ApiException(4000,"التاريخ خارج حدود النظام.","date"); }
    private static void FinancialNotes(string? notes,string field="notes") { if(notes is null||notes.Length>1500) throw new ApiException(4000,"أرسل بياناً لا يزيد على 1500 حرف.",field); }
    private static async Task OpenFinancialPeriodAsync(SqlConnection connection,SqlTransaction transaction,DateOnly date,CancellationToken ct)
    {
        await BackendWriteRunner.LockAsync(connection,transaction,"Station_System.TankDailySales.events",ct);
        if(await ScalarAsync("SELECT TOP(1) ID FROM dbo.tblLockProsesses WITH(UPDLOCK,HOLDLOCK) WHERE LockDate>=@date;",connection,transaction,ct,("@date",date.ToDateTime(TimeOnly.MinValue))) is not null and not DBNull) throw new ApiException(4098,"التاريخ داخل فترة مقفلة.","date",409);
    }
    public async Task<JournalPage> ListJournalsAsync(string kind,UserContext actor,DateOnly? from,DateOnly? to,bool? posted,int page=1,int pageSize=30,CancellationToken ct=default)
    {
        var spec=JournalKind(kind); actor.Demand(spec.Form);
        if(page<1||pageSize<1||pageSize>200||from>to) throw new ApiException(4000,"خيارات العرض غير صحيحة.","page");
        await using var connection=await db.OpenAsync(ct);
        const string filter="FROM dbo.tblEntries WHERE DocType=@type AND (@from IS NULL OR TheDate>=@from) AND (@to IS NULL OR TheDate<DATEADD(day,1,@to)) AND (@posted IS NULL OR Debited=@posted) AND (@all=1 OR UserID=@actor)";
        await using var command=new SqlCommand("SELECT COUNT_BIG(*) "+filter+"; SELECT ID,EntryNumber,TheDate,ISNULL(Notes,''),COALESCE(Debited,0),COALESCE(UserID,0) FROM (SELECT ID,EntryNumber,TheDate,Notes,Debited,UserID,ROW_NUMBER() OVER(ORDER BY CAST(TheDate AS date),EntryNumber,ID) AS RowNumber "+filter+") paged WHERE paged.RowNumber>@skip AND paged.RowNumber<=CONVERT(bigint,@skip)+@take ORDER BY paged.RowNumber;",connection);
        command.Parameters.Add("@type",SqlDbType.NVarChar,50).Value=spec.Type; command.Parameters.Add("@from",SqlDbType.Date).Value=from?.ToDateTime(TimeOnly.MinValue)??(object)DBNull.Value; command.Parameters.Add("@to",SqlDbType.Date).Value=to?.ToDateTime(TimeOnly.MinValue)??(object)DBNull.Value; command.Parameters.Add("@posted",SqlDbType.BigInt).Value=posted is null?DBNull.Value:posted.Value?1:0; command.Parameters.Add("@all",SqlDbType.Bit).Value=SeeOtherUsers(actor); command.Parameters.Add("@actor",SqlDbType.BigInt).Value=actor.UserId; command.Parameters.Add("@skip",SqlDbType.Int).Value=checked((page-1)*pageSize); command.Parameters.Add("@take",SqlDbType.Int).Value=pageSize;
        await using var reader=await command.ExecuteReaderAsync(ct); await reader.ReadAsync(ct); var total=reader.GetInt64(0); await reader.NextResultAsync(ct); var rows=new List<JournalSummary>(); while(await reader.ReadAsync(ct)) rows.Add(new(reader.GetInt64(0),reader.GetInt64(1),DateOnly.FromDateTime(reader.GetDateTime(2)),reader.GetString(3),reader.GetInt64(4)>0,reader.GetInt64(5)));
        return new(kind,page,pageSize,total,rows);
    }
    public async Task<JournalRecord> GetJournalAsync(string kind,long id,UserContext actor,CancellationToken ct=default)
    {
        var spec=JournalKind(kind); actor.Demand(spec.Form); await using var connection=await db.OpenAsync(ct); var row=await ReadJournalAsync(kind,spec.Type,id,connection,null,ct); DemandJournalVisible(actor,row); return row;
    }
    private static void DemandJournalVisible(UserContext actor,JournalRecord row) { if(!SeeOtherUsers(actor)&&row.UserId!=actor.UserId) throw new ApiException(4030,"ليس لديك صلاحية عرض عمليات المستخدمين الآخرين.","id",403); }
    private static async Task<JournalRecord> ReadJournalAsync(string kind,string type,long id,SqlConnection connection,SqlTransaction? transaction,CancellationToken ct)
    {
        BackendSql.PositiveId(id,"id"); var raw=new List<object[]>();
        await using var command=new SqlCommand("SELECT ID,EntryNumber,TheDate,ISNULL(Notes,'') Notes,COALESCE(Debited,0) Debited,COALESCE(UserID,0) UserID,ISNULL(EnterTime,'') EnterTime,DocType,DocID,DocNumber FROM dbo.tblEntries"+(transaction is null?"":" WITH(UPDLOCK,HOLDLOCK)")+" WHERE ID=@id AND DocType=@type; SELECT d.*,ISNULL(a.AccountName,'') AccountName,ISNULL(c.CurrencyName,'') CurrencyName FROM dbo.tblEntriesDetails d LEFT JOIN dbo.tblAccounts a ON a.ID=d.AccountID LEFT JOIN dbo.tblCurrencies c ON c.ID=d.CurrencyID WHERE d.ParentID=@id ORDER BY d.ID;",connection,transaction);
        command.Parameters.Add("@id",SqlDbType.BigInt).Value=id;command.Parameters.Add("@type",SqlDbType.NVarChar,50).Value=type;
        await using var reader=await command.ExecuteReaderAsync(ct); if(!await reader.ReadAsync(ct)) throw new ApiException(4040,"القيد غير موجود.","id",404);
        var head=new object[reader.FieldCount];reader.GetValues(head);raw.Add(head);
        var number=Convert.ToInt64(reader["EntryNumber"]);var date=DateOnly.FromDateTime(Convert.ToDateTime(reader["TheDate"]));var notes=BackendSql.Text(reader["Notes"]);var posted=Convert.ToInt64(reader["Debited"])>0;var user=Convert.ToInt64(reader["UserID"]);
        await reader.NextResultAsync(ct);var lines=new List<JournalLine>();
        while(await reader.ReadAsync(ct))
        {
            var values=new object[reader.FieldCount];reader.GetValues(values);raw.Add(values);
            var amount=BackendSql.Amount(reader["Amount"]);var mc=BackendSql.Amount(reader["MCAmount"]);
            lines.Add(new(BackendSql.Id(reader["id"]),BackendSql.Id(reader["AccountID"]),BackendSql.Text(reader["AccountName"]),BackendSql.Id(reader["CurrencyID"]),BackendSql.Text(reader["CurrencyName"]),Math.Abs(amount),mc,amount==0?0:Math.Abs(mc/amount),amount<0?"debit":"credit",BackendSql.Text(reader["Notes"])));
        }
        var debit=-lines.Where(l=>l.McAmount<0).Sum(l=>l.McAmount);var credit=lines.Where(l=>l.McAmount>0).Sum(l=>l.McAmount);
        return new(id,kind,number,date,notes,posted,user,SnapshotVersion(raw),lines,RoundMoney(debit),RoundMoney(credit),RoundMoney(credit-debit));
    }
    public Task<JournalRecord> SaveJournalAsync(string kind,long? id,JournalWriteRequest request,UserContext actor,string requestKey,CancellationToken ct=default)
    {
        var spec=JournalKind(kind);actor.Demand(spec.Form,id.HasValue?"btnEdit":"buttonX1");FinancialDate(request.Date);FinancialNotes(request.Notes);
        if(request.Lines is null||request.Lines.Count>1000||request.Lines.Any(line=>line is null)) throw new ApiException(4000,"أرسل قائمة بنود القيد دون عناصر فارغة وبحد أقصى 1000 بند.","lines");
        if(id.HasValue&&!request.Confirm) throw new ApiException(4090,"يجب تأكيد التعديل.","confirm",409);
        if(request.Date!=DateOnly.FromDateTime(DateTime.Now)&&!request.ConfirmDate) throw new ApiException(4092,"أكد استخدام تاريخ مختلف عن تاريخ اليوم.","confirmDate",409);
        return writes.ExecuteAsync(actor,"accounting:journal:"+kind+":"+(id.HasValue?"edit:":"create:")+id,requestKey,request,async(connection,transaction,token)=>
        {
            await OpenFinancialPeriodAsync(connection,transaction,request.Date,token);JournalRecord? previous=null;
            if(id.HasValue) { previous=await ReadJournalAsync(kind,spec.Type,id.Value,connection,transaction,token); DemandJournalVisible(actor,previous);BackendSql.DemandVersion(request.Version,previous.Version);await OpenFinancialPeriodAsync(connection,transaction,previous.Date,token);if(previous.Posted) throw new ApiException(4094,"ألغ ترحيل القيد قبل تعديل بنوده.","id",409); }
            var lines=await PrepareFinancialLinesAsync(request.Lines,actor,connection,transaction,token);
            if(!id.HasValue&&!request.ConfirmDuplicate&&await DuplicateJournalAsync(spec.Type,request.Date,request.Notes,lines,actor,connection,transaction,token)) throw new ApiException(4099,"توجد عملية متشابهة؛ تحقق منها أو أكد الإضافة المقصودة.","confirmDuplicate",409);
            long savedId=id??await InsertFinancialEntryAsync(spec.Type,request.Date,request.Notes,false,actor,connection,transaction,token);
            if(id.HasValue)
            {
                await FinancialHistoryAsync(previous!,"تعديل",actor,connection,transaction,token);
                await ExecuteAsync("UPDATE dbo.tblEntries SET TheDate=@date,Notes=@notes,UserID=@actor,EnterTime=@time,TheYear=@year WHERE ID=@id; DELETE dbo.tblEntriesDetails WHERE ParentID=@id;",connection,transaction,token,("@date",request.Date.ToDateTime(TimeOnly.MinValue)),("@notes",request.Notes),("@actor",actor.UserId),("@time",Stamp()),("@year",request.Date.Year.ToString(CultureInfo.InvariantCulture)),("@id",savedId));
            }
            await InsertFinancialLinesAsync(savedId,lines,actor,connection,transaction,token);
            return await ReadJournalAsync(kind,spec.Type,savedId,connection,transaction,token);
        },["reports"],ct);
    }
    public Task<JournalRecord> SetJournalPostedAsync(string kind,long id,bool posted,JournalStateRequest request,UserContext actor,string requestKey,CancellationToken ct=default)
    {
        var spec=JournalKind(kind);actor.Demand(spec.Form,posted?"btnSend":"btnUnSend");if(!request.Confirm) throw new ApiException(4090,"يجب تأكيد تغيير حالة الترحيل.","confirm",409);
        return writes.ExecuteAsync(actor,"accounting:journal:"+kind+":"+(posted?"post:":"unpost:")+id,requestKey,request,async(connection,transaction,token)=>
        {
            await BackendWriteRunner.LockAsync(connection,transaction,"Station_System.TankDailySales.events",token);var current=await ReadJournalAsync(kind,spec.Type,id,connection,transaction,token);DemandJournalVisible(actor,current);BackendSql.DemandVersion(request.Version,current.Version);await OpenFinancialPeriodAsync(connection,transaction,current.Date,token);
            if(current.Posted==posted) throw new ApiException(4094,"القيد في حالة الترحيل المطلوبة مسبقاً.","id",409);
            if(posted)
            {
                if(current.Lines.Count<2||current.Balance!=0) throw new ApiException(4000,"لا يمكن ترحيل قيد غير متوازن أو أقل من بندين.","lines");
                var lines=current.Lines.Select(l=>new FinancialLine(l.AccountId,l.CurrencyId,l.Side=="debit"?-l.Amount:l.Amount,l.McAmount,l.Notes)).ToArray();
                await ValidateInternalFinancialAccountsAsync(lines,actor,connection,transaction,token);
                await DemandFinancialCeilingsAsync(lines,id,actor,request.ConfirmCreditLimit,connection,transaction,token);
            }
            await FinancialHistoryAsync(current,posted?"ترحيل":"إلغاء الترحيل",actor,connection,transaction,token);
            await ExecuteAsync("UPDATE dbo.tblEntries SET Debited=@posted,UserID=@actor,EnterTime=@time WHERE ID=@id;",connection,transaction,token,("@posted",posted?1:0),("@actor",actor.UserId),("@time",Stamp()),("@id",id));
            return await ReadJournalAsync(kind,spec.Type,id,connection,transaction,token);
        },["reports"],ct);
    }
    public Task<JournalDeleted> DeleteJournalAsync(string kind,long id,JournalStateRequest request,UserContext actor,string requestKey,CancellationToken ct=default)
    {
        var spec=JournalKind(kind);actor.Demand(spec.Form,"btnRemoveAll");if(!request.Confirm) throw new ApiException(4090,"يجب تأكيد الحذف.","confirm",409);
        return writes.ExecuteAsync(actor,"accounting:journal:"+kind+":delete:"+id,requestKey,request,async(connection,transaction,token)=>
        {
            await BackendWriteRunner.LockAsync(connection,transaction,"Station_System.TankDailySales.events",token);var current=await ReadJournalAsync(kind,spec.Type,id,connection,transaction,token);DemandJournalVisible(actor,current);BackendSql.DemandVersion(request.Version,current.Version);await OpenFinancialPeriodAsync(connection,transaction,current.Date,token);if(current.Posted) throw new ApiException(4094,"ألغ الترحيل قبل حذف القيد.","id",409);
            await FinancialHistoryAsync(current,"حذف",actor,connection,transaction,token);await ExecuteAsync("DELETE dbo.tblEntriesDetails WHERE ParentID=@id; DELETE dbo.tblEntries WHERE ID=@id;",connection,transaction,token,("@id",id));return new JournalDeleted(id,true);
        },["reports"],ct);
    }
    private static async Task<List<FinancialLine>> PrepareFinancialLinesAsync(IReadOnlyList<JournalLineWrite> requested,UserContext actor,SqlConnection connection,SqlTransaction transaction,CancellationToken ct)
    {
        var debitDenied=await LookupService.LoadForbiddenAccountIdsAsync(connection,transaction,actor,"debit",ct);var creditDenied=await LookupService.LoadForbiddenAccountIdsAsync(connection,transaction,actor,"credit",ct);var result=new List<FinancialLine>();
        foreach(var line in requested)
        {
            BackendSql.PositiveId(line.AccountId,"accountId");BackendSql.PositiveId(line.CurrencyId,"currencyId");BackendSql.PositiveAmount(line.Amount,"amount",1_000_000_000_000m);FinancialNotes(line.Notes);
            if(line.Side is not ("debit" or "credit")) throw new ApiException(4000,"اختر طرفاً مديناً أو دائناً.","side");
            if((line.Side=="debit"?debitDenied:creditDenied).Contains(line.AccountId)) throw new ApiException(4030,"ليس لديك صلاحية استخدام الحساب في هذا الطرف.","accountId",403);
            if(Convert.ToInt64(await ScalarAsync("SELECT COUNT(*) FROM dbo.tblAccounts a WITH(UPDLOCK,HOLDLOCK) WHERE ID=@id AND AccountType=N'فرعي' AND EXISTS(SELECT 1 FROM dbo.tblAccounts p WHERE p.AccountNumber=a.FatherNumber);",connection,transaction,ct,("@id",line.AccountId)))!=1) throw new ApiException(4000,"اختر حساباً فرعياً مرتبطاً بأب صحيح.","accountId");
            await using var command=new SqlCommand("SELECT ExchangePrice,MinPrice,MaxPrice FROM dbo.tblCurrencies WITH(HOLDLOCK) WHERE ID=@id;",connection,transaction);command.Parameters.Add("@id",SqlDbType.BigInt).Value=line.CurrencyId;
            decimal rate,minimum,maximum;await using(var reader=await command.ExecuteReaderAsync(ct)) { if(!await reader.ReadAsync(ct)||reader.IsDBNull(0)) throw new ApiException(4000,"العملة أو سعرها غير صالح.","currencyId");rate=BackendSql.Amount(reader[0]);minimum=BackendSql.Amount(reader[1]);maximum=BackendSql.Amount(reader[2]); }
            if(line.ExchangeRate!=0) rate=line.ExchangeRate;
            if(rate<=0||rate>1_000_000_000_000m||minimum>0&&rate<minimum||maximum>0&&rate>maximum||line.CurrencyId==1&&rate!=1m) throw new ApiException(4000,"سعر التحويل غير صالح أو خارج حدود العملة.","exchangeRate");
            decimal mc;try {mc=RoundMoney(line.Amount*rate);}catch(OverflowException){throw new ApiException(4000,"قيمة البند أكبر من حدود النظام.","amount");}if(mc<=0||mc>1_000_000_000_000_000_000m) throw new ApiException(4000,"القيمة بالعملة الأساسية خارج الحدود.","amount");
            result.Add(new(line.AccountId,line.CurrencyId,line.Side=="debit"?-line.Amount:line.Amount,line.Side=="debit"?-mc:mc,line.Notes));
        }
        return result;
    }
    private static async Task DemandFinancialCeilingsAsync(IReadOnlyList<FinancialLine> lines,long excludedEntry,UserContext actor,bool confirm,SqlConnection connection,SqlTransaction transaction,CancellationToken ct)
    {
        foreach(var account in lines.GroupBy(l=>l.AccountId).Where(g=>g.Sum(l=>l.McAmount)<0))
        {
            var available=await ScalarAsync("SELECT TOP 1 s.Amount+(SELECT COALESCE(SUM(d.MCAmount),0) FROM dbo.tblEntriesDetails d JOIN dbo.tblEntries e ON e.ID=d.ParentID WHERE d.AccountID=@account AND d.ParentID<>@entry AND e.Debited=1) FROM dbo.tblAccountsSlating s WITH(UPDLOCK,HOLDLOCK) WHERE s.AccountID=@account ORDER BY s.ID DESC;",connection,transaction,ct,("@account",account.Key),("@entry",excludedEntry));
            if(available is null or DBNull||BackendSql.Amount(available)>=-account.Sum(l=>l.McAmount)) continue;
            if(!AccountCeilingGuard.CanOverride(actor)) throw new ApiException(4032,"الحساب يتجاوز سقفه وليس لديك صلاحية التجاوز.","accountId",403);
            if(!confirm) throw new ApiException(4092,"أكد تجاوز سقف الحساب بعد مراجعة الرصيد.","confirmCreditLimit",409);
        }
    }
    private static async Task<long> InsertFinancialEntryAsync(string type,DateOnly date,string notes,bool posted,UserContext actor,SqlConnection connection,SqlTransaction transaction,CancellationToken ct)
    {
        var value=await ScalarAsync("INSERT dbo.tblEntries(EntryNumber,DocNumber,DocType,DocID,TheDate,Notes,UserID,Debited,Prints,EnterTime,TheYear) OUTPUT INSERTED.ID VALUES(0,0,@type,0,@date,@notes,@actor,@posted,'0',@time,@year);",connection,transaction,ct,("@type",type),("@date",date.ToDateTime(TimeOnly.MinValue)),("@notes",notes),("@actor",actor.UserId),("@posted",posted?1:0),("@time",Stamp()),("@year",date.Year.ToString(CultureInfo.InvariantCulture)));
        var id=Convert.ToInt64(value);await ExecuteAsync("UPDATE dbo.tblEntries SET EntryNumber=@id,DocNumber=@id,DocID=@id WHERE ID=@id;",connection,transaction,ct,("@id",id));return id;
    }
    private static async Task InsertFinancialLinesAsync(long id,IReadOnlyList<FinancialLine> lines,UserContext actor,SqlConnection connection,SqlTransaction transaction,CancellationToken ct)
    {
        foreach(var line in lines)
        {
            await using var command=new SqlCommand("INSERT dbo.tblEntriesDetails(ParentID,Amount,CurrencyID,MCAmount,AccountID,Notes,CostCenterID,UserID,EnterTime) VALUES(@entry,CONVERT(float,@amount),@currency,CONVERT(float,@mc),@account,@notes,0,@actor,@time);",connection,transaction);
            command.Parameters.Add("@entry",SqlDbType.BigInt).Value=id;command.Parameters.Add("@currency",SqlDbType.BigInt).Value=line.CurrencyId;command.Parameters.Add("@account",SqlDbType.BigInt).Value=line.AccountId;command.Parameters.Add("@actor",SqlDbType.BigInt).Value=actor.UserId;command.Parameters.Add("@notes",SqlDbType.NVarChar,1500).Value=line.Notes;command.Parameters.Add("@time",SqlDbType.VarChar,50).Value=Stamp();var amount=command.Parameters.Add("@amount",SqlDbType.Decimal);amount.Precision=28;amount.Scale=4;amount.Value=line.Amount;var mc=command.Parameters.Add("@mc",SqlDbType.Decimal);mc.Precision=28;mc.Scale=4;mc.Value=line.McAmount;await command.ExecuteNonQueryAsync(ct);
        }
    }
    private static string LineSignature(IEnumerable<FinancialLine> lines)=>JsonSerializer.Serialize(lines.Select(l=>new { l.AccountId,l.CurrencyId,Amount=RoundMoney(l.Amount),McAmount=RoundMoney(l.McAmount),l.Notes }).OrderBy(l=>l.AccountId).ThenBy(l=>l.CurrencyId).ThenBy(l=>l.Amount).ThenBy(l=>l.McAmount).ThenBy(l=>l.Notes,StringComparer.Ordinal),JsonOptions);
    private static async Task<bool> DuplicateJournalAsync(string type,DateOnly date,string notes,IReadOnlyList<FinancialLine> lines,UserContext actor,SqlConnection connection,SqlTransaction transaction,CancellationToken ct)
    {
        var ids=new List<long>();await using(var command=new SqlCommand("SELECT ID FROM dbo.tblEntries WITH(UPDLOCK,HOLDLOCK) WHERE DocType=@type AND CONVERT(date,TheDate)=@date AND ISNULL(Notes,'')=@notes AND UserID=@actor;",connection,transaction))
        {
            command.Parameters.Add("@type",SqlDbType.NVarChar,50).Value=type;command.Parameters.Add("@date",SqlDbType.Date).Value=date.ToDateTime(TimeOnly.MinValue);command.Parameters.Add("@notes",SqlDbType.NVarChar,1500).Value=notes;command.Parameters.Add("@actor",SqlDbType.BigInt).Value=actor.UserId;await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct)) ids.Add(reader.GetInt64(0));
        }
        var signature=LineSignature(lines);foreach(var id in ids) {var prior=await ReadJournalAsync("",type,id,connection,transaction,ct);if(signature==LineSignature(prior.Lines.Select(l=>new FinancialLine(l.AccountId,l.CurrencyId,l.Side=="debit"?-l.Amount:l.Amount,l.McAmount,l.Notes)))) return true;}return false;
    }
    private static Task<int> FinancialHistoryAsync(JournalRecord prior,string action,UserContext actor,SqlConnection connection,SqlTransaction transaction,CancellationToken ct)
    {
        var json=JsonSerializer.Serialize(prior,JsonOptions);if(json.Length>3000) json=json[..3000];
        return ExecuteAsync("INSERT dbo.tblHistory(DocID,OpType,DocType,columnsname,Description,DescriptionNew,TheDate,UserID,EnterTime) VALUES(@id,@action,@type,'API',@prior,'',@date,@actor,@time);",connection,transaction,ct,("@id",prior.Id),("@action",action),("@type",prior.Kind),("@prior",json),("@date",prior.Date.ToDateTime(TimeOnly.MinValue)),("@actor",actor.UserId),("@time",Stamp()));
    }
}
