using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;

namespace PetroX.Api.Features.AccountingBackend;

public sealed partial class AccountingService
{
    private static (string Type,string Form,string Table,string Root,long DefaultDifference) TradeKind(string kind)=>kind switch {"buy"=>("شراء العملات","frmBuyCurrencies","tblBuyCurrencies","4123",90),"sell"=>("بيع العملات","frmSellCurrencies","tblSellCurrencies","4124",91),_=>throw new ApiException(4040,"نوع عملية العملة غير موجود.","kind",404)};
    private static void ValidateTrade(CurrencyTradeWrite request)
    {
        FinancialDate(request.Date);FinancialNotes(request.Notes);FinancialNotes(request.CashCustomerName,"cashCustomerName");BackendSql.PositiveId(request.AccountId,"accountId");BackendSql.PositiveId(request.SourceCurrencyId,"sourceCurrencyId");BackendSql.PositiveId(request.TargetCurrencyId,"targetCurrencyId");BackendSql.PositiveAmount(request.SourceAmount,"sourceAmount",1_000_000_000_000m);
        if(request.SourceCurrencyId==request.TargetCurrencyId||request.Price<=0||request.Price>1_000_000_000_000m||decimal.Round(request.Price,8)!=request.Price||request.CashCustomerName.Length>150) throw new ApiException(4000,"اختر عملتين مختلفتين وسعراً صحيحاً بحد أقصى ثماني منازل.","price");
    }
    private static async Task<(List<FinancialLine> Lines,CurrencyTradePreview Preview)> BuildTradeAsync(string kind,CurrencyTradeWrite request,UserContext actor,SqlConnection connection,SqlTransaction transaction,CancellationToken ct)
    {
        var spec=TradeKind(kind);var rates=new Dictionary<long,(decimal Rate,decimal Min,decimal Max)>();
        await using(var command=new SqlCommand("SELECT ID,ExchangePrice,MinPrice,MaxPrice FROM dbo.tblCurrencies WITH(HOLDLOCK) WHERE ID IN(@source,@target);",connection,transaction))
        {
            command.Parameters.Add("@source",SqlDbType.BigInt).Value=request.SourceCurrencyId;command.Parameters.Add("@target",SqlDbType.BigInt).Value=request.TargetCurrencyId;
            await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct)) rates[Convert.ToInt64(reader[0])]=(BackendSql.Amount(reader[1]),BackendSql.Amount(reader[2]),BackendSql.Amount(reader[3]));
        }
        if(!rates.TryGetValue(request.SourceCurrencyId,out var source)||!rates.TryGetValue(request.TargetCurrencyId,out var target)||source.Rate<=0||target.Rate<=0||source.Min<=0||source.Max<source.Min) throw new ApiException(4000,"تهيئة أسعار العملات غير صالحة.","sourceCurrencyId");
        if(request.Price<source.Min/target.Rate||request.Price>source.Max/target.Rate) throw new ApiException(4000,"السعر لا يقع بين أدنى وأعلى سعر للعملة مقابل عملة القيمة.","price");
        decimal targetAmount;try { targetAmount=RoundMoney(request.SourceAmount*request.Price); }catch(OverflowException) {throw new ApiException(4000,"القيمة خارج حدود النظام.","price");}BackendSql.PositiveAmount(targetAmount,"targetAmount",1_000_000_000_000m);
        var branch=Convert.ToInt64(await ScalarAsync("SELECT COALESCE(UserGroupID,0) FROM dbo.tblUsers WHERE ID=@id;",connection,transaction,ct,("@id",actor.UserId)));
        var configured=await ScalarAsync("SELECT MIN(accountId) FROM dbo.tbl_Accounts_permessions WHERE groupId=@branch AND fathernumber=@root;",connection,transaction,ct,("@branch",branch),("@root",spec.Root));
        var differenceAccount=configured is null or DBNull?spec.DefaultDifference:Convert.ToInt64(configured);
        if(request.DifferenceAccountId!=0&&request.DifferenceAccountId!=differenceAccount) throw new ApiException(4000,"حساب الفارق يجب أن يطابق حساب الفارق المهيأ للفرع.","differenceAccountId");
        if(request.AccountId==differenceAccount) throw new ApiException(4000,"حساب العملية لا يمكن أن يكون حساب فارق العملة.","accountId");
        var lines=await PrepareFinancialLinesAsync([new(request.AccountId,request.SourceCurrencyId,request.SourceAmount,kind=="buy"?"debit":"credit",source.Rate,request.Notes),new(request.AccountId,request.TargetCurrencyId,targetAmount,kind=="buy"?"credit":"debit",target.Rate,request.Notes)],actor,connection,transaction,ct);
        var difference=-lines.Sum(l=>l.McAmount);
        if(difference!=0)
        {
            if(Convert.ToInt64(await ScalarAsync("SELECT COUNT(*) FROM dbo.tblAccounts WHERE ID=@id AND AccountType=N'فرعي' AND AccountReference=N'حساب الأرباح والخسائر';",connection,transaction,ct,("@id",differenceAccount)))!=1) throw new ApiException(4000,"حساب فروق العملات غير مهيأ بشكل صحيح.","differenceAccountId");
            var differenceAmount=RoundMoney(difference/target.Rate);lines.Add(new(differenceAccount,request.TargetCurrencyId,differenceAmount,difference,"فارق "+spec.Type+" "+request.Notes));
        }
        if(RoundMoney(lines.Sum(l=>l.McAmount))!=0) throw new ApiException(4000,"القيد الناتج غير متوازن.","price");
        return (lines,new(targetAmount,differenceAccount,difference,0));
    }
    public async Task<CurrencyTradePreview> PreviewTradeAsync(string kind,CurrencyTradeWrite request,UserContext actor,CancellationToken ct=default)
    {
        actor.Demand(TradeKind(kind).Form);ValidateTrade(request);await using var connection=await db.OpenAsync(ct);await using var transaction=(SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable,ct);var result=await BuildTradeAsync(kind,request,actor,connection,transaction,ct);await transaction.RollbackAsync(ct);return result.Preview;
    }
    public async Task<CurrencyTradeRecord> GetTradeAsync(string kind,long entryId,UserContext actor,CancellationToken ct=default)
    {
        actor.Demand(TradeKind(kind).Form);await using var connection=await db.OpenAsync(ct);var row=await ReadTradeAsync(kind,entryId,connection,null,ct);DemandJournalVisible(actor,row.Journal);return row;
    }
    private static async Task<CurrencyTradeRecord> ReadTradeAsync(string kind,long entryId,SqlConnection connection,SqlTransaction? transaction,CancellationToken ct)
    {
        var spec=TradeKind(kind);var journal=await ReadJournalAsync(kind,spec.Type,entryId,connection,transaction,ct);
        await using var command=new SqlCommand("SELECT * FROM dbo."+Q(spec.Table)+(transaction is null?"":" WITH(UPDLOCK,HOLDLOCK)")+" WHERE EntryID=@id ORDER BY ID;",connection,transaction);command.Parameters.Add("@id",SqlDbType.BigInt).Value=entryId;
        await using var reader=await command.ExecuteReaderAsync(ct);if(!await reader.ReadAsync(ct)) throw new ApiException(4040,"تفاصيل عملية العملات غير موجودة.","id",404);var raw=new object[reader.FieldCount];reader.GetValues(raw);
        var row=new CurrencyTradeRecord(BackendSql.Id(reader["ID"]),entryId,kind,journal.Date,BackendSql.Id(reader["accountnumber"]),BackendSql.Id(reader["SourceCurrencyID"]),BackendSql.Id(reader["TargetCurrencyID"]),BackendSql.Amount(reader["SourceAmount"]),BackendSql.Amount(reader["TargetAmount"]),BackendSql.Amount(reader["Price"]),BackendSql.Text(reader["Notes"]),BackendSql.Text(reader["CashCustomerName"]),SnapshotVersion(new{raw,journal.Version}),journal);
        if(await reader.ReadAsync(ct)) throw new ApiException(4094,"توجد مستندات متكررة مرتبطة بالقيد؛ يلزم تصحيحها قبل التعديل.","id",409);return row;
    }
    public async Task<CurrencyTradePage> ListTradesAsync(string kind,UserContext actor,DateOnly? from,DateOnly? to,int page=1,int pageSize=30,CancellationToken ct=default)
    {
        var spec=TradeKind(kind);actor.Demand(spec.Form);if(page<1||pageSize<1||pageSize>100||from>to) throw new ApiException(4000,"خيارات العرض غير صحيحة.","page");
        await using var connection=await db.OpenAsync(ct);var ids=new List<long>();long total;
        await using(var command=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.tblEntries e JOIN dbo."+Q(spec.Table)+" d ON d.EntryID=e.ID WHERE e.DocType=@type AND (@from IS NULL OR e.TheDate>=@from) AND (@to IS NULL OR e.TheDate<DATEADD(day,1,@to)) AND (@all=1 OR e.UserID=@actor); SELECT paged.ID FROM (SELECT e.ID,ROW_NUMBER() OVER(ORDER BY CAST(e.TheDate AS date),e.DocNumber,e.ID) AS RowNumber FROM dbo.tblEntries e JOIN dbo."+Q(spec.Table)+" d ON d.EntryID=e.ID WHERE e.DocType=@type AND (@from IS NULL OR e.TheDate>=@from) AND (@to IS NULL OR e.TheDate<DATEADD(day,1,@to)) AND (@all=1 OR e.UserID=@actor)) paged WHERE paged.RowNumber>@skip AND paged.RowNumber<=CONVERT(bigint,@skip)+@take ORDER BY paged.RowNumber;",connection))
        {
            command.Parameters.Add("@type",SqlDbType.NVarChar,50).Value=spec.Type;command.Parameters.Add("@from",SqlDbType.Date).Value=from?.ToDateTime(TimeOnly.MinValue)??(object)DBNull.Value;command.Parameters.Add("@to",SqlDbType.Date).Value=to?.ToDateTime(TimeOnly.MinValue)??(object)DBNull.Value;command.Parameters.Add("@all",SqlDbType.Bit).Value=SeeOtherUsers(actor);command.Parameters.Add("@actor",SqlDbType.BigInt).Value=actor.UserId;command.Parameters.Add("@skip",SqlDbType.Int).Value=checked((page-1)*pageSize);command.Parameters.Add("@take",SqlDbType.Int).Value=pageSize;
            await using var reader=await command.ExecuteReaderAsync(ct);await reader.ReadAsync(ct);total=reader.GetInt64(0);await reader.NextResultAsync(ct);while(await reader.ReadAsync(ct)) ids.Add(reader.GetInt64(0));
        }
        var rows=new List<CurrencyTradeRecord>();foreach(var id in ids) rows.Add(await ReadTradeAsync(kind,id,connection,null,ct));return new(kind,page,pageSize,total,rows);
    }
    public Task<CurrencyTradeRecord> SaveTradeAsync(string kind,long? id,CurrencyTradeWrite request,UserContext actor,string requestKey,CancellationToken ct=default)
    {
        var spec=TradeKind(kind);actor.Demand(spec.Form,id.HasValue?"btnEdit":"btnAdd");ValidateTrade(request);if(id.HasValue&&!request.Confirm) throw new ApiException(4090,"يجب تأكيد التعديل.","confirm",409);if(request.Date!=DateOnly.FromDateTime(DateTime.Now)&&!request.ConfirmDate) throw new ApiException(4092,"أكد استخدام تاريخ مختلف.","confirmDate",409);
        return writes.ExecuteAsync(actor,"accounting:trade:"+kind+":"+(id.HasValue?"edit:":"create:")+id,requestKey,request,async(connection,transaction,token)=>
        {
            await OpenFinancialPeriodAsync(connection,transaction,request.Date,token);CurrencyTradeRecord? current=null;
            if(id.HasValue){current=await ReadTradeAsync(kind,id.Value,connection,transaction,token);DemandJournalVisible(actor,current.Journal);BackendSql.DemandVersion(request.Version,current.Version);await OpenFinancialPeriodAsync(connection,transaction,current.Date,token);}
            var prepared=await BuildTradeAsync(kind,request,actor,connection,transaction,token);await DemandFinancialCeilingsAsync(prepared.Lines,id??0,actor,request.ConfirmCreditLimit,connection,transaction,token);
            if(!id.HasValue&&!request.ConfirmDuplicate&&await DuplicateJournalAsync(spec.Type,request.Date,request.Notes,prepared.Lines,actor,connection,transaction,token)) throw new ApiException(4099,"توجد عملية متشابهة؛ تحقق منها أو أكد الإضافة المقصودة.","confirmDuplicate",409);
            var saved=id??await InsertFinancialEntryAsync(spec.Type,request.Date,request.Notes,true,actor,connection,transaction,token);
            if(id.HasValue) {await FinancialHistoryAsync(current!.Journal,"تعديل",actor,connection,transaction,token);await ExecuteAsync("UPDATE dbo.tblEntries SET TheDate=@date,Notes=@notes,UserID=@actor,EnterTime=@time,TheYear=@year WHERE ID=@id; DELETE dbo.tblEntriesDetails WHERE ParentID=@id;",connection,transaction,token,("@date",request.Date.ToDateTime(TimeOnly.MinValue)),("@notes",request.Notes),("@actor",actor.UserId),("@time",Stamp()),("@year",request.Date.Year.ToString(CultureInfo.InvariantCulture)),("@id",saved));}
            string columns="SourceAmount,SourceCurrencyID,accountnumber,TargetAmount,TargetCurrencyID,TheDate,Notes,CashCustomerName,Price,UserID,EnterTime,TheYear";string parameters="@amount,@source,@account,@targetAmount,@target,@date,@notes,@customer,@price,@actor,@time,@year";
            var sql=id.HasValue?"UPDATE dbo."+Q(spec.Table)+" SET "+string.Join(",",columns.Split(',').Zip(parameters.Split(','),(column,parameter)=>Q(column)+"="+parameter))+" WHERE EntryID=@id;":"INSERT dbo."+Q(spec.Table)+" (TheNumber,"+columns+",SourcePay,Prints,EntryID,TestState,Purpose,Source) VALUES(@id,"+parameters+",N'نقداً','0',@id,'','','');";
            await ExecuteAsync(sql,connection,transaction,token,("@id",saved),("@amount",request.SourceAmount),("@source",request.SourceCurrencyId.ToString(CultureInfo.InvariantCulture)),("@account",request.AccountId.ToString(CultureInfo.InvariantCulture)),("@targetAmount",prepared.Preview.TargetAmount),("@target",request.TargetCurrencyId.ToString(CultureInfo.InvariantCulture)),("@date",request.Date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)),("@notes",request.Notes),("@customer",request.CashCustomerName),("@price",request.Price),("@actor",actor.UserId),("@time",Stamp()),("@year",request.Date.Year.ToString(CultureInfo.InvariantCulture)));
            await InsertFinancialLinesAsync(saved,prepared.Lines,actor,connection,transaction,token);return await ReadTradeAsync(kind,saved,connection,transaction,token);
        },["reports"],ct);
    }
    public Task<JournalDeleted> DeleteTradeAsync(string kind,long id,AccountingDeleteRequest request,UserContext actor,string requestKey,CancellationToken ct=default)
    {
        var spec=TradeKind(kind);actor.Demand(spec.Form,"btnDelete");if(!request.Confirm) throw new ApiException(4090,"يجب تأكيد الحذف.","confirm",409);
        return writes.ExecuteAsync(actor,"accounting:trade:"+kind+":delete:"+id,requestKey,request,async(connection,transaction,token)=>
        {
            await BackendWriteRunner.LockAsync(connection,transaction,"Station_System.TankDailySales.events",token);var row=await ReadTradeAsync(kind,id,connection,transaction,token);DemandJournalVisible(actor,row.Journal);BackendSql.DemandVersion(request.Version,row.Version);await OpenFinancialPeriodAsync(connection,transaction,row.Date,token);await FinancialHistoryAsync(row.Journal,"حذف",actor,connection,transaction,token);await ExecuteAsync("DELETE dbo."+Q(spec.Table)+" WHERE EntryID=@id; DELETE dbo.tblEntriesDetails WHERE ParentID=@id; DELETE dbo.tblEntries WHERE ID=@id;",connection,transaction,token,("@id",id));return new JournalDeleted(id,true);
        },["reports"],ct);
    }
}
