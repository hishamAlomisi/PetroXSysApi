using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;
using PetroX.Api.Services;
using static PetroX.Api.Features.StationBackend.StationSql;

namespace PetroX.Api.Features.StationBackend;

public sealed partial class StationService
{
    private const string IncomeSql = "SELECT i.id,s.id storeEntryId,s.thedate,s.accountID,a.AccountName,s.materialID,m.materialName,s.quantity,COALESCE(i.percents,0) percents,COALESCE(i.notes,'') notes,CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.tblAmanatStore later WHERE later.accountID=s.accountID AND later.materialID=s.materialID AND later.id>s.id) THEN 0 ELSE 1 END AS bit) canEdit FROM dbo.tblIncomAmanat i JOIN dbo.tblAmanatStore s ON s.id=i.storeEntryID JOIN dbo.tblAccounts a ON a.id=s.accountID JOIN dbo.tblMaterials m ON m.id=s.materialID";
    private const string SpendSql = "SELECT x.id,s.id storeEntryId,s.thedate,s.accountID,a.AccountName,s.materialID,m.materialName,ABS(s.quantity) quantity,x.pumpID,p.pumpName,x.workerID,w.workerName,COALESCE(x.perviousRead,0) previousRead,COALESCE(x.currentRead,0) currentRead,COALESCE(x.targetName,'') targetName,COALESCE(x.carType,'') carType,COALESCE(x.carNumber,'') carNumber,COALESCE(x.driverName,'') driverName,COALESCE(x.phone,'') phone,COALESCE(x.spendNumber,'') spendNumber,COALESCE(x.notes,'') notes,x.lastSellEntryID,CAST(CASE WHEN x.lastSellEntryID=0 THEN 1 ELSE 0 END AS bit) canEdit FROM dbo.tblAmanatSpend x JOIN dbo.tblAmanatStore s ON s.id=x.storeEntryID JOIN dbo.tblAccounts a ON a.id=s.accountID JOIN dbo.tblMaterials m ON m.id=s.materialID JOIN dbo.tblPumps p ON p.id=x.pumpID JOIN dbo.tblWorkers w ON w.id=x.workerID";
    private static AmanatIncomeDto Income(SqlDataReader r)
    {
        var dto = new AmanatIncomeDto(Long(r["id"]), Long(r["storeEntryId"]), DateOnly.FromDateTime(Convert.ToDateTime(r["thedate"], CultureInfo.InvariantCulture)), Long(r["accountID"]), String(r["AccountName"]), Long(r["materialID"]), String(r["materialName"]), Decimal(r["quantity"]), Decimal(r["percents"]), String(r["notes"]), Convert.ToBoolean(r["canEdit"]), ""); return dto with { Version = Version(dto) };
    }
    private static AmanatSpendDto Spend(SqlDataReader r)
    {
        var dto = new AmanatSpendDto(Long(r["id"]), Long(r["storeEntryId"]), DateOnly.FromDateTime(Convert.ToDateTime(r["thedate"], CultureInfo.InvariantCulture)), Long(r["accountID"]), String(r["AccountName"]), Long(r["materialID"]), String(r["materialName"]), Long(r["pumpID"]), String(r["pumpName"]), Long(r["workerID"]), String(r["workerName"]), Decimal(r["quantity"]), Decimal(r["previousRead"]), Decimal(r["currentRead"]), String(r["targetName"]), String(r["carType"]), String(r["carNumber"]), String(r["driverName"]), String(r["phone"]), String(r["spendNumber"]), String(r["notes"]), Long(r["lastSellEntryID"]), Convert.ToBoolean(r["canEdit"]), ""); return dto with { Version = Version(dto) };
    }
    private static async Task DemandAmanatAccountAsync(SqlConnection connection, SqlTransaction? transaction, UserContext actor, long accountId, string purpose, CancellationToken ct)
    {
        var denied = await LookupService.LoadForbiddenAccountIdsAsync(connection, transaction, actor, purpose, ct);
        if (denied.Contains(accountId)) throw new ApiException(4030, "ليس لديك صلاحية استخدام حساب الأمانات المحدد.", "accountId", 403);
    }
    private static async Task OpenPeriodAsync(SqlConnection connection, SqlTransaction transaction, DateOnly date, CancellationToken ct)
    {
        await using var command = Command(connection, transaction, "IF OBJECT_ID(N'dbo.tblLockProsesses',N'U') IS NOT NULL SELECT COUNT_BIG(*) FROM dbo.tblLockProsesses WITH(UPDLOCK,HOLDLOCK) WHERE lockdate>=@date ELSE SELECT 0"); Date(command, "@date", date.ToDateTime(TimeOnly.MinValue));
        if (Long(await command.ExecuteScalarAsync(ct) ?? DBNull.Value) > 0) throw new ApiException(4091, "الفترة المحاسبية مقفلة؛ لم تُحفظ العملية.", "date", 409);
    }
    private async Task<StationPage<T>> AmanatPageAsync<T>(string sql, Func<SqlDataReader, T> convert, UserContext actor, DateOnly? from, DateOnly? to, int page, int pageSize, CancellationToken ct)
    {
        if (page < 1 || pageSize is < 1 or > 500 || from.HasValue && to.HasValue && from > to) throw new ApiException(4000, "الفترة أو الصفحة غير صحيحة.", "page");
        await using var connection = await db.OpenAsync(ct); var denied = await LookupService.LoadForbiddenAccountIdsAsync(connection, null, actor, "report", ct);
        var filter = " WHERE (@from IS NULL OR s.thedate>=@from) AND (@to IS NULL OR s.thedate<@to)";
        if (denied.Count > 0) filter += " AND s.accountID NOT IN(" + string.Join(",", denied.Select((_, i) => "@deny" + i)) + ")";
        await using var command = Command(connection, null, "SELECT * FROM(SELECT q.*,ROW_NUMBER() OVER(ORDER BY CAST(thedate AS date),id) rowNumber FROM(" + sql + filter + ") q) p WHERE rowNumber BETWEEN @first AND @last ORDER BY rowNumber; SELECT COUNT_BIG(*) FROM(" + sql + filter + ") q");
        command.Parameters.Add("@from", SqlDbType.DateTime2).Value = from.HasValue ? from.Value.ToDateTime(TimeOnly.MinValue) : DBNull.Value; command.Parameters.Add("@to", SqlDbType.DateTime2).Value = to.HasValue ? to.Value.AddDays(1).ToDateTime(TimeOnly.MinValue) : DBNull.Value; Id(command, "@first", (long)(page - 1) * pageSize + 1); Id(command, "@last", (long)page * pageSize);
        var index = 0; foreach (var deniedId in denied) Id(command, "@deny" + index++, deniedId);
        await using var reader = await command.ExecuteReaderAsync(ct); var rows = new List<T>(); while (await reader.ReadAsync(ct)) rows.Add(convert(reader)); await reader.NextResultAsync(ct); await reader.ReadAsync(ct); return new(rows, Long(reader[0]), page, pageSize);
    }
    public Task<StationPage<AmanatIncomeDto>> AmanatIncomeAsync(UserContext actor, DateOnly? from, DateOnly? to, int page, int pageSize, CancellationToken ct)
    { actor.Demand("frmIncomMaterials"); return AmanatPageAsync(IncomeSql, Income, actor, from, to, page, pageSize, ct); }
    public Task<StationPage<AmanatSpendDto>> AmanatSpendAsync(UserContext actor, DateOnly? from, DateOnly? to, int page, int pageSize, CancellationToken ct)
    { actor.Demand("frmSpendMaterial"); return AmanatPageAsync(SpendSql, Spend, actor, from, to, page, pageSize, ct); }
    private static async Task<AmanatBalanceDto> AmanatBalanceCoreAsync(SqlConnection connection, SqlTransaction? transaction, long accountId, long materialId, long excludedStoreId, CancellationToken ct)
    {
        await using var command = Command(connection, transaction, "SELECT COALESCE(SUM(s.quantity),0) gross,COALESCE(SUM(CASE WHEN i.storeEntryID IS NOT NULL THEN s.quantity*COALESCE(i.percents,0)/100 ELSE 0 END),0) commission FROM dbo.tblAmanatStore s LEFT JOIN dbo.tblIncomAmanat i ON i.storeEntryID=s.id WHERE s.accountID=@account AND s.materialID=@material AND s.id<>@excluded"); Id(command, "@account", accountId); Id(command, "@material", materialId); Id(command, "@excluded", excludedStoreId); await using var reader = await command.ExecuteReaderAsync(ct); await reader.ReadAsync(ct); var gross = Decimal(reader["gross"]); var commission = Decimal(reader["commission"]); return new(accountId, materialId, gross, commission, gross - commission);
    }
    public async Task<AmanatBalanceDto> AmanatBalanceAsync(long accountId, long materialId, UserContext actor, CancellationToken ct)
    {
        actor.Demand("frmSpendMaterial"); Positive(accountId, "accountId"); Positive(materialId, "materialId"); await using var connection = await db.OpenAsync(ct); await DemandAmanatAccountAsync(connection, null, actor, accountId, "report", ct); return await AmanatBalanceCoreAsync(connection, null, accountId, materialId, 0, ct);
    }
    public Task<AmanatIncomeDto> SaveAmanatIncomeAsync(long id, AmanatIncomeWrite request, UserContext actor, string key, CancellationToken ct)
    {
        actor.Demand("frmIncomMaterials", id == 0 ? "btnAddPump" : "btnPumpEdit"); Positive(request.AccountId, "accountId"); Positive(request.MaterialId, "materialId"); Quantity(request.Quantity, "quantity"); Quantity(request.Percent, "percent", true, 4); if (request.Percent > 100) throw new ApiException(4000, "نسبة الفائدة يجب أن تكون من صفر إلى100.", "percent"); var notes = Optional(request.Notes, "notes");
        return writes.ExecuteAsync(actor, $"station:amanat:income:{(id == 0 ? "create" : "edit")}:{id}", key, request, async (connection, transaction, token) =>
        {
            await LockAsync(connection, transaction, EventsLock, token); await AccountAsync(connection, transaction, request.AccountId, token); await DemandAmanatAccountAsync(connection, transaction, actor, request.AccountId, "credit", token);
            await using (var account = Command(connection, transaction, "SELECT COUNT_BIG(*) FROM dbo.tblAccounts WITH(UPDLOCK,HOLDLOCK) WHERE id=@id AND AccountNumber NOT LIKE '1211%' AND System=0")) { Id(account, "@id", request.AccountId); if (Long(await account.ExecuteScalarAsync(token) ?? DBNull.Value) != 1) throw new ApiException(4000, "اختر حساب أمانات غير صندوق أو حساب نظامي.", "accountId"); }
            await ExistsAsync(connection, transaction, "SELECT COUNT_BIG(*) FROM dbo.tblMaterials WITH(UPDLOCK,HOLDLOCK) WHERE id=@id", request.MaterialId, "materialId", token);
            long storeId = 0;
            if (id != 0)
            {
                var old = await ReadOneAsync(connection, transaction, IncomeSql + " WHERE i.id=@id", id, Income, token); VersionIs(request.Version, old.Version); if (!old.CanEdit) throw new ApiException(4091, "لا يمكن تعديل أمانات لها حركات لاحقة.", null, 409);
                await DemandAmanatAccountAsync(connection, transaction, actor, old.AccountId, "credit", token); await OpenPeriodAsync(connection, transaction, old.Date, token); storeId = old.StoreEntryId;
                if (request.AccountId != old.AccountId || request.MaterialId != old.MaterialId)
                { await using var later = Command(connection, transaction, "SELECT COUNT_BIG(*) FROM dbo.tblAmanatStore WITH(UPDLOCK,HOLDLOCK) WHERE accountID=@account AND materialID=@material AND id>@id"); Id(later, "@account", request.AccountId); Id(later, "@material", request.MaterialId); Id(later, "@id", storeId); if (Long(await later.ExecuteScalarAsync(token) ?? DBNull.Value) > 0) throw new ApiException(4091, "الحساب أو المادة الجديدة لها حركات لاحقة.", null, 409); }
                if (request.Date != old.Date) DifferentDate(request.Date, request.ConfirmDifferentDate);
            }
            else DifferentDate(request.Date, request.ConfirmDifferentDate);
            await OpenPeriodAsync(connection, transaction, request.Date, token);
            await using (var store = Command(connection, transaction, id == 0 ? "INSERT dbo.tblAmanatStore(materialID,quantity,accountID,thedate,userID,EnterTime) OUTPUT INSERTED.id VALUES(@material,@quantity,@account,@date,@user,@time)" : "UPDATE dbo.tblAmanatStore SET materialID=@material,quantity=@quantity,accountID=@account,thedate=@date,userID=@user WHERE id=@id"))
            {
                Id(store, "@material", request.MaterialId); Number(store, "@quantity", request.Quantity, 3); Id(store, "@account", request.AccountId); Date(store, "@date", request.Date.ToDateTime(TimeOnly.MinValue)); Id(store, "@user", actor.UserId); Text(store, "@time", DateTime.Now.ToString("O", CultureInfo.InvariantCulture), 50); Id(store, "@id", storeId);
                if (id == 0) storeId = Long(await store.ExecuteScalarAsync(token) ?? DBNull.Value); else if (await store.ExecuteNonQueryAsync(token) != 1) throw new ApiException(4091, "تغير السجل أثناء الحفظ.", null, 409);
            }
            await using var command = Command(connection, transaction, id == 0 ? "INSERT dbo.tblIncomAmanat(storeEntryID,percents,notes) OUTPUT INSERTED.id VALUES(@store,@percent,@notes)" : "UPDATE dbo.tblIncomAmanat SET percents=@percent,notes=@notes OUTPUT INSERTED.id WHERE id=@id AND storeEntryID=@store"); Id(command, "@store", storeId); Number(command, "@percent", request.Percent); Text(command, "@notes", notes, 2550); Id(command, "@id", id); var savedId = Long(await command.ExecuteScalarAsync(token) ?? DBNull.Value); return await ReadOneAsync(connection, transaction, IncomeSql + " WHERE i.id=@id", savedId, Income, token);
        }, ["materials", "tanks"], ct);
    }
    public Task<AmanatSpendDto> SaveAmanatSpendAsync(long id, AmanatSpendWrite request, UserContext actor, string key, CancellationToken ct)
    {
        actor.Demand("frmSpendMaterial", id == 0 ? "btnAddPump" : "btnPumpEdit"); Positive(request.AccountId, "accountId"); Positive(request.MaterialId, "materialId"); Positive(request.PumpId, "pumpId"); Positive(request.WorkerId, "workerId"); Quantity(request.Quantity, "quantity"); var target = Required(request.TargetName, "targetName", 1250); var carType = Optional(request.CarType, "carType", 1250); var carNumber = Optional(request.CarNumber, "carNumber", 1250); var driver = Optional(request.DriverName, "driverName", 1250); var phone = Optional(request.Phone, "phone", 50); var spendNumber = Optional(request.SpendNumber, "spendNumber", 50); var notes = Optional(request.Notes, "notes", 10000);
        return writes.ExecuteAsync(actor, $"station:amanat:spend:{(id == 0 ? "create" : "edit")}:{id}", key, request, async (connection, transaction, token) =>
        {
            await LockAsync(connection, transaction, EventsLock, token); await AccountAsync(connection, transaction, request.AccountId, token); await DemandAmanatAccountAsync(connection, transaction, actor, request.AccountId, "debit", token);
            var pump = await ReadOneAsync(connection, transaction, PumpsSql + " WHERE p.id=@id", request.PumpId, Pump, token); if (pump.MaterialId != request.MaterialId) throw new ApiException(4000, "المضخة لا تخص المادة المحددة.", "pumpId");
            await using (var link = Command(connection, transaction, "SELECT COUNT_BIG(*) FROM dbo.tblWorkersMaterials WITH(UPDLOCK,HOLDLOCK) WHERE workerID=@worker AND pumpID=@pump")) { Id(link, "@worker", request.WorkerId); Id(link, "@pump", request.PumpId); if (Long(await link.ExecuteScalarAsync(token) ?? DBNull.Value) != 1) throw new ApiException(4000, "العامل غير مرتبط بهذه المضخة أو الربط مكرر.", "workerId"); }
            long storeId = 0; decimal previousRead = pump.CurrentRead;
            if (id != 0)
            {
                var old = await ReadOneAsync(connection, transaction, SpendSql + " WHERE x.id=@id", id, Spend, token); VersionIs(request.Version, old.Version); if (!old.CanEdit) throw new ApiException(4091, "لا يمكن تغيير صرف أمانات مرتبط بفاتورة بيع.", null, 409); await OpenPeriodAsync(connection, transaction, old.Date, token); await DemandAmanatAccountAsync(connection, transaction, actor, old.AccountId, "debit", token); storeId = old.StoreEntryId; if (old.PumpId == request.PumpId && old.MaterialId == request.MaterialId) previousRead = old.PreviousRead; if (request.Date != old.Date) DifferentDate(request.Date, request.ConfirmDifferentDate);
            }
            else DifferentDate(request.Date, request.ConfirmDifferentDate);
            await OpenPeriodAsync(connection, transaction, request.Date, token);
            var balance = await AmanatBalanceCoreAsync(connection, transaction, request.AccountId, request.MaterialId, storeId, token);
            if (request.Quantity > balance.GrossQuantity && !request.ConfirmInsufficientStock) throw new ApiException(4090, "لا توجد كمية أمانات كافية لهذا الحساب؛ أكد المتابعة بالسالب أو عدّل الكمية.", "confirmInsufficientStock", 409);
            if (spendNumber.Length > 0)
            {
                await using var duplicate = Command(connection, transaction, "SELECT COUNT_BIG(*) FROM dbo.tblAmanatSpend WITH(UPDLOCK,HOLDLOCK) WHERE spendNumber=@number AND id<>@id"); Text(duplicate, "@number", spendNumber, 50); Id(duplicate, "@id", id); if (Long(await duplicate.ExecuteScalarAsync(token) ?? DBNull.Value) > 0) throw new ApiException(4092, "رقم أمر الصرف مستخدم بالفعل.", "spendNumber", 409);
            }
            var currentRead = previousRead + request.Quantity; Quantity(currentRead, "currentRead", true);
            await using (var store = Command(connection, transaction, id == 0 ? "INSERT dbo.tblAmanatStore(materialID,quantity,accountID,thedate,userID,EnterTime) OUTPUT INSERTED.id VALUES(@material,@quantity,@account,@date,@user,@time)" : "UPDATE dbo.tblAmanatStore SET materialID=@material,quantity=@quantity,accountID=@account,thedate=@date,userID=@user WHERE id=@id"))
            {
                Id(store, "@material", request.MaterialId); Number(store, "@quantity", -request.Quantity, 3); Id(store, "@account", request.AccountId); Date(store, "@date", request.Date.ToDateTime(TimeOnly.MinValue)); Id(store, "@user", actor.UserId); Text(store, "@time", DateTime.Now.ToString("O", CultureInfo.InvariantCulture), 50); Id(store, "@id", storeId); if (id == 0) storeId = Long(await store.ExecuteScalarAsync(token) ?? DBNull.Value); else if (await store.ExecuteNonQueryAsync(token) != 1) throw new ApiException(4091, "تغير السجل أثناء الحفظ.", null, 409);
            }
            await using var command = Command(connection, transaction, id == 0
                ? "INSERT dbo.tblAmanatSpend(storeEntryID,pumpID,perviousRead,currentRead,workerID,targetName,carType,carNumber,driverName,phone,spendNumber,notes,lastSellEntryID) OUTPUT INSERTED.id VALUES(@store,@pump,@previous,@current,@worker,@target,@carType,@carNumber,@driver,@phone,@number,@notes,0)"
                : "UPDATE dbo.tblAmanatSpend SET pumpID=@pump,perviousRead=@previous,currentRead=@current,workerID=@worker,targetName=@target,carType=@carType,carNumber=@carNumber,driverName=@driver,phone=@phone,spendNumber=@number,notes=@notes OUTPUT INSERTED.id WHERE id=@id AND storeEntryID=@store AND lastSellEntryID=0");
            Id(command, "@store", storeId); Id(command, "@pump", request.PumpId); Number(command, "@previous", previousRead, 3); Number(command, "@current", currentRead, 3); Id(command, "@worker", request.WorkerId); Text(command, "@target", target, 1250); Text(command, "@carType", carType, 1250); Text(command, "@carNumber", carNumber, 1250); Text(command, "@driver", driver, 1250); Text(command, "@phone", phone, 50); Text(command, "@number", spendNumber, 50); Text(command, "@notes", notes); Id(command, "@id", id); var savedId = Long(await command.ExecuteScalarAsync(token) ?? DBNull.Value); return await ReadOneAsync(connection, transaction, SpendSql + " WHERE x.id=@id", savedId, Spend, token);
        }, ["materials", "tanks", "pumps"], ct);
    }
    public Task<StationMutationDto> DeleteAmanatAsync(string kind, long id, StationDelete request, UserContext actor, string key, CancellationToken ct)
    {
        if (kind is not ("income" or "spend")) throw new ApiException(4040, "العملية غير موجودة.", "kind", 404); actor.Demand(kind == "income" ? "frmIncomMaterials" : "frmSpendMaterial", "btnPumpDelete"); Positive(id, "id"); Confirm(request.Confirm);
        return writes.ExecuteAsync(actor, $"station:amanat:{kind}:delete:{id}", key, request, async (connection, transaction, token) =>
        {
            await LockAsync(connection, transaction, EventsLock, token); long storeId, accountId; DateOnly date;
            if (kind == "income") { var old = await ReadOneAsync(connection, transaction, IncomeSql + " WHERE i.id=@id", id, Income, token); VersionIs(request.Version, old.Version); if (!old.CanEdit) throw new ApiException(4091, "لا يمكن إلغاء أمانات لها حركات لاحقة.", null, 409); storeId = old.StoreEntryId; accountId = old.AccountId; date = old.Date; }
            else { var old = await ReadOneAsync(connection, transaction, SpendSql + " WHERE x.id=@id", id, Spend, token); VersionIs(request.Version, old.Version); if (!old.CanEdit) throw new ApiException(4091, "لا يمكن إلغاء صرف أمانات مرتبط بفاتورة بيع.", null, 409); storeId = old.StoreEntryId; accountId = old.AccountId; date = old.Date; }
            await OpenPeriodAsync(connection, transaction, date, token); await DemandAmanatAccountAsync(connection, transaction, actor, accountId, kind == "income" ? "credit" : "debit", token);
            await using var command = Command(connection, transaction, kind == "income" ? "DELETE dbo.tblIncomAmanat WHERE id=@id AND storeEntryID=@store; DELETE dbo.tblAmanatStore WHERE id=@store" : "DELETE dbo.tblAmanatSpend WHERE id=@id AND storeEntryID=@store AND lastSellEntryID=0; IF @@ROWCOUNT<>1 RAISERROR(N'تغيرت حالة صرف الأمانات.',16,1); DELETE dbo.tblAmanatStore WHERE id=@store"); Id(command, "@id", id); Id(command, "@store", storeId); await command.ExecuteNonQueryAsync(token); return new StationMutationDto(id, true);
        }, ["materials", "tanks", "pumps"], ct);
    }
}

