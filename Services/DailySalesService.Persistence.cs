using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using PetroX.Api.Features.DailySales;
using PetroX.Api.Features.DailySales.Compatibility;
using PetroX.Api.Infrastructure;

namespace PetroX.Api.Services;

public sealed partial class DailySalesService
{
    public async Task<DailySaleDto> CreateAsync(DailySalesWrite request,UserContext user,string key,CancellationToken ct)
    {
        DemandCreate(user);ValidateWrite(request);ValidateVersion(request.DraftVersion);
        return await MutateAsync(key,"daily-sales:create",request,user,async(connection,transaction)=>
        {
            await EventsLockAsync(connection,transaction,ct);await DemandOpenPeriodAsync(connection,transaction,request.Date,ct);ConfirmDate(request,null);
            var value=await ComputeAsync(connection,transaction,request,null,user,true,ct);ConfirmStock(request,value);await ConfirmDuplicateAsync(connection,transaction,request,value,user,ct);await CheckCeilingsAsync(connection,transaction,request,value,user,0,ct);
            var entry=await WriteHeaderAsync(connection,transaction,request,value,user,null,ct);
            await WriteStockAsync(connection,transaction,entry,request,value,ct);await WriteRowsAsync(connection,transaction,entry.DocumentId,value,false,ct);await WriteJournalAsync(connection,transaction,entry.EntryId,entry.DocumentId,request,value,user,ct);
            await LinkAmanatAsync(connection,transaction,entry.EntryId,request,ct);await RefreshPumpReadsAsync(connection,transaction,value.Preview.Rows,ct);
            var result=(await ReadAsync(connection,transaction,entry.EntryId,ct))?.Dto??throw Missing();await HistoryAsync(connection,transaction,user,"إضافة",null,result,ct);return WithPermissions(result,user);
        },ct);
    }
    public async Task<DailySaleDto> EditAsync(long entryId,DailySalesEdit request,UserContext user,string key,CancellationToken ct)
    {
        user.Demand(Form,"buttonX9");ValidateWrite(request);ValidateVersion(request.Version);
        return await MutateAsync(key,"daily-sales:edit:"+entryId,request,user,async(connection,transaction)=>
        {
            if(!request.Confirmed)throw new ApiException(4097,"هل ترغب في تعديل بيانات الفاتورة؟","confirmed",409);
            await EventsLockAsync(connection,transaction,ct);var old=await ReadAsync(connection,transaction,entryId,ct)??throw Missing();DemandVisible(user,old.Dto);DemandSameVersion(request.Version,old.Dto.Version);
            if(!old.Dto.CanEdit)throw new ApiException(4098,old.Dto.BlockedReason.Length>0?old.Dto.BlockedReason:"لا يمكن تعديل هذه الفاتورة.","entryId",409);
            await DemandOldAccountsAsync(connection,transaction,old,user,ct);await DemandOpenPeriodAsync(connection,transaction,old.Dto.Date,ct);if(request.Date!=old.Dto.Date)await DemandOpenPeriodAsync(connection,transaction,request.Date,ct);ConfirmDate(request,old.Dto.Date);
            var value=await ComputeAsync(connection,transaction,request,old,user,true,ct);ConfirmStock(request,value);await CheckCeilingsAsync(connection,transaction,request,value,user,entryId,ct);
            await WriteHeaderAsync(connection,transaction,request,value,user,old.Dto,ct);
            await using(var clear=Command("DELETE FROM dbo.tblStation_EntriesDetails WHERE EntryID=@entry; DELETE FROM dbo.tblEntriesDetails WHERE ParentID=@entry;",connection,transaction)){clear.Parameters.Add("@entry",SqlDbType.BigInt).Value=entryId;await clear.ExecuteNonQueryAsync(ct);}
            await WriteStockAsync(connection,transaction,new(){EntryId=entryId,DocumentId=old.Dto.DocumentId},request,value,ct);await WriteRowsAsync(connection,transaction,old.Dto.DocumentId,value,true,ct);await WriteJournalAsync(connection,transaction,entryId,old.Dto.DocumentId,request,value,user,ct);
            await RefreshPumpReadsAsync(connection,transaction,old.Dto.Rows.Concat(value.Preview.Rows),ct);var result=(await ReadAsync(connection,transaction,entryId,ct))?.Dto??throw Missing();await HistoryAsync(connection,transaction,user,"تعديل",old.Dto,result,ct);return WithPermissions(result,user);
        },ct);
    }
    public async Task<DailySalesDeleted> DeleteAsync(long entryId,DailySalesDelete request,UserContext user,string key,CancellationToken ct)
    {
        user.Demand(Form,"buttonX8");ValidateVersion(request.Version);
        return await MutateAsync(key,"daily-sales:delete:"+entryId,request,user,async(connection,transaction)=>
        {
            if(!request.Confirmed)throw new ApiException(4097,"هل ترغب في إلغاء الفاتورة؟","confirmed",409);
            await EventsLockAsync(connection,transaction,ct);var old=await ReadAsync(connection,transaction,entryId,ct)??throw Missing();DemandVisible(user,old.Dto);DemandSameVersion(request.Version,old.Dto.Version);
            if(!old.Dto.CanDelete)throw new ApiException(4098,old.Dto.BlockedReason,"entryId",409);await DemandOldAccountsAsync(connection,transaction,old,user,ct);await DemandOpenPeriodAsync(connection,transaction,old.Dto.Date,ct);
            if(request.DeleteAmanat)
            {
                await using var guard=Command("SELECT TOP 1 other.ID FROM dbo.tblAmanatSpend other INNER JOIN dbo.tblAmanatSpend mine ON mine.storeEntryID=other.storeEntryID WHERE mine.lastSellEntryID=@entry AND other.lastSellEntryID<>@entry;",connection,transaction);guard.Parameters.Add("@entry",SqlDbType.BigInt).Value=entryId;if(await guard.ExecuteScalarAsync(ct)is not null and not DBNull)throw new ApiException(4098,"بعض سندات الأمانات مرتبطة بصرف آخر؛ اختر الاحتفاظ بسندات الأمانات.","deleteAmanat",409);
                await using var delete=Command("DELETE st FROM dbo.tblAmanatStore st WHERE EXISTS(SELECT 1 FROM dbo.tblAmanatSpend sp WHERE sp.storeEntryID=st.ID AND sp.lastSellEntryID=@entry);",connection,transaction);delete.Parameters.Add("@entry",SqlDbType.BigInt).Value=entryId;await delete.ExecuteNonQueryAsync(ct);
            }
            else {await using var release=Command("UPDATE dbo.tblAmanatSpend SET lastSellEntryID=0 WHERE lastSellEntryID=@entry;",connection,transaction);release.Parameters.Add("@entry",SqlDbType.BigInt).Value=entryId;await release.ExecuteNonQueryAsync(ct);}
            await HistoryAsync(connection,transaction,user,"حذف",old.Dto,null,ct);
            await using(var delete=Command("DELETE FROM dbo.tblEntries WHERE ID=@entry AND DocType=@type;",connection,transaction)){delete.Parameters.Add("@entry",SqlDbType.BigInt).Value=entryId;delete.Parameters.Add("@type",SqlDbType.NVarChar,50).Value=DocumentType;if(await delete.ExecuteNonQueryAsync(ct)!=1)throw Missing();}
            await RefreshPumpReadsAsync(connection,transaction,old.Dto.Rows,ct);return new DailySalesDeleted(entryId,old.Dto.DocumentId);
        },ct);
    }
    private static void DemandSameVersion(string expected,string actual)
    {if(!string.Equals(expected,actual,StringComparison.OrdinalIgnoreCase))throw new ApiException(4094,"تغيرت الفاتورة في تطبيق آخر؛ حدّث بياناتها قبل المتابعة.","version",409);}
    private static async Task DemandOldAccountsAsync(SqlConnection connection,SqlTransaction transaction,Snapshot old,UserContext user,CancellationToken ct)
    {
        var debit=await LookupService.LoadForbiddenAccountIdsAsync(connection,transaction,user,"debit",ct);var credit=await LookupService.LoadForbiddenAccountIdsAsync(connection,transaction,user,"credit",ct);
        if(old.AccountPostings.Any(p=>p.Amount<0&&debit.Contains(p.Account)||p.Amount>0&&credit.Contains(p.Account)))throw new ApiException(4030,"ليس لديك صلاحية تغيير الحسابات المرتبطة بهذه الفاتورة.",null,403);
        if(!string.IsNullOrEmpty(user.PermissionGroupName)&&user.PermissionGroupName!="مدراء النظام")
        {var accounts=await AccountsAsync(connection,transaction,ct);if(accounts.Any(a=>a.ParentNumber=="1211"&&a.Name!=user.FundName&&old.AccountPostings.Any(p=>p.Account==a.Id)))throw new ApiException(4030,"ليس لديك صلاحية تغيير هذا الصندوق.",null,403);}
    }
    private static async Task EventsLockAsync(SqlConnection connection,SqlTransaction transaction,CancellationToken ct)
    {await using var command=Command("DECLARE @result int;EXEC @result=sys.sp_getapplock @Resource=N'Station_System.TankDailySales.events',@LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=30000;SELECT @result;",connection,transaction);if(Convert.ToInt32(await command.ExecuteScalarAsync(ct))<0)throw new ApiException(4096,"توجد عملية بيع أو ربط استهلاك قيد التنفيذ؛ أعد المحاولة بالمعرف نفسه.",null,409);}
    private async Task<T> MutateAsync<T>(string key,string action,object request,UserContext user,Func<SqlConnection,SqlTransaction,Task<T>> execute,CancellationToken ct)
    {
        if(!Guid.TryParse(key,out var uuid))throw new ApiException(4000,"معرف طلب UUID مطلوب لمنع تكرار العملية.","idempotencyKey");key=uuid.ToString("D");
        var canonical=JsonSerializer.SerializeToNode(request,request.GetType(),Json)!.AsObject();
        foreach(var confirmation in new[]{"confirmDifferentDate","confirmInsufficientStock","confirmDuplicate","confirmCreditLimit","confirmed"})canonical.Remove(confirmation);
        var hash=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(canonical,Json));
        await using var connection=await db.OpenAsync(ct);await using var transaction=(SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        try
        {
            await using(var command=Command("DECLARE @result int;EXEC @result=sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;SELECT @result;",connection,transaction)){command.Parameters.Add("@resource",SqlDbType.NVarChar,255).Value=$"petrox-api:{user.UserId}:{key}";if(Convert.ToInt32(await command.ExecuteScalarAsync(ct))<0)throw new ApiException(4096,"الطلب نفسه قيد التنفيذ؛ أعد المحاولة بمعرف الطلب نفسه.",null,409);}
            await using(var command=Command("SELECT RequestHash,Action,ResponseJson FROM petrox_api.Requests WITH(UPDLOCK,HOLDLOCK) WHERE UserId=@user AND RequestKey=@key;",connection,transaction))
            {
                command.Parameters.Add("@user",SqlDbType.BigInt).Value=user.UserId;command.Parameters.Add("@key",SqlDbType.VarChar,64).Value=key;await using var reader=await command.ExecuteReaderAsync(ct);
                if(await reader.ReadAsync(ct)){if(!CryptographicOperations.FixedTimeEquals((byte[])reader["RequestHash"],hash)||Text(reader["Action"])!=action)throw new ApiException(4093,"استُخدم معرف الطلب لعملية أو بيانات مختلفة.","idempotencyKey",409);var result=JsonSerializer.Deserialize<T>(Text(reader["ResponseJson"]),Json)!;await reader.DisposeAsync();await transaction.CommitAsync(CancellationToken.None);return result;}
            }
            var ceilingState=await AccountCeilingGuard.BeginAsync(connection,transaction,action,ct);
            var outcome=await execute(connection,transaction);
            await AccountCeilingGuard.ValidateAsync(ceilingState,request,user,connection,transaction,ct);
            await using(var command=Command("INSERT petrox_api.Requests(UserId,RequestKey,RequestHash,Action,ResponseJson,CreatedAt) VALUES(@user,@key,@hash,@action,@json,SYSUTCDATETIME());",connection,transaction))
            {command.Parameters.Add("@user",SqlDbType.BigInt).Value=user.UserId;command.Parameters.Add("@key",SqlDbType.VarChar,64).Value=key;command.Parameters.Add("@hash",SqlDbType.Binary,32).Value=hash;command.Parameters.Add("@action",SqlDbType.VarChar,100).Value=action;command.Parameters.Add("@json",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(outcome,Json);await command.ExecuteNonQueryAsync(ct);}
            await transaction.CommitAsync(CancellationToken.None);return outcome;
        }
        catch(SqlException error)when(error.Number==50000&&(error.Message.Contains("لا يمكن")||error.Message.Contains("تعذر"))){throw new ApiException(4098,error.Message.Length<=2000?error.Message:error.Message[..2000],"rows",409);}
    }
    public async Task<DailySalesRequestState> RequestStateAsync(string key,UserContext user,CancellationToken ct)
    {
        user.Demand(Form);if(!Guid.TryParse(key,out var uuid))throw new ApiException(4000,"معرف الطلب غير صالح.","key");key=uuid.ToString("D");await using var connection=await db.OpenAsync(ct);await using var transaction=(SqlTransaction)await connection.BeginTransactionAsync(ct);
        await using(var command=Command("DECLARE @result int;EXEC @result=sys.sp_getapplock @Resource=@resource,@LockMode='Shared',@LockOwner='Transaction',@LockTimeout=0;SELECT @result;",connection,transaction)){command.Parameters.Add("@resource",SqlDbType.NVarChar,255).Value=$"petrox-api:{user.UserId}:{key}";if(Convert.ToInt32(await command.ExecuteScalarAsync(ct))<0)return new("pending");}
        DailySalesRequestState state;await using(var command=Command("SELECT Action,ResponseJson FROM petrox_api.Requests WHERE UserId=@user AND RequestKey=@key;",connection,transaction)){command.Parameters.Add("@user",SqlDbType.BigInt).Value=user.UserId;command.Parameters.Add("@key",SqlDbType.VarChar,64).Value=key;await using var reader=await command.ExecuteReaderAsync(ct);if(!await reader.ReadAsync(ct))state=new("not_found");else{if(!Text(reader["Action"]).StartsWith("daily-sales:",StringComparison.Ordinal))throw new ApiException(4093,"هذا المعرف يخص عملية مختلفة.","key",409);state=new("completed",JsonSerializer.Deserialize<JsonElement>(Text(reader["ResponseJson"]),Json));}}
        await transaction.CommitAsync(ct);return state;
    }
    private static string PaymentMethod(DailySalesPaymentPlan plan)=>plan.Lines.Select(l=>l.Kind).Distinct().Count()>1?"تدفيع متعدد":plan.Lines.Count==0?"تسوية فرق":plan.Lines[0].Kind switch{DailySalesPaymentKind.Bank=>"محافظ وبنوك",DailySalesPaymentKind.Credit=>"آجل من حساب",_=>"نقــــــــداً"};
    private static void HeaderParameters(SqlCommand command,DailySalesWrite request,Computed value,UserContext user)
    {
        command.Parameters.Add("@date",SqlDbType.Date).Value=request.Date.ToDateTime(TimeOnly.MinValue);command.Parameters.Add("@notes",SqlDbType.NVarChar,-1).Value=request.Notes;command.Parameters.Add("@user",SqlDbType.BigInt).Value=user.UserId;command.Parameters.Add("@stamp",SqlDbType.VarChar,25).Value=DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff",CultureInfo.InvariantCulture);command.Parameters.Add("@year",SqlDbType.VarChar,50).Value=request.Date.Year.ToString(CultureInfo.InvariantCulture);command.Parameters.Add("@currency",SqlDbType.BigInt).Value=request.CurrencyId;command.Parameters.Add("@time",SqlDbType.BigInt).Value=request.WorkTimeId;command.Parameters.Add("@paymentType",SqlDbType.NVarChar,50).Value=PaymentMethod(value.Plan);command.Parameters.Add("@account",SqlDbType.BigInt).Value=value.Plan.Lines.FirstOrDefault()?.AccountId??value.Plan.DifferenceAccountId!.Value;command.Parameters.Add("@difference",SqlDbType.BigInt).Value=value.Plan.DifferenceAccountId??value.Plan.Lines.First().AccountId;Decimal(command,"@total",value.Preview.BillTotal);Decimal(command,"@paid",value.Preview.PayAmount);Decimal(command,"@remaining",value.Preview.Remaining);
    }
    private static async Task<DailySaleDto> WriteHeaderAsync(SqlConnection connection,SqlTransaction transaction,DailySalesWrite request,Computed value,UserContext user,DailySaleDto? old,CancellationToken ct)
    {
        var sql=old==null?"""
            INSERT dbo.tblEntries(EntryNumber,DocNumber,DocType,DocID,TheDate,Notes,UserID,Debited,Prints,EnterTime,TheYear) VALUES(0,0,@type,0,@date,@notes,@user,1,'0',@stamp,@year);
            DECLARE @entry bigint;SET @entry=SCOPE_IDENTITY();
            INSERT dbo.tblStation_Entries(entryID,billTotal,payAmount,PaidAmount,currencyID,pushType,pushAccountID,note,deffAccountID,thetimeID) VALUES(@entry,CONVERT(float,@total),CONVERT(float,@paid),CONVERT(float,@remaining),@currency,@paymentType,@account,@notes,@difference,@time);
            DECLARE @document bigint;SET @document=SCOPE_IDENTITY();UPDATE dbo.tblEntries SET EntryNumber=@document,DocNumber=@document,DocID=@document WHERE ID=@entry;SELECT @entry,@document;
            """:"""
            UPDATE dbo.tblEntries SET TheDate=@date,Notes=@notes,UserID=@user,EnterTime=@stamp,TheYear=@year WHERE ID=@entry AND DocType=@type;
            UPDATE dbo.tblStation_Entries SET billTotal=CONVERT(float,@total),payAmount=CONVERT(float,@paid),PaidAmount=CONVERT(float,@remaining),currencyID=@currency,pushType=@paymentType,pushAccountID=@account,note=@notes,deffAccountID=@difference,thetimeID=@time WHERE ID=@document AND entryID=@entry;
            SELECT @entry,@document;
            """;
        await using var command=Command(sql,connection,transaction);HeaderParameters(command,request,value,user);command.Parameters.Add("@type",SqlDbType.NVarChar,50).Value=DocumentType;if(old!=null){command.Parameters.Add("@entry",SqlDbType.BigInt).Value=old.EntryId;command.Parameters.Add("@document",SqlDbType.BigInt).Value=old.DocumentId;}await using var reader=await command.ExecuteReaderAsync(ct);await reader.ReadAsync(ct);return new(){EntryId=Long(reader[0]),DocumentId=Long(reader[1])};
    }
    private static Task WriteStockAsync(SqlConnection connection,SqlTransaction transaction,DailySaleDto header,DailySalesWrite request,Computed value,CancellationToken ct)
        => PetroX.Api.Features.StationBackend.StationDailyPosting.WriteStockAsync(connection,transaction,header.EntryId,value.Preview.Rows,ct);
    private static Task WriteRowsAsync(SqlConnection connection,SqlTransaction transaction,long document,Computed value,bool edit,CancellationToken ct)
        => PetroX.Api.Features.StationBackend.StationDailyPosting.WriteRowsAsync(connection,transaction,document,value.Preview.Rows,edit,ct);
    private static async Task WriteJournalAsync(SqlConnection connection,SqlTransaction transaction,long entry,long document,DailySalesWrite request,Computed value,UserContext user,CancellationToken ct)
    {
        var postings=new List<(long Account,decimal Amount,string Note)>();
        var salesAccount=await Infrastructure.Backend.PostingAccountResolver.ResolveAsync(connection,transaction,Infrastructure.Backend.PostingAccountRole.Sales,ct);
        if(value.Preview.CostTotal!=0)
        {
            var inventoryAsset=await Infrastructure.Backend.PostingAccountResolver.ResolveAsync(connection,transaction,Infrastructure.Backend.PostingAccountRole.InventoryAsset,ct);
            var costExpense=await Infrastructure.Backend.PostingAccountResolver.ResolveAsync(connection,transaction,Infrastructure.Backend.PostingAccountRole.CostOfSales,ct);
            postings.Add((inventoryAsset,value.Preview.CostTotal,"مقابل تكلفة فاتورة بيع رقم "+document+request.Notes));postings.Add((costExpense,-value.Preview.CostTotal,"مقابل تكلفة فاتورة بيع رقم "+document+request.Notes));
        }
        postings.Add((salesAccount,value.Preview.BillTotal,"مقابل فاتورة بيع رقم "+document+request.Notes));
        foreach(var posting in value.Plan.GetAccountingPostings()){var prefix=posting.IsDifference?DailySalesPaymentJournal.DifferencePrefix:posting.Kind switch{DailySalesPaymentKind.Cash=>DailySalesPaymentJournal.CashPrefix,DailySalesPaymentKind.Bank=>DailySalesPaymentJournal.BankPrefix,_=>DailySalesPaymentJournal.CreditPrefix};postings.Add((posting.AccountId,posting.Amount,prefix+document+" "+(posting.IsDifference?request.Notes:DailySalesPaymentJournal.MergeNotes(request.Notes,posting.Note))));}
        foreach(var posting in postings)
        {
            await using var command=Command("INSERT dbo.tblEntriesDetails(ParentID,Amount,CurrencyID,MCAmount,AccountID,Notes,CostCenterID,UserID,EnterTime) VALUES(@entry,CONVERT(float,@amount),@currency,CONVERT(float,@amount)*CONVERT(float,@rate),@account,@notes,0,@user,@stamp);",connection,transaction);command.Parameters.Add("@entry",SqlDbType.BigInt).Value=entry;command.Parameters.Add("@currency",SqlDbType.BigInt).Value=request.CurrencyId;command.Parameters.Add("@account",SqlDbType.BigInt).Value=posting.Account;command.Parameters.Add("@notes",SqlDbType.NVarChar,-1).Value=posting.Note;command.Parameters.Add("@user",SqlDbType.BigInt).Value=user.UserId;command.Parameters.Add("@stamp",SqlDbType.VarChar,25).Value=DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff",CultureInfo.InvariantCulture);Decimal(command,"@amount",posting.Amount);command.Parameters.Add("@rate",SqlDbType.Float).Value=(double)value.Rate;await command.ExecuteNonQueryAsync(ct);
        }
    }
    private static async Task LinkAmanatAsync(SqlConnection connection,SqlTransaction transaction,long entry,DailySalesWrite request,CancellationToken ct)
    {
        foreach(var row in request.Rows)
        {await using var command=Command("UPDATE sp SET lastSellEntryID=@entry FROM dbo.tblAmanatSpend sp INNER JOIN dbo.tblAmanatStore st ON st.ID=sp.storeEntryID WHERE sp.lastSellEntryID=0 AND st.thedate>=@date AND st.thedate<DATEADD(day,1,@date) AND sp.pumpID=@pump AND st.materialID=@material;",connection,transaction);command.Parameters.Add("@entry",SqlDbType.BigInt).Value=entry;command.Parameters.Add("@date",SqlDbType.Date).Value=request.Date.ToDateTime(TimeOnly.MinValue);command.Parameters.Add("@pump",SqlDbType.BigInt).Value=row.PumpId;command.Parameters.Add("@material",SqlDbType.BigInt).Value=row.MaterialId;await command.ExecuteNonQueryAsync(ct);}
    }
    private static Task RefreshPumpReadsAsync(SqlConnection connection,SqlTransaction transaction,IEnumerable<DailySalesRow> rows,CancellationToken ct)
        => PetroX.Api.Features.StationBackend.StationDailyPosting.RefreshPumpReadsAsync(connection,transaction,rows,ct);
    private static async Task HistoryAsync(SqlConnection connection,SqlTransaction transaction,UserContext user,string action,DailySaleDto? old,DailySaleDto? next,CancellationToken ct)
    {
        var sale=next??old!;string Describe(DailySaleDto? value){if(value==null)return"";var text=string.Join("$",value.DocumentId,value.Date.ToString("dd/MM/yyyy"),value.BillTotalText,value.PayAmountText,value.RemainingText,value.CurrencyName,value.PaymentMethod,value.AccountName,value.Notes,value.WorkTimeName,value.EntryId);return text.Length<=3000?text:text[..2997]+"...";}
        await using var command=Command("INSERT dbo.tblHistory(DocID,OpType,DocType,columnsname,Description,DescriptionNew,TheDate,UserID,EnterTime) VALUES(@doc,@action,@type,@columns,@old,@new,@date,@user,@stamp);",connection,transaction);command.Parameters.Add("@doc",SqlDbType.BigInt).Value=sale.DocumentId;command.Parameters.Add("@action",SqlDbType.NVarChar,50).Value=action;command.Parameters.Add("@type",SqlDbType.NVarChar,50).Value=DocumentType;command.Parameters.Add("@columns",SqlDbType.NVarChar,3000).Value="رقم الفاتورة$التاريخ$قيمة الفاتورة$المدفوع$المتبقي$العملة$طريقة الدفع$الحساب$ملاحظات$الوردية$رقم العملية";command.Parameters.Add("@old",SqlDbType.NVarChar,3000).Value=Describe(old??next);command.Parameters.Add("@new",SqlDbType.NVarChar,3000).Value=action=="تعديل"?Describe(next):"";command.Parameters.Add("@date",SqlDbType.Date).Value=sale.Date.ToDateTime(TimeOnly.MinValue);command.Parameters.Add("@user",SqlDbType.BigInt).Value=user.UserId;command.Parameters.Add("@stamp",SqlDbType.VarChar,30).Value=DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss",CultureInfo.InvariantCulture);await command.ExecuteNonQueryAsync(ct);
    }
}

