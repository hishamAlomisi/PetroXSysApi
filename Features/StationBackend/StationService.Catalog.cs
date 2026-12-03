using System.Data;
using System.Globalization;
using System.Numerics;
using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;
using static PetroX.Api.Features.StationBackend.StationSql;

namespace PetroX.Api.Features.StationBackend;

public sealed partial class StationService(Db db, BackendWriteRunner writes, BackendCache cache)
{
    private const string SetupForm = "frmPumps";
    private const string MaterialsSql = "SELECT id,materialName,COALESCE(materialPrice,0) price,COALESCE(storageID,0) storageID,COALESCE(note,'') note FROM dbo.tblMaterials";
    private const string PumpsSql = "SELECT p.id,p.pumpName,p.materialID,COALESCE(m.materialName,'') materialName,p.currentRead,p.portsCount,COALESCE(p.note,'') note FROM dbo.tblPumps p LEFT JOIN dbo.tblMaterials m ON m.id=p.materialID";
    private const string WorkersSql = "SELECT w.id,w.workerName,w.workTime,COALESCE(t.workTime,'') workTimeName,w.accountID,COALESCE(w.phone,'') phone,COALESCE(w.note,'') note FROM dbo.tblWorkers w LEFT JOIN dbo.tblWorkTimes t ON t.id=w.workTime";
    private const string LinksSql = "SELECT l.id,l.workerID,COALESCE(w.workerName,'') workerName,l.pumpID,COALESCE(p.pumpName,'') pumpName,COALESCE(l.note,'') note FROM dbo.tblWorkersMaterials l LEFT JOIN dbo.tblWorkers w ON w.id=l.workerID LEFT JOIN dbo.tblPumps p ON p.id=l.pumpID";
    private static MaterialDto Material(SqlDataReader r) { var dto = new MaterialDto(Long(r["id"]), String(r["materialName"]), Decimal(r["price"]), Long(r["storageID"]), String(r["note"]), ""); return dto with { Version = Version(dto) }; }
    private static PumpDto Pump(SqlDataReader r) { var dto = new PumpDto(Long(r["id"]), String(r["pumpName"]), Long(r["materialID"]), String(r["materialName"]), Decimal(r["currentRead"]), (int)Decimal(r["portsCount"]), String(r["note"]), ""); return dto with { Version = Version(dto) }; }
    private static WorkerDto Worker(SqlDataReader r) { var dto = new WorkerDto(Long(r["id"]), String(r["workerName"]), Long(r["workTime"]), String(r["workTimeName"]), Long(r["accountID"]), String(r["phone"]), String(r["note"]), ""); return dto with { Version = Version(dto) }; }
    private static WorkerPumpDto Link(SqlDataReader r) { var dto = new WorkerPumpDto(Long(r["id"]), Long(r["workerID"]), String(r["workerName"]), Long(r["pumpID"]), String(r["pumpName"]), String(r["note"]), ""); return dto with { Version = Version(dto) }; }

    private async Task<IReadOnlyList<T>> ReadCatalogAsync<T>(string sql, Func<SqlDataReader, T> convert, CancellationToken ct)
    {
        await using var connection = await db.OpenAsync(ct); await using var command = Command(connection, null, sql);
        await using var reader = await command.ExecuteReaderAsync(ct); var rows = new List<T>();
        while (await reader.ReadAsync(ct)) rows.Add(convert(reader)); return rows.AsReadOnly();
    }
    private static async Task<T> ReadOneAsync<T>(SqlConnection connection, SqlTransaction transaction, string sql, long id, Func<SqlDataReader, T> convert, CancellationToken ct)
    {
        await using var command = Command(connection, transaction, sql); Id(command, "@id", id);
        await using var reader = await command.ExecuteReaderAsync(ct); if (!await reader.ReadAsync(ct)) throw new ApiException(4040, "السجل غير موجود.", "id", 404); return convert(reader);
    }
    public Task<IReadOnlyList<MaterialDto>> MaterialsAsync(UserContext actor, CancellationToken ct)
    {
        actor.Demand(SetupForm); return cache.GetAsync<IReadOnlyList<MaterialDto>>(db.CacheScope, "materials", "station:all", token => ReadCatalogAsync(MaterialsSql + " ORDER BY materialName,id", Material, token), ct);
    }
    public Task<IReadOnlyList<PumpDto>> PumpsAsync(UserContext actor, CancellationToken ct)
    {
        actor.Demand(SetupForm); return ReadCatalogAsync(PumpsSql + " ORDER BY p.pumpName,p.id", Pump, ct);
    }
    public Task<IReadOnlyList<WorkerDto>> WorkersAsync(UserContext actor, CancellationToken ct)
    {
        actor.Demand(SetupForm); return cache.GetAsync<IReadOnlyList<WorkerDto>>(db.CacheScope, "workers", "station:all", token => ReadCatalogAsync(WorkersSql + " ORDER BY w.workerName,w.id", Worker, token), ct);
    }
    public Task<IReadOnlyList<WorkerPumpDto>> WorkerPumpsAsync(UserContext actor, CancellationToken ct)
    {
        actor.Demand(SetupForm); return cache.GetAsync<IReadOnlyList<WorkerPumpDto>>(db.CacheScope, "workers", "station:links", token => ReadCatalogAsync(LinksSql + " ORDER BY w.workerName,p.pumpName,l.id", Link, token), ct);
    }

