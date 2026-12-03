using System.Data;
using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;

namespace PetroX.Api.Features.AccountingBackend;

public sealed partial class AccountingService
{
    private const string FundDocumentType="جرد الصندوق";
    private static void ValidateFund(FundInventoryWrite request)
    {
        FinancialDate(request.Date);FinancialNotes(request.Notes);BackendSql.PositiveId(request.FundAccountId,"fundAccountId");BackendSql.PositiveId(request.CounterpartAccountId,"counterpartAccountId");BackendSql.PositiveId(request.CurrencyId,"currencyId");
        if(request.FundAccountId==request.CounterpartAccountId||request.CountedAmount<0||request.CountedAmount>1_000_000_000_000m||RoundMoney(request.CountedAmount)!=request.CountedAmount) throw new ApiException(4000,"أدخل مبلغ جرد غير سالب حتى أربع منازل واختر حساب جرد مختلفاً عن الصندوق.","countedAmount");
    }
    private static async Task<(FundInventoryPreview Preview,List<FinancialLine> Lines)> BuildFundAsync(FundInventoryWrite request,long excludedEntry,UserContext actor,SqlConnection connection,SqlTransaction transaction,CancellationToken ct)
    {
        await PrepareFinancialLinesAsync([new(request.FundAccountId,request.CurrencyId,1,"debit"),new(request.CounterpartAccountId,request.CurrencyId,1,"credit")],actor,connection,transaction,ct);
        if(Convert.ToInt64(await ScalarAsync("SELECT COUNT(*) FROM dbo.tblAccounts WHERE ID=@id AND AccountType=N'فرعي' AND AccountNumber LIKE '1211%';",connection,transaction,ct,("@id",request.FundAccountId)))!=1) throw new ApiException(4000,"اختر حساب صندوق فرعياً.","fundAccountId");
        var name=Convert.ToString(await ScalarAsync("SELECT AccountName FROM dbo.tblAccounts WHERE ID=@id;",connection,transaction,ct,("@id",request.FundAccountId)))??"";
        if(actor.PermissionGroupId!=1&&name!=actor.FundName) throw new ApiException(4030,"ليس لديك صلاحية جرد هذا الصندوق.","fundAccountId",403);
        var signed=RoundMoney(BackendSql.Amount(await ScalarAsync("SELECT COALESCE(SUM(d.Amount),0) FROM dbo.tblEntriesDetails d WITH(HOLDLOCK) JOIN dbo.tblEntries e WITH(HOLDLOCK) ON e.ID=d.ParentID WHERE d.AccountID=@account AND d.CurrencyID=@currency AND d.ParentID<>@excluded AND e.Debited=1 AND e.TheDate<DATEADD(day,1,@date);",connection,transaction,ct,("@account",request.FundAccountId),("@currency",request.CurrencyId),("@excluded",excludedEntry),("@date",request.Date.ToDateTime(TimeOnly.MinValue)))));
        var rate=BackendSql.Amount(await ScalarAsync("SELECT ExchangePrice FROM dbo.tblCurrencies WITH(HOLDLOCK) WHERE ID=@id;",connection,transaction,ct,("@id",request.CurrencyId)));
        var system=-signed;var difference=RoundMoney(request.CountedAmount-system);var lines=new List<FinancialLine>();
        if(difference!=0)
        {
            var checkedLines=await PrepareFinancialLinesAsync([new(request.FundAccountId,request.CurrencyId,Math.Abs(difference),difference>0?"debit":"credit",rate,request.Notes),new(request.CounterpartAccountId,request.CurrencyId,Math.Abs(difference),difference>0?"credit":"debit",rate,request.Notes)],actor,connection,transaction,ct);lines.AddRange(checkedLines);
        }
        return (new(system,request.CountedAmount,difference,SnapshotVersion(new{request.Date,request.FundAccountId,request.CounterpartAccountId,request.CurrencyId,system,rate})),lines);
    }
    public async Task<FundInventoryPreview> PreviewFundAsync(FundInventoryWrite request,long? entryId,UserContext actor,CancellationToken ct=default)
    {
        actor.Demand("frm_Document_inventory");ValidateFund(request);await using var connection=await db.OpenAsync(ct);await using var transaction=(SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        if(entryId.HasValue) {var prior=await ReadFundAsync(entryId.Value,connection,transaction,ct);DemandJournalVisible(actor,prior.Journal);}
        var result=await BuildFundAsync(request,entryId??0,actor,connection,transaction,ct);await transaction.RollbackAsync(ct);return result.Preview;
    }
    private static async Task<FundInventoryRecord> ReadFundAsync(long id,SqlConnection connection,SqlTransaction? transaction,CancellationToken ct)
    {
        var journal=await ReadJournalAsync("fund-inventory",FundDocumentType,id,connection,transaction,ct);
        await using var command=new SqlCommand("SELECT * FROM dbo.tblFundsInventory"+(transaction is null?"":" WITH(UPDLOCK,HOLDLOCK)")+" WHERE EntryID=@id ORDER BY ID;",connection,transaction);command.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
        await using var reader=await command.ExecuteReaderAsync(ct);if(!await reader.ReadAsync(ct)) throw new ApiException(4040,"تفاصيل جرد الصندوق غير موجودة.","id",404);var raw=new object[reader.FieldCount];reader.GetValues(raw);
        var row=new FundInventoryRecord(BackendSql.Id(reader["ID"]),id,journal.Date,BackendSql.Id(reader["FundAccountID"]),BackendSql.Id(reader["InventoryAccountID"]),BackendSql.Id(reader["CurrencyID"]),-BackendSql.Amount(reader["Amount"]),BackendSql.Amount(reader["Inventory"]),BackendSql.Amount(reader["Difference"]),BackendSql.Text(reader["Notes"]),SnapshotVersion(new{raw,journal.Version}),journal);
        if(await reader.ReadAsync(ct)) throw new ApiException(4094,"تفاصيل الجرد مكررة؛ يلزم تصحيح البيانات.","id",409);return row;
    }
    public async Task<FundInventoryRecord> GetFundAsync(long id,UserContext actor,CancellationToken ct=default)
    {
        actor.Demand("frm_Document_inventory");await using var connection=await db.OpenAsync(ct);var row=await ReadFundAsync(id,connection,null,ct);DemandJournalVisible(actor,row.Journal);return row;
    }
    public async Task<FundInventoryPage> ListFundsAsync(UserContext actor,DateOnly? from,DateOnly? to,int page,int pageSize,CancellationToken ct=default)
    {
        actor.Demand("frm_Document_inventory");if(page<1||pageSize<1||pageSize>100||from>to) throw new ApiException(4000,"خيارات العرض غير صحيحة.","page");await using var connection=await db.OpenAsync(ct);var ids=new List<long>();long total;
        const string filter="FROM dbo.tblEntries e JOIN dbo.tblFundsInventory d ON d.EntryID=e.ID WHERE e.DocType=@type AND (@from IS NULL OR e.TheDate>=@from) AND (@to IS NULL OR e.TheDate<DATEADD(day,1,@to)) AND (@all=1 OR e.UserID=@actor)";
        await using(var command=new SqlCommand("SELECT COUNT_BIG(*) "+filter+"; SELECT paged.ID FROM (SELECT e.ID,ROW_NUMBER() OVER(ORDER BY CAST(e.TheDate AS date),e.DocNumber,e.ID) AS RowNumber "+filter+") paged WHERE paged.RowNumber>@skip AND paged.RowNumber<=CONVERT(bigint,@skip)+@take ORDER BY paged.RowNumber;",connection))
        {
            command.Parameters.Add("@type",SqlDbType.NVarChar,50).Value=FundDocumentType;command.Parameters.Add("@from",SqlDbType.Date).Value=from?.ToDateTime(TimeOnly.MinValue)??(object)DBNull.Value;command.Parameters.Add("@to",SqlDbType.Date).Value=to?.ToDateTime(TimeOnly.MinValue)??(object)DBNull.Value;command.Parameters.Add("@all",SqlDbType.Bit).Value=SeeOtherUsers(actor);command.Parameters.Add("@actor",SqlDbType.BigInt).Value=actor.UserId;command.Parameters.Add("@skip",SqlDbType.Int).Value=checked((page-1)*pageSize);command.Parameters.Add("@take",SqlDbType.Int).Value=pageSize;
            await using var reader=await command.ExecuteReaderAsync(ct);await reader.ReadAsync(ct);total=reader.GetInt64(0);await reader.NextResultAsync(ct);while(await reader.ReadAsync(ct)) ids.Add(reader.GetInt64(0));
        }
        var rows=new List<FundInventoryRecord>();foreach(var id in ids) rows.Add(await ReadFundAsync(id,connection,null,ct));return new(page,pageSize,total,rows);
    }
    public Task<FundInventoryRecord> SaveFundAsync(long? id,FundInventoryWrite request,UserContext actor,string requestKey,CancellationToken ct=default)
    {
        actor.Demand("frm_Document_inventory",id.HasValue?"btn_update":"btn_add");ValidateFund(request);if(id.HasValue&&!request.Confirm) throw new ApiException(4090,"يجب تأكيد التعديل.","confirm",409);if(request.Date!=DateOnly.FromDateTime(DateTime.Now)&&!request.ConfirmDate) throw new ApiException(4092,"أكد استخدام تاريخ مختلف.","confirmDate",409);
        return writes.ExecuteAsync(actor,"accounting:fund-inventory:"+(id.HasValue?"edit:":"create:")+id,requestKey,request,async(connection,transaction,token)=>
        {
            await OpenFinancialPeriodAsync(connection,transaction,request.Date,token);FundInventoryRecord? current=null;
            if(id.HasValue) {current=await ReadFundAsync(id.Value,connection,transaction,token);DemandJournalVisible(actor,current.Journal);BackendSql.DemandVersion(request.Version,current.Version);await OpenFinancialPeriodAsync(connection,transaction,current.Date,token);if(current.Journal.Posted) throw new ApiException(4094,"ألغ الترحيل قبل تعديل الجرد.","id",409);}
            var prepared=await BuildFundAsync(request,id??0,actor,connection,transaction,token);BackendSql.DemandVersion(request.BalanceVersion,prepared.Preview.BalanceVersion);
            if(!id.HasValue&&!request.ConfirmDuplicate&&await DuplicateJournalAsync(FundDocumentType,request.Date,request.Notes,prepared.Lines,actor,connection,transaction,token)) throw new ApiException(4099,"يوجد جرد متشابه؛ راجعه أو أكد الإضافة المقصودة.","confirmDuplicate",409);
            long saved=id??await InsertFinancialEntryAsync(FundDocumentType,request.Date,request.Notes,false,actor,connection,transaction,token);
            if(id.HasValue) {await FinancialHistoryAsync(current!.Journal,"تعديل",actor,connection,transaction,token);await ExecuteAsync("UPDATE dbo.tblEntries SET TheDate=@date,Notes=@notes,UserID=@actor,EnterTime=@time,TheYear=@year WHERE ID=@id; DELETE dbo.tblEntriesDetails WHERE ParentID=@id;",connection,transaction,token,("@date",request.Date.ToDateTime(TimeOnly.MinValue)),("@notes",request.Notes),("@actor",actor.UserId),("@time",Stamp()),("@year",request.Date.Year.ToString()),("@id",saved));}
            var sql=id.HasValue?"UPDATE dbo.tblFundsInventory SET TheDate=@date,FundAccountID=@fund,InventoryAccountID=@counterpart,CurrencyID=@currency,Amount=@system,Inventory=@counted,Difference=@difference,Notes=@notes,UserID=@actor,EnterTime=@time,TheYear=@year WHERE EntryID=@id;":"INSERT dbo.tblFundsInventory(TheNumber,TheDate,FundAccountID,CurrencyID,Amount,Inventory,Difference,Notes,UserID,EnterTime,EntryID,InventoryAccountID,TheYear) VALUES(@id,@date,@fund,@currency,@system,@counted,@difference,@notes,@actor,@time,@id,@counterpart,@year);";
            await ExecuteAsync(sql,connection,transaction,token,("@id",saved),("@date",request.Date.ToDateTime(TimeOnly.MinValue)),("@fund",request.FundAccountId),("@counterpart",request.CounterpartAccountId),("@currency",request.CurrencyId),("@system",-prepared.Preview.SystemAmount),("@counted",request.CountedAmount),("@difference",prepared.Preview.Difference),("@notes",request.Notes),("@actor",actor.UserId),("@time",Stamp()),("@year",request.Date.Year));
            await InsertFinancialLinesAsync(saved,prepared.Lines,actor,connection,transaction,token);return await ReadFundAsync(saved,connection,transaction,token);
        },["reports"],ct);
    }
    public Task<FundInventoryRecord> SetFundPostedAsync(long id,bool posted,JournalStateRequest request,UserContext actor,string requestKey,CancellationToken ct=default)
    {
        actor.Demand("frm_Document_inventory",posted?"tbn_send":"btn_unSend");if(!request.Confirm) throw new ApiException(4090,"يجب تأكيد تغيير الترحيل.","confirm",409);
        return writes.ExecuteAsync(actor,"accounting:fund-inventory:"+(posted?"post:":"unpost:")+id,requestKey,request,async(connection,transaction,token)=>
        {
            await BackendWriteRunner.LockAsync(connection,transaction,"Station_System.TankDailySales.events",token);var current=await ReadFundAsync(id,connection,transaction,token);DemandJournalVisible(actor,current.Journal);BackendSql.DemandVersion(request.Version,current.Version);await OpenFinancialPeriodAsync(connection,transaction,current.Date,token);if(current.Journal.Posted==posted) throw new ApiException(4094,"الجرد في الحالة المطلوبة مسبقاً.","id",409);
            if(posted)
            {
                var prepared=await BuildFundAsync(new(current.Date,current.FundAccountId,current.CounterpartAccountId,current.CurrencyId,current.CountedAmount,current.Notes),id,actor,connection,transaction,token);
                if(prepared.Preview.SystemAmount!=RoundMoney(current.SystemAmount)||prepared.Preview.Difference!=RoundMoney(current.Difference)) throw new ApiException(4093,"تغير رصيد الصندوق منذ الجرد؛ أعد معاينة وتعديل الجرد قبل الترحيل.","balanceVersion",409);
                if(current.Journal.Balance!=0) throw new ApiException(4000,"قيد الجرد غير متوازن.","id");await DemandFinancialCeilingsAsync(prepared.Lines,id,actor,request.ConfirmCreditLimit,connection,transaction,token);
            }
            await FinancialHistoryAsync(current.Journal,posted?"ترحيل":"إلغاء الترحيل",actor,connection,transaction,token);await ExecuteAsync("UPDATE dbo.tblEntries SET Debited=@posted,UserID=@actor,EnterTime=@time WHERE ID=@id;",connection,transaction,token,("@posted",posted?1:0),("@actor",actor.UserId),("@time",Stamp()),("@id",id));return await ReadFundAsync(id,connection,transaction,token);
        },["reports"],ct);
    }
    public Task<JournalDeleted> DeleteFundAsync(long id,AccountingDeleteRequest request,UserContext actor,string requestKey,CancellationToken ct=default)
    {
        actor.Demand("frm_Document_inventory","btn_delete");if(!request.Confirm) throw new ApiException(4090,"يجب تأكيد الحذف.","confirm",409);
        return writes.ExecuteAsync(actor,"accounting:fund-inventory:delete:"+id,requestKey,request,async(connection,transaction,token)=>
        {
            await BackendWriteRunner.LockAsync(connection,transaction,"Station_System.TankDailySales.events",token);var current=await ReadFundAsync(id,connection,transaction,token);DemandJournalVisible(actor,current.Journal);BackendSql.DemandVersion(request.Version,current.Version);await OpenFinancialPeriodAsync(connection,transaction,current.Date,token);if(current.Journal.Posted) throw new ApiException(4094,"ألغ الترحيل قبل حذف الجرد.","id",409);await FinancialHistoryAsync(current.Journal,"حذف",actor,connection,transaction,token);await ExecuteAsync("DELETE dbo.tblFundsInventory WHERE EntryID=@id; DELETE dbo.tblEntriesDetails WHERE ParentID=@id; DELETE dbo.tblEntries WHERE ID=@id;",connection,transaction,token,("@id",id));return new JournalDeleted(id,true);
        },["reports"],ct);
    }
}
