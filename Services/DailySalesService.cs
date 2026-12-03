using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;
using PetroX.Api.Features.DailySales;
using PetroX.Api.Features.DailySales.Compatibility;
using PetroX.Api.Infrastructure;

namespace PetroX.Api.Services;

/// <summary>frmDailySalse3 posting and payment rules on the existing station/journal tables.</summary>
public sealed partial class DailySalesService(Db db)
{
    public const string Form = "frmDailySalse3";
    public const string DocumentType = "عمليات البيع اليومية";
    private static readonly JsonSerializerOptions Json = JsonOptions();
    private static JsonSerializerOptions JsonOptions()
    { var options = new JsonSerializerOptions(JsonSerializerDefaults.Web); options.Converters.Add(new CanonicalDecimal()); return options; }
    private sealed class CanonicalDecimal : JsonConverter<decimal>
    {
        public override decimal Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.GetDecimal();
        public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) => writer.WriteRawValue(value.ToString("G29", CultureInfo.InvariantCulture));
    }
    private sealed record Snapshot(DailySaleDto Dto, IReadOnlyList<object?[]> Raw, decimal CostTotal, IReadOnlyList<(long Account,decimal Amount)> AccountPostings);
    private sealed record Computed(DailySalesPreview Preview, DailySalesPaymentPlan Plan, decimal Rate, List<DailySalesPaymentAccount> Accounts);
    private static decimal Round(decimal value) => DailySalesPaymentPlan.Round(value);
    private static string Text(object value) => value is DBNull ? "" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
    private static long Long(object value) => value is DBNull ? 0 : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    private static decimal Number(object value) => value is DBNull ? 0 : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
    private static bool CanSeeAll(UserContext user) => user.UserId == 3 || user.Permissions.Any(p => p.ControlName == "tS_chkUser" && p.Allowed);
    private static bool Allowed(UserContext user, string control)
    { try { user.Demand(Form, control); return true; } catch (ApiException) { return false; } }
    private static void DemandCreate(UserContext user) { user.Demand(Form, "buttonX1"); user.Demand(Form, "buttonX6"); }
    private static void DemandVisible(UserContext user, DailySaleDto sale)
    { if (!CanSeeAll(user) && sale.UserId != user.UserId) throw new ApiException(4030, "ليس لديك صلاحية الاطلاع على فواتير مستخدم آخر.", null, 403); }
    private static ApiException Missing() => new(4040, "فاتورة البيع المحددة غير موجودة أو تم حذفها.", "entryId", 404);
    private static void ValidateDate(DateOnly date)
    { if (date.Year < 1753 || date==DateOnly.MaxValue) throw new ApiException(4000, "تاريخ الفاتورة غير صالح.", "date"); }
    private static void ValidateVersion(string value)
    { if (value is null || value.Length != 64 || !value.All(Uri.IsHexDigit)) throw new ApiException(4000, "اجلب أحدث بيانات الفاتورة أو مسودة الإدخال أولاً.", "version"); }
    private static string Hash(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, Json)));
    private static object?[] Raw(SqlDataReader reader) { var values = new object[reader.FieldCount]; reader.GetValues(values); return values.Select(v => v is DBNull ? null : v).ToArray(); }
    private static void Decimal(SqlCommand command, string name, decimal value)
    { var parameter = command.Parameters.Add(name, SqlDbType.Decimal); parameter.Precision = 28; parameter.Scale = 8; parameter.Value = value; }
    private static SqlCommand Command(string sql, SqlConnection connection, SqlTransaction? transaction = null) => new(sql, connection, transaction) { CommandTimeout = 90 };

    private static async Task<List<DailySalesPaymentAccount>> AccountsAsync(SqlConnection connection, SqlTransaction? transaction, CancellationToken ct)
    {
        using var table = new DataTable();
        foreach (var name in new[] { "id", "accountNumber", "accountName", "fatherNumber", "accountType" }) table.Columns.Add(name, typeof(string));
        await using var command = Command("SELECT ID,AccountNumber,AccountName,FatherNumber,AccountType FROM dbo.tblAccounts ORDER BY ID;", connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) table.Rows.Add(Text(reader[0]), Text(reader[1]), Text(reader[2]), Text(reader[3]), Text(reader[4]));
        return DailySalesPaymentAccountCatalog.FromDataTable(table);
    }
    public async Task<DailySalesLookups> LookupsAsync(UserContext user, CancellationToken ct)
    {
        user.Demand(Form);
        await using var connection = await db.OpenAsync(ct);
        var accounts = await AccountsAsync(connection, null, ct);
        var denied = await LookupService.LoadForbiddenAccountIdsAsync(connection, null, user, "debit", ct);
        var currencies = new List<SalesCurrency>(); var workTimes = new List<SalesOption>(); var workers = new List<SalesWorker>(); var materials = new List<SalesOption>();
        await using (var command = Command("SELECT ID,CurrencyName,ExchangePrice FROM dbo.tblCurrencies ORDER BY ID; SELECT ID,workTime FROM dbo.tblWorkTimes ORDER BY ID; SELECT ID,workerName,workTime,accountID FROM dbo.tblWorkers ORDER BY ID; SELECT ID,materialName FROM dbo.tblMaterials ORDER BY ID;", connection))
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct)) currencies.Add(new(Long(reader[0]), Text(reader[1]), Number(reader[2])));
            await reader.NextResultAsync(ct); while (await reader.ReadAsync(ct)) workTimes.Add(new(Long(reader[0]), Text(reader[1])));
            await reader.NextResultAsync(ct); while (await reader.ReadAsync(ct)) workers.Add(new(Long(reader[0]), Text(reader[1]), Long(reader[2]), Long(reader[3])));
            await reader.NextResultAsync(ct); while (await reader.ReadAsync(ct)) materials.Add(new(Long(reader[0]), Text(reader[1])));
        }
        bool FundAllowed(DailySalesPaymentAccount account) => account.ParentNumber != "1211" || string.IsNullOrEmpty(user.PermissionGroupName) || user.PermissionGroupName == "مدراء النظام" || account.Name == user.FundName;
        IReadOnlyList<SalesAccount> Filter(DailySalesPaymentKind kind) => DailySalesPaymentAccountCatalog.Filter(accounts, kind).Where(a => !denied.Contains(a.Id) && FundAllowed(a)).Select(a => new SalesAccount(a.Id, a.Name, a.Number, a.ParentNumber)).ToList();
        return new(currencies, workTimes, workers, materials, Filter(DailySalesPaymentKind.Cash), Filter(DailySalesPaymentKind.Bank), Filter(DailySalesPaymentKind.Credit), Filter(DailySalesPaymentKind.Credit),
            new(Allowed(user,"buttonX1") && Allowed(user,"buttonX6"), Allowed(user,"buttonX9"), Allowed(user,"buttonX8"), Allowed(user,"buttonX7")));
    }
    public async Task<DailySalesDraft> DraftAsync(DateOnly date, UserContext user, CancellationToken ct)
    { DemandCreate(user); ValidateDate(date); await using var connection = await db.OpenAsync(ct); return await DraftAsync(connection, null, date, ct); }
    private static async Task<DailySalesDraft> DraftAsync(SqlConnection connection, SqlTransaction? transaction, DateOnly date, CancellationToken ct)
    {
        var rows = new List<DailySalesRow>();
        var workers = new Dictionary<long,List<SalesWorker>>();
        await using (var command = Command("SELECT DISTINCT wm.pumpID,w.ID,w.workerName,w.workTime,w.accountID FROM dbo.tblWorkersMaterials wm INNER JOIN dbo.tblWorkers w ON w.ID=wm.workerID ORDER BY wm.pumpID,w.ID;", connection, transaction))
        await using (var reader = await command.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct)) { var pump = Long(reader[0]); if (!workers.TryGetValue(pump, out var list)) workers[pump] = list = []; list.Add(new(Long(reader[1]), Text(reader[2]), Long(reader[3]), Long(reader[4]))); }
        const string sql = """
            SELECT p.ID,p.pumpName,m.ID MaterialID,m.materialName,m.storageID,m.materialPrice,
              COALESCE((SELECT MAX(d.currentRead) FROM dbo.tblStation_DailySalse d WHERE d.pumpID=p.ID AND d.materialID=p.materialID),p.currentRead) PreviousRead,
              COALESCE((SELECT SUM(q.quitity) FROM dbo.tblStation_EntriesDetails q WHERE q.materialID=m.ID),0) AvailableStock,
              COALESCE((SELECT CASE WHEN SUM(q.quitity)>0 THEN SUM(q.quitity*q.price)/SUM(q.quitity) ELSE (SELECT TOP 1 lastPrice FROM dbo.tblMaterialsPrices WHERE materialID=m.ID) END FROM dbo.tblStation_EntriesDetails q WHERE q.materialID=m.ID),(SELECT TOP 1 lastPrice FROM dbo.tblMaterialsPrices WHERE materialID=m.ID),0) CostPrice,
              ABS(COALESCE((SELECT SUM(st.quantity) FROM dbo.tblAmanatStore st INNER JOIN dbo.tblAmanatSpend sp ON sp.storeEntryID=st.ID WHERE st.thedate>=@date AND st.thedate<DATEADD(day,1,@date) AND sp.pumpID=p.ID AND st.materialID=m.ID AND sp.lastSellEntryID=0),0)) Amanat
            FROM dbo.tblPumps p INNER JOIN dbo.tblMaterials m ON m.ID=p.materialID
            WHERE EXISTS(SELECT 1 FROM dbo.tblWorkersMaterials wm INNER JOIN dbo.tblWorkers w ON w.ID=wm.workerID WHERE wm.pumpID=p.ID)
            ORDER BY p.pumpName,p.ID,m.ID;
            SELECT COALESCE(MAX(ID),0)+1 FROM dbo.tblStation_Entries;
            """;
        long nextNumber = 1;
        await using (var command = Command(sql, connection, transaction))
        {
            command.Parameters.Add("@date", SqlDbType.Date).Value = date.ToDateTime(TimeOnly.MinValue);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var pump = Long(reader["ID"]); var assigned = workers.GetValueOrDefault(pump) ?? [];
                if (assigned.Count == 0) throw new ApiException(4090, "تغير ربط العامل بالمضخة أثناء تحميل المسودة؛ حدّث القراءات ثم أعد المحاولة.", "workerId", 409);
                var worker = assigned[0];
                rows.Add(new() { PumpId=pump, PumpName=Text(reader["pumpName"]), MaterialId=Long(reader["MaterialID"]), MaterialName=Text(reader["materialName"]), StorageId=Long(reader["storageID"]),
                    WorkerId=worker.Id, WorkerName=worker.Name, PreviousRead=Round(Number(reader["PreviousRead"])), Price=Round(Number(reader["materialPrice"])),
                    Amanat=Round(Number(reader["Amanat"])), CostPrice=decimal.Round(Number(reader["CostPrice"]),3,MidpointRounding.ToEven), AvailableStock=Round(Number(reader["AvailableStock"])), AllowedWorkers=assigned });
            }
            await reader.NextResultAsync(ct); if (await reader.ReadAsync(ct)) nextNumber = Long(reader[0]);
        }
        return new(date, nextNumber, Hash(new { date, rows }), rows);
    }
    public async Task<DailySalesPage> ListAsync(UserContext user, DateOnly? from, DateOnly? to, int page, int pageSize, bool mineOnly, CancellationToken ct)
    {
        user.Demand(Form);
        if (from?.Year < 1753 || to?.Year < 1753 || from.HasValue && to.HasValue && from>to) throw new ApiException(4000,"فترة العرض غير صحيحة.","from");
        if (page<1 || pageSize<1 || pageSize>100) throw new ApiException(4000,"حدد صفحة صحيحة وحجم عرض من 1 إلى 100.","page");
        await using var connection = await db.OpenAsync(ct);
        var ids = new List<long>(); long total = 0;
        var sql = """
            SELECT COUNT_BIG(*) FROM dbo.tblStation_Entries s INNER JOIN dbo.tblEntries e ON e.ID=s.entryID WHERE e.DocType=@type AND (@from IS NULL OR e.TheDate>=@from) AND (@to IS NULL OR e.TheDate<DATEADD(day,1,@to)) AND (@user=0 OR e.UserID=@user);
            ;WITH Listed AS(SELECT e.ID,ROW_NUMBER() OVER(ORDER BY CAST(e.TheDate AS date),e.DocNumber,e.ID) RowNumber FROM dbo.tblStation_Entries s INNER JOIN dbo.tblEntries e ON e.ID=s.entryID WHERE e.DocType=@type AND (@from IS NULL OR e.TheDate>=@from) AND (@to IS NULL OR e.TheDate<DATEADD(day,1,@to)) AND (@user=0 OR e.UserID=@user))
            SELECT ID FROM Listed WHERE RowNumber>@skip AND RowNumber<=@skip+@take ORDER BY RowNumber;
            """;
        await using (var command = Command(sql,connection))
        {
            command.Parameters.Add("@type",SqlDbType.NVarChar,50).Value=DocumentType;
            command.Parameters.Add("@from",SqlDbType.Date).Value=from.HasValue?from.Value.ToDateTime(TimeOnly.MinValue):DBNull.Value;
            command.Parameters.Add("@to",SqlDbType.Date).Value=to.HasValue?to.Value.ToDateTime(TimeOnly.MinValue):DBNull.Value;
            command.Parameters.Add("@user",SqlDbType.BigInt).Value=mineOnly||!CanSeeAll(user)?user.UserId:0;
            command.Parameters.Add("@skip",SqlDbType.BigInt).Value=(long)(page-1)*pageSize;command.Parameters.Add("@take",SqlDbType.Int).Value=pageSize;
            await using var reader=await command.ExecuteReaderAsync(ct);if(await reader.ReadAsync(ct))total=Long(reader[0]);await reader.NextResultAsync(ct);while(await reader.ReadAsync(ct))ids.Add(Long(reader[0]));
        }
        var denied=await LookupService.LoadForbiddenAccountIdsAsync(connection,null,user,"report",ct);
        var accounts=await AccountsAsync(connection,null,ct);var drafts=new Dictionary<DateOnly,DailySalesDraft>();
        var items=new List<DailySaleDto>();
        foreach(var id in ids){var snapshot=await ReadAsync(connection,null,id,ct,accounts,drafts);if(snapshot==null)continue;if(snapshot.Dto.Payments.Any(p=>denied.Contains(p.AccountId)) || snapshot.Dto.DifferenceAccountId.HasValue&&denied.Contains(snapshot.Dto.DifferenceAccountId.Value))continue;items.Add(WithPermissions(snapshot.Dto,user) with{Rows=[],Payments=[],MaterialTotals=[]});}
        return new(items,page,pageSize,total,(long)page*pageSize<total);
    }
    public async Task<DailySaleDto> GetAsync(long entryId,UserContext user,CancellationToken ct)
    {
        user.Demand(Form);await using var connection=await db.OpenAsync(ct);var snapshot=await ReadAsync(connection,null,entryId,ct)??throw Missing();DemandVisible(user,snapshot.Dto);
        var denied=await LookupService.LoadForbiddenAccountIdsAsync(connection,null,user,"report",ct);
        if(snapshot.Dto.Payments.Any(p=>denied.Contains(p.AccountId)) || snapshot.Dto.DifferenceAccountId.HasValue&&denied.Contains(snapshot.Dto.DifferenceAccountId.Value))throw new ApiException(4030,"ليس لديك صلاحية عرض حسابات هذه الفاتورة.",null,403);
        return WithPermissions(snapshot.Dto,user);
    }
    private static DailySaleDto WithPermissions(DailySaleDto dto,UserContext user)=>dto with{CanEdit=dto.CanEdit&&Allowed(user,"buttonX9"),CanDelete=dto.CanDelete&&Allowed(user,"buttonX8")};
    private static IReadOnlyList<SalesMaterialTotal> Totals(IEnumerable<DailySalesRow> rows)=>rows.GroupBy(r=>new{r.MaterialId,r.MaterialName}).Select(g=>new SalesMaterialTotal(g.Key.MaterialId,g.Key.MaterialName,Round(g.Sum(r=>r.SoldQuantity)),Round(g.Sum(r=>r.Amanat)),Round(g.Sum(r=>r.TotalQuantity)),Round(g.Sum(r=>r.TotalAmount)))).ToList();

    private static async Task<Snapshot?> ReadAsync(SqlConnection connection,SqlTransaction? transaction,long entryId,CancellationToken ct,List<DailySalesPaymentAccount>? cachedAccounts=null,Dictionary<DateOnly,DailySalesDraft>? cachedDrafts=null)
    {
        if(entryId<=0)throw Missing();
        var headerSql="""
            SELECT s.ID StationId,e.*,s.*,c.CurrencyName,w.workTime,a.AccountName,da.AccountName DifferenceName,u.UserName FROM dbo.tblEntries e INNER JOIN dbo.tblStation_Entries s ON s.entryID=e.ID
            INNER JOIN dbo.tblCurrencies c ON c.ID=s.currencyID INNER JOIN dbo.tblWorkTimes w ON w.ID=s.thetimeID INNER JOIN dbo.tblAccounts a ON a.ID=s.pushAccountID LEFT JOIN dbo.tblAccounts da ON da.ID=s.deffAccountID INNER JOIN dbo.tblUsers u ON u.ID=e.UserID WHERE e.ID=@entry AND e.DocType=@type;
            SELECT d.*,p.pumpName,m.materialName,m.storageID,w.workerName FROM dbo.tblStation_DailySalse d INNER JOIN dbo.tblStation_Entries s ON s.ID=d.st_EntryID INNER JOIN dbo.tblPumps p ON p.ID=d.pumpID INNER JOIN dbo.tblMaterials m ON m.ID=d.materialID INNER JOIN dbo.tblWorkers w ON w.ID=d.workerID WHERE s.entryID=@entry ORDER BY d.ID;
            SELECT * FROM dbo.tblStation_EntriesDetails WHERE EntryID=@entry ORDER BY ID;
            SELECT * FROM dbo.tblEntriesDetails WHERE ParentID=@entry ORDER BY ID;
            SELECT * FROM dbo.tblAmanatSpend WHERE lastSellEntryID=@entry ORDER BY ID;
            SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.tblStation_DailySalse later INNER JOIN dbo.tblStation_DailySalse old ON old.pumpID=later.pumpID AND old.materialID=later.materialID INNER JOIN dbo.tblStation_Entries s ON s.ID=old.st_EntryID WHERE s.entryID=@entry AND later.st_EntryID>old.st_EntryID) THEN 1 ELSE 0 END;
            """;
        var raw=new List<object?[]>();var rows=new List<DailySalesRow>();var prices=new Dictionary<long,decimal>();var stock=new List<(long Material,long Storage,decimal Quantity,decimal Price)>();decimal cost=0;var details=new DataTable();var journal=new List<(long Account,decimal Amount,long Currency,decimal MainAmount)>();DailySaleDto dto;
        await using(var command=Command(headerSql,connection,transaction))
        {
            command.Parameters.Add("@entry",SqlDbType.BigInt).Value=entryId;command.Parameters.Add("@type",SqlDbType.NVarChar,50).Value=DocumentType;
            await using var reader=await command.ExecuteReaderAsync(ct);if(!await reader.ReadAsync(ct))return null;raw.Add(Raw(reader));
            var stationId=Long(reader["StationId"]);
            dto=new(){EntryId=entryId,DocumentId=stationId,DocumentNumber=Long(reader["DocNumber"]),Date=DateOnly.FromDateTime(Convert.ToDateTime(reader["TheDate"],CultureInfo.InvariantCulture)),CurrencyId=Long(reader["currencyID"]),CurrencyName=Text(reader["CurrencyName"]),WorkTimeId=Long(reader["thetimeID"]),WorkTimeName=Text(reader["workTime"]),BillTotal=Round(Number(reader["billTotal"])),PayAmount=Round(Number(reader["payAmount"])),Remaining=Round(Number(reader["PaidAmount"])),PaymentMethod=Text(reader["pushType"]),AccountId=Long(reader["pushAccountID"]),AccountName=Text(reader["AccountName"]),DifferenceAccountId=reader["deffAccountID"] is DBNull?null:Long(reader["deffAccountID"]),DifferenceAccountName=Text(reader["DifferenceName"]),Notes=Text(reader["note"]),UserId=Long(reader["UserID"]),UserName=Text(reader["UserName"]),EnterTime=Text(reader["EnterTime"]),CanEdit=Long(reader["Debited"])==1,CanDelete=true};
            if(await reader.ReadAsync(ct)){dto=dto with{CanEdit=false,CanDelete=false,BlockedReason="الفاتورة تحتوي على أكثر من رأس؛ راجع بياناتها من البرنامج الرئيسي."};while(await reader.ReadAsync(ct))raw.Add(Raw(reader));}
            await reader.NextResultAsync(ct);while(await reader.ReadAsync(ct)){raw.Add(Raw(reader));rows.Add(new(){RowId=Long(reader["ID"]),PumpId=Long(reader["pumpID"]),PumpName=Text(reader["pumpName"]),MaterialId=Long(reader["materialID"]),MaterialName=Text(reader["materialName"]),StorageId=Long(reader["storageID"]),WorkerId=Long(reader["workerID"]),WorkerName=Text(reader["workerName"]),PreviousRead=Round(Number(reader["perRead"])),CurrentRead=Round(Number(reader["currentRead"])),SoldQuantity=Round(Number(reader["deff"])),Amanat=Round(Number(reader["amanat"])),TotalQuantity=Round(Number(reader["deff"])+Number(reader["amanat"])),Price=Round(Number(reader["price"])),TotalAmount=Round(Number(reader["totalAmount"]))});}
            var materialCosts=new Dictionary<long,List<decimal>>();await reader.NextResultAsync(ct);while(await reader.ReadAsync(ct)){raw.Add(Raw(reader));var material=Long(reader["materialID"]);if(!materialCosts.TryGetValue(material,out var list))materialCosts[material]=list=[];list.Add(Number(reader["price"]));stock.Add((material,Long(reader["storageID"]),Round(Number(reader["quitity"])),Number(reader["price"])));cost+=-Number(reader["quitity"])*Number(reader["price"]);}
            foreach(var item in materialCosts)prices[item.Key]=decimal.Round(item.Value.Average(),3,MidpointRounding.ToEven);
            await reader.NextResultAsync(ct);for(var i=0;i<reader.FieldCount;i++)details.Columns.Add(reader.GetName(i),typeof(object));while(await reader.ReadAsync(ct)){var values=Raw(reader);raw.Add(values);details.Rows.Add(values.Select(x=>x??DBNull.Value).ToArray());journal.Add((Long(reader["AccountID"]),Round(Number(reader["Amount"])),Long(reader["CurrencyID"]),Number(reader["MCAmount"])));}
            await reader.NextResultAsync(ct);while(await reader.ReadAsync(ct))raw.Add(Raw(reader));await reader.NextResultAsync(ct);if(await reader.ReadAsync(ct)&&Long(reader[0])==1)dto=dto with{CanEdit=false,CanDelete=false,BlockedReason="لا يمكن تعديل أو إلغاء الفاتورة لوجود حركة بيع لاحقة للمضخة والمادة نفسها."};
        }
        var accounts=cachedAccounts??await AccountsAsync(connection,transaction,ct);var payments=new List<DailySalesPayment>();
        try
        {
            var plan=DailySalesPaymentJournal.Restore(dto.BillTotal,details,accounts,dto.PaymentMethod,dto.DifferenceAccountId,dto.Notes,dto.DocumentId.ToString(CultureInfo.InvariantCulture));
            foreach(var line in plan.Lines){var account=accounts.FirstOrDefault(a=>a.Id==line.AccountId);payments.Add(new(){AccountId=line.AccountId,Amount=line.Amount,Kind=Kind(line.Kind),Notes=line.Note,AccountName=account?.Name??"",AccountNumber=account?.Number??""});}
            dto=dto with{DifferenceAccountId=plan.DifferenceAccountId};
            long SavedRole(string prefix,decimal amount)
            {
                var candidates=journal.Where(j=>j.Amount==amount&&accounts.Any(a=>a.Id==j.Account&&a.Number.StartsWith(prefix,StringComparison.Ordinal))).ToArray();
                return candidates.Length==1?candidates[0].Account:0;
            }
            var salesAccount=SavedRole("43",dto.BillTotal);var inventoryAsset=SavedRole("1237",Round(cost));var costExpense=SavedRole("32",-Round(cost));
            var expected=plan.GetAccountingPostings().Select(p=>(Account:p.AccountId,Amount:Round(p.Amount))).Append((Account:salesAccount,Amount:dto.BillTotal)).ToList();if(Round(cost)!=0){expected.Add((inventoryAsset,Round(cost)));expected.Add((costExpense,-Round(cost)));}
            // Editing and cancellation both replace/remove every detail belonging to this bill.
            // Require the saved stock movements to match the sale rows, including zero-cost movements.
            var expectedStock=rows.Select(r=>(Material:r.MaterialId,Storage:r.StorageId,Quantity:-r.SoldQuantity)).ToList();
            var stockConsistent=rows.Count>0&&stock.Count==expectedStock.Count&&stock.All(s=>s.Quantity<0&&s.Price>=0)&&expectedStock.All(e=>stock.Count(s=>s.Material==e.Material&&s.Storage==e.Storage&&s.Quantity==e.Quantity)==expectedStock.Count(x=>x==e));
            var consistent=stockConsistent&&journal.Count==expected.Count&&journal.All(j=>j.Currency==dto.CurrencyId)&&expected.All(e=>journal.Count(j=>j.Account==e.Account&&j.Amount==e.Amount)==expected.Count(x=>x.Account==e.Account&&x.Amount==e.Amount))&&Round(rows.Sum(r=>r.TotalAmount))==dto.BillTotal&&Round(payments.Sum(p=>p.Amount))==dto.PayAmount&&Round(dto.BillTotal-dto.PayAmount)==dto.Remaining;
            var salePosting=journal.FirstOrDefault(j=>j.Account==salesAccount&&j.Amount==dto.BillTotal&&j.Amount>0);
            var savedRate=salePosting.Amount>0?salePosting.MainAmount/salePosting.Amount:0;
            var tolerance=Math.Max(0.0001m,journal.Sum(j=>Math.Abs(j.MainAmount))*0.00000000000001m);
            consistent=consistent&&savedRate>0&&Math.Abs(journal.Sum(j=>j.MainAmount))<=tolerance&&journal.All(j=>Math.Abs(j.MainAmount-j.Amount*savedRate)<=tolerance);
            if(!consistent)dto=dto with{CanEdit=false,CanDelete=false,BlockedReason="تفاصيل المخزون أو القيود أو توزيع الدفع لا تطابق الفاتورة؛ راجعها من البرنامج الرئيسي قبل التعديل أو الإلغاء."};
        }
        catch(InvalidOperationException error){dto=dto with{CanEdit=false,CanDelete=false,BlockedReason=error.Message};}
        finally{details.Dispose();}
        if(cachedDrafts==null||!cachedDrafts.TryGetValue(dto.Date,out var draft)){draft=await DraftAsync(connection,transaction,dto.Date,ct);if(cachedDrafts!=null)cachedDrafts[dto.Date]=draft;}var master=draft.Rows.ToDictionary(r=>r.PumpId);
        rows=rows.Select(r=>r with{CostPrice=prices.GetValueOrDefault(r.MaterialId),AvailableStock=master.GetValueOrDefault(r.PumpId)?.AvailableStock??0,AllowedWorkers=master.GetValueOrDefault(r.PumpId)?.AllowedWorkers??[]}).ToList();
        dto=dto with{Rows=rows,Payments=payments,MaterialTotals=Totals(rows),Version=Hash(raw)};
        return new(dto,raw,Round(cost),journal.Select(j=>(j.Account,j.Amount)).ToList());
    }
    private static string Kind(DailySalesPaymentKind kind)=>kind switch{DailySalesPaymentKind.Cash=>"cash",DailySalesPaymentKind.Bank=>"bank",_=>"credit"};
    private static DailySalesPaymentKind Kind(string kind)=>kind switch{"cash"=>DailySalesPaymentKind.Cash,"bank"=>DailySalesPaymentKind.Bank,"credit"=>DailySalesPaymentKind.Credit,_=>throw new ApiException(4000,"نوع توزيع الدفع غير صحيح.","payments")};
}