    private static async Task UniqueNameAsync(SqlConnection connection, SqlTransaction transaction, string table, string column, string name, long id, CancellationToken ct)
    {
        // The only callers are the fixed catalog operations below; SQL identifiers never come from a request.
        await using var command = Command(connection, transaction, $"SELECT COUNT_BIG(*) FROM dbo.{table} WITH(UPDLOCK,HOLDLOCK) WHERE {column}=@name AND id<>@id");
        Text(command, "@name", name, 250); Id(command, "@id", id);
        if (Long(await command.ExecuteScalarAsync(ct) ?? DBNull.Value) > 0) throw new ApiException(4092, "الاسم مستخدم بالفعل.", "name", 409);
    }
    public Task<MaterialDto> SaveMaterialAsync(long id, MaterialWrite request, UserContext actor, string key, CancellationToken ct)
    {
        actor.Demand(SetupForm, id == 0 ? "btnMaterialAdd" : "btnMaterialEdit");
        var name = Required(request.Name, "name"); var notes = Optional(request.Notes, "notes", 10000); Positive(request.StorageAccountId, "storageAccountId"); Quantity(request.Price, "price", true, 4);
        return writes.ExecuteAsync(actor, $"station:materials:{(id == 0 ? "create" : "edit")}:{id}", key, request, async (connection, transaction, token) =>
        {
            await LockAsync(connection, transaction, EventsLock, token); await UniqueNameAsync(connection, transaction, "tblMaterials", "materialName", name, id, token);
            await AccountAsync(connection, transaction, request.StorageAccountId, token, "1237");
            if (id != 0)
            {
                var previous = await ReadOneAsync(connection, transaction, MaterialsSql + " WHERE id=@id", id, Material, token); VersionIs(request.Version, previous.Version);
                if (previous.StorageAccountId != request.StorageAccountId)
                    await NoReferencesAsync(connection, transaction, "SELECT COUNT_BIG(*) FROM dbo.tblStation_EntriesDetails WITH(UPDLOCK,HOLDLOCK) WHERE materialID=@id", id, token);
            }
            await using var command = Command(connection, transaction, id == 0
                ? "INSERT dbo.tblMaterials(materialName,materialPrice,storageID,note,userID,EnterTime) OUTPUT INSERTED.id VALUES(@name,@price,@storage,@notes,@user,@time)"
                : "UPDATE dbo.tblMaterials SET materialName=@name,materialPrice=@price,storageID=@storage,note=@notes,userID=@user,EnterTime=@time OUTPUT INSERTED.id WHERE id=@id");
            Text(command, "@name", name, 150); Number(command, "@price", request.Price); Id(command, "@storage", request.StorageAccountId); Text(command, "@notes", notes); Id(command, "@user", actor.UserId); Text(command, "@time", DateTime.Now.ToString("O", CultureInfo.InvariantCulture), 50); Id(command, "@id", id);
            var savedId = Long(await command.ExecuteScalarAsync(token) ?? DBNull.Value);
            return await ReadOneAsync(connection, transaction, MaterialsSql + " WHERE id=@id", savedId, Material, token);
        }, ["materials", "pumps", "tanks"], ct);
    }
    public Task<PumpDto> SavePumpAsync(long id, PumpWrite request, UserContext actor, string key, CancellationToken ct)
    {
        actor.Demand(SetupForm, id == 0 ? "btnAddPump" : "btnPumpEdit"); var name = Required(request.Name, "name"); var notes = Optional(request.Notes, "notes", 10000);
        Positive(request.MaterialId, "materialId"); Quantity(request.CurrentRead, "currentRead", true); if (request.PortsCount is < 1 or > 100) throw new ApiException(4000, "عدد المنافذ غير صالح.", "portsCount");
        return writes.ExecuteAsync(actor, $"station:pumps:{(id == 0 ? "create" : "edit")}:{id}", key, request, async (connection, transaction, token) =>
        {
            await LockAsync(connection, transaction, EventsLock, token); await UniqueNameAsync(connection, transaction, "tblPumps", "pumpName", name, id, token);
            await ExistsAsync(connection, transaction, "SELECT COUNT_BIG(*) FROM dbo.tblMaterials WITH(UPDLOCK,HOLDLOCK) WHERE id=@id", request.MaterialId, "materialId", token);
            if (id != 0)
            {
                var previous = await ReadOneAsync(connection, transaction, PumpsSql + " WHERE p.id=@id", id, Pump, token); VersionIs(request.Version, previous.Version);
                if (previous.MaterialId != request.MaterialId || previous.CurrentRead != request.CurrentRead)
                    await NoReferencesAsync(connection, transaction, "SELECT (SELECT COUNT_BIG(*) FROM dbo.tblStation_DailySalse WITH(UPDLOCK,HOLDLOCK) WHERE pumpID=@id)+(SELECT COUNT_BIG(*) FROM dbo.tblAmanatSpend WITH(UPDLOCK,HOLDLOCK) WHERE pumpID=@id)+(SELECT COUNT_BIG(*) FROM dbo.tblStation_TankPumpLinkHistory WITH(UPDLOCK,HOLDLOCK) WHERE pumpID=@id AND isDeleted=0)", id, token);
            }
            await using var command = Command(connection, transaction, id == 0
                ? "INSERT dbo.tblPumps(pumpName,materialID,currentRead,portsCount,note,userID,EnterTime) OUTPUT INSERTED.id VALUES(@name,@material,@read,@ports,@notes,@user,@time)"
                : "UPDATE dbo.tblPumps SET pumpName=@name,materialID=@material,currentRead=@read,portsCount=@ports,note=@notes,userID=@user,EnterTime=@time OUTPUT INSERTED.id WHERE id=@id");
            Text(command, "@name", name, 150); Id(command, "@material", request.MaterialId); Number(command, "@read", request.CurrentRead, 3); Number(command, "@ports", request.PortsCount, 0); Text(command, "@notes", notes); Id(command, "@user", actor.UserId); Text(command, "@time", DateTime.Now.ToString("O", CultureInfo.InvariantCulture), 50); Id(command, "@id", id);
            var savedId = Long(await command.ExecuteScalarAsync(token) ?? DBNull.Value); return await ReadOneAsync(connection, transaction, PumpsSql + " WHERE p.id=@id", savedId, Pump, token);
        }, ["pumps", "workers", "tanks"], ct);
    }
    public Task<WorkerDto> SaveWorkerAsync(long id, WorkerWrite request, UserContext actor, string key, CancellationToken ct)
    {
        actor.Demand(SetupForm, id == 0 ? "btnWorkerAdd" : "btnWorkerEdit"); var name = Required(request.Name, "name", 150); var phone = Optional(request.Phone, "phone", 50); var notes = Optional(request.Notes, "notes", 10000); Positive(request.WorkTimeId, "workTimeId");
        return writes.ExecuteAsync(actor, $"station:workers:{(id == 0 ? "create" : "edit")}:{id}", key, request, async (connection, transaction, token) =>
        {
            await LockAsync(connection, transaction, EventsLock, token); await LockAsync(connection, transaction, "petrox_api.accounts.numbering", token); await UniqueNameAsync(connection, transaction, "tblWorkers", "workerName", name, id, token);
            await ExistsAsync(connection, transaction, "SELECT COUNT_BIG(*) FROM dbo.tblWorkTimes WITH(UPDLOCK,HOLDLOCK) WHERE id=@id", request.WorkTimeId, "workTimeId", token);
            long accountId;
            if (id != 0)
            {
                var previous = await ReadOneAsync(connection, transaction, WorkersSql + " WHERE w.id=@id", id, Worker, token); VersionIs(request.Version, previous.Version); accountId = previous.AccountId;
                await UniqueNameAsync(connection, transaction, "tblAccounts", "AccountName", name, accountId, token);
                await using var account = Command(connection, transaction, "UPDATE dbo.tblAccounts SET AccountName=@name WHERE id=@id AND FatherNumber='12331' AND AccountType='فرعي'"); Text(account, "@name", name, 150); Id(account, "@id", accountId);
                if (await account.ExecuteNonQueryAsync(token) != 1) throw new ApiException(4091, "حساب العامل غير متطابق؛ راجع دليل الحسابات.", "accountId", 409);
            }
            else
            {
                await using var existing = Command(connection, transaction, "SELECT id,FatherNumber,AccountType FROM dbo.tblAccounts WITH(UPDLOCK,HOLDLOCK) WHERE AccountName=@name"); Text(existing, "@name", name, 150); await using var reader = await existing.ExecuteReaderAsync(token);
                if (await reader.ReadAsync(token))
                {
                    accountId = Long(reader["id"]); if (String(reader["FatherNumber"]) != "12331" || String(reader["AccountType"]) != "فرعي") throw new ApiException(4092, "يوجد حساب بالاسم نفسه خارج حسابات العمال.", "name", 409);
                    if (await reader.ReadAsync(token)) throw new ApiException(4092, "اسم حساب العامل مكرر في الدليل؛ صحح التكرار أولاً.", "name", 409);
                    await reader.DisposeAsync();
                }
                else
                {
                    await reader.DisposeAsync(); await using var father = Command(connection, transaction, "SELECT TOP(1) id FROM dbo.tblAccounts WITH(UPDLOCK,HOLDLOCK) WHERE AccountNumber='12331' AND AccountType<>'فرعي'");
                    var fatherId = Long(await father.ExecuteScalarAsync(token) ?? DBNull.Value); if (fatherId <= 0) throw new ApiException(4091, "حساب العمال الرئيسي 12331 غير موجود.", "accountId", 409);
                    var number = new BigInteger(123311); await using var numbers = Command(connection, transaction, "SELECT AccountNumber FROM dbo.tblAccounts WITH(UPDLOCK,HOLDLOCK) WHERE FatherNumber='12331'"); await using var numberReader = await numbers.ExecuteReaderAsync(token);
                    while (await numberReader.ReadAsync(token)) if (BigInteger.TryParse(String(numberReader[0]), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= number) number = n + 1;
                    await numberReader.DisposeAsync(); var numberText = number.ToString(CultureInfo.InvariantCulture); if (numberText.Length > 50) throw new ApiException(4091, "تعذر ترقيم حساب العامل.", "accountId", 409);
                    await using var insertAccount = Command(connection, transaction, "INSERT dbo.tblAccounts(FatherNumber,AccountName,AccountNumber,AccountType,AccountReference,GroupID,System,FatherID,EnterTime,UserID) OUTPUT INSERTED.id VALUES('12331',@name,@number,'فرعي','الميزانية العمومية',1,0,0,@time,@user)");
                    Text(insertAccount, "@name", name, 150); Text(insertAccount, "@number", numberText, 50); Text(insertAccount, "@time", DateTime.Now.ToString("O", CultureInfo.InvariantCulture), 50); Id(insertAccount, "@user", actor.UserId); accountId = Long(await insertAccount.ExecuteScalarAsync(token) ?? DBNull.Value);
                }
                await NoReferencesAsync(connection, transaction, "SELECT COUNT_BIG(*) FROM dbo.tblWorkers WITH(UPDLOCK,HOLDLOCK) WHERE accountID=@id", accountId, token);
            }
            await using var command = Command(connection, transaction, id == 0
                ? "INSERT dbo.tblWorkers(workerName,phone,workTime,accountID,note,userID,EnterTime) OUTPUT INSERTED.id VALUES(@name,@phone,@timeId,@account,@notes,@user,@time)"
                : "UPDATE dbo.tblWorkers SET workerName=@name,phone=@phone,workTime=@timeId,note=@notes,userID=@user,EnterTime=@time OUTPUT INSERTED.id WHERE id=@id");
            Text(command, "@name", name, 250); Text(command, "@phone", phone, 50); Id(command, "@timeId", request.WorkTimeId); Id(command, "@account", accountId); Text(command, "@notes", notes); Id(command, "@user", actor.UserId); Text(command, "@time", DateTime.Now.ToString("O", CultureInfo.InvariantCulture), 50); Id(command, "@id", id);
            var savedId = Long(await command.ExecuteScalarAsync(token) ?? DBNull.Value); return await ReadOneAsync(connection, transaction, WorkersSql + " WHERE w.id=@id", savedId, Worker, token);
        }, ["workers", "accounts"], ct);
    }
    public Task<WorkerPumpDto> SaveWorkerPumpAsync(long id, WorkerPumpWrite request, UserContext actor, string key, CancellationToken ct)
    {
        actor.Demand(SetupForm, id == 0 ? "btnAddLink" : "btnEditLink"); Positive(request.WorkerId, "workerId"); Positive(request.PumpId, "pumpId"); var notes = Optional(request.Notes, "notes", 10000);
        return writes.ExecuteAsync(actor, $"station:worker-pumps:{(id == 0 ? "create" : "edit")}:{id}", key, request, async (connection, transaction, token) =>
        {
            await LockAsync(connection, transaction, EventsLock, token);
            await ExistsAsync(connection, transaction, "SELECT COUNT_BIG(*) FROM dbo.tblWorkers WITH(UPDLOCK,HOLDLOCK) WHERE id=@id", request.WorkerId, "workerId", token);
            await ExistsAsync(connection, transaction, "SELECT COUNT_BIG(*) FROM dbo.tblPumps WITH(UPDLOCK,HOLDLOCK) WHERE id=@id", request.PumpId, "pumpId", token);
            if (id != 0) { var previous = await ReadOneAsync(connection, transaction, LinksSql + " WHERE l.id=@id", id, Link, token); VersionIs(request.Version, previous.Version); }
            await using var duplicate = Command(connection, transaction, "SELECT COUNT_BIG(*) FROM dbo.tblWorkersMaterials WITH(UPDLOCK,HOLDLOCK) WHERE workerID=@worker AND pumpID=@pump AND id<>@id"); Id(duplicate, "@worker", request.WorkerId); Id(duplicate, "@pump", request.PumpId); Id(duplicate, "@id", id);
            if (Long(await duplicate.ExecuteScalarAsync(token) ?? DBNull.Value) > 0) throw new ApiException(4092, "ربط العامل والمضخة موجود بالفعل.", "workerId", 409);
            await using var command = Command(connection, transaction, id == 0
                ? "INSERT dbo.tblWorkersMaterials(workerID,pumpID,note,userID,EnterTime) OUTPUT INSERTED.id VALUES(@worker,@pump,@notes,@user,@time)"
                : "UPDATE dbo.tblWorkersMaterials SET workerID=@worker,pumpID=@pump,note=@notes,userID=@user,EnterTime=@time OUTPUT INSERTED.id WHERE id=@id");
            Id(command, "@worker", request.WorkerId); Id(command, "@pump", request.PumpId); Text(command, "@notes", notes); Id(command, "@user", actor.UserId); Text(command, "@time", DateTime.Now.ToString("O", CultureInfo.InvariantCulture), 50); Id(command, "@id", id);
            var savedId = Long(await command.ExecuteScalarAsync(token) ?? DBNull.Value); return await ReadOneAsync(connection, transaction, LinksSql + " WHERE l.id=@id", savedId, Link, token);
        }, ["workers", "pumps"], ct);
    }

    public Task<StationMutationDto> DeleteCatalogAsync(string kind, long id, StationDelete request, UserContext actor, string key, CancellationToken ct)
    {
        Positive(id, "id"); Confirm(request.Confirm);
        var definition = kind switch
        {
            "materials" => ("btnMaterialDelete", "tblMaterials", MaterialsSql + " WHERE id=@id", "SELECT (SELECT COUNT_BIG(*) FROM dbo.tblStation_EntriesDetails WITH(UPDLOCK,HOLDLOCK) WHERE materialID=@id)+(SELECT COUNT_BIG(*) FROM dbo.tblPumps WITH(UPDLOCK,HOLDLOCK) WHERE materialID=@id)+(SELECT COUNT_BIG(*) FROM dbo.tblAmanatStore WITH(UPDLOCK,HOLDLOCK) WHERE materialID=@id)+(SELECT COUNT_BIG(*) FROM dbo.tblStation_Tanks WITH(UPDLOCK,HOLDLOCK) WHERE materialID=@id)"),
            "pumps" => ("btnPumpDelete", "tblPumps", PumpsSql + " WHERE p.id=@id", "SELECT (SELECT COUNT_BIG(*) FROM dbo.tblStation_DailySalse WITH(UPDLOCK,HOLDLOCK) WHERE pumpID=@id)+(SELECT COUNT_BIG(*) FROM dbo.tblAmanatSpend WITH(UPDLOCK,HOLDLOCK) WHERE pumpID=@id)+(SELECT COUNT_BIG(*) FROM dbo.tblStation_TankPumpLinkHistory WITH(UPDLOCK,HOLDLOCK) WHERE pumpID=@id AND isDeleted=0)"),
            "workers" => ("btnWorkerDelete", "tblWorkers", WorkersSql + " WHERE w.id=@id", "SELECT (SELECT COUNT_BIG(*) FROM dbo.tblStation_DailySalse WITH(UPDLOCK,HOLDLOCK) WHERE workerID=@id)+(SELECT COUNT_BIG(*) FROM dbo.tblAmanatSpend WITH(UPDLOCK,HOLDLOCK) WHERE workerID=@id)"),
            "worker-pumps" => ("btnDeleteLink", "tblWorkersMaterials", LinksSql + " WHERE l.id=@id", "SELECT 0"),
            _ => throw new ApiException(4040, "النوع غير موجود.", "kind", 404)
        };
        actor.Demand(SetupForm, definition.Item1);
        return writes.ExecuteAsync(actor, $"station:{kind}:delete:{id}", key, request, async (connection, transaction, token) =>
        {
            await LockAsync(connection, transaction, EventsLock, token); long accountId = 0;
            var currentVersion = kind switch
            {
                "materials" => (await ReadOneAsync(connection, transaction, definition.Item3, id, Material, token)).Version,
                "pumps" => (await ReadOneAsync(connection, transaction, definition.Item3, id, Pump, token)).Version,
                "workers" => await WorkerVersion(),
                _ => (await ReadOneAsync(connection, transaction, definition.Item3, id, Link, token)).Version
            };
            async Task<string> WorkerVersion() { var worker = await ReadOneAsync(connection, transaction, definition.Item3, id, Worker, token); accountId = worker.AccountId; return worker.Version; }
            VersionIs(request.Version, currentVersion); await NoReferencesAsync(connection, transaction, definition.Item4, id, token);
            if (kind == "workers")
            {
                await NoReferencesAsync(connection, transaction, "SELECT COUNT_BIG(*) FROM dbo.tblEntriesDetails WITH(UPDLOCK,HOLDLOCK) WHERE accountID=@id", accountId, token);
                await using var links = Command(connection, transaction, "DELETE dbo.tblWorkersMaterials WHERE workerID=@id"); Id(links, "@id", id); await links.ExecuteNonQueryAsync(token);
            }
            if (kind == "pumps") { await using var links = Command(connection, transaction, "DELETE dbo.tblWorkersMaterials WHERE pumpID=@id"); Id(links, "@id", id); await links.ExecuteNonQueryAsync(token); }
            await using var command = Command(connection, transaction, $"DELETE dbo.{definition.Item2} WHERE id=@id"); Id(command, "@id", id); if (await command.ExecuteNonQueryAsync(token) != 1) throw new ApiException(4091, "تغير السجل أثناء الإلغاء.", "id", 409);
            if (kind == "workers") { await using var account = Command(connection, transaction, "DELETE dbo.tblAccounts WHERE id=@id AND FatherNumber='12331' AND AccountType='فرعي' AND System=0"); Id(account, "@id", accountId); if (await account.ExecuteNonQueryAsync(token) != 1) throw new ApiException(4091, "حساب العامل مستخدم أو محمي؛ لم يتم حذف العامل.", "accountId", 409); }
            return new StationMutationDto(id, true);
        }, ["materials", "pumps", "workers", "accounts", "tanks"], ct);
    }
}


