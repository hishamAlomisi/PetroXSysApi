using System.Data;
using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;
using static PetroX.Api.Features.StationBackend.StationSql;

namespace PetroX.Api.Features.StationBackend;

public sealed partial class StationService
{
    private const string TanksSql = "SELECT t.id,t.tankName,t.materialID,COALESCE(m.materialName,'') materialName,t.capacityLiters,CAST(COALESCE(b.balance,0) AS decimal(28,9)) availableLiters FROM dbo.tblStation_Tanks t LEFT JOIN dbo.tblMaterials m ON m.id=t.materialID OUTER APPLY(SELECT SUM(direction*quantityLiters) balance FROM dbo.tblStation_TankMovements WHERE tankID=t.id) b";
    private static TankDto Tank(SqlDataReader r) { var dto = new TankDto(Long(r["id"]), String(r["tankName"]), Long(r["materialID"]), String(r["materialName"]), Decimal(r["capacityLiters"]), Decimal(r["availableLiters"]), ""); return dto with { Version = Version(dto) }; }
    public Task<IReadOnlyList<TankDto>> TanksAsync(UserContext actor, CancellationToken ct)
    {
        actor.Demand("frm_TanksSetup"); return ReadCatalogAsync(TanksSql + " ORDER BY t.tankName,t.id", Tank, ct);
    }
    public async Task<decimal> MaterialStockAsync(long materialId, DateOnly? asOf, UserContext actor, CancellationToken ct)
    {
        actor.Demand("frm_TanksSetup", "btnFetchStock"); Positive(materialId, "materialId");
        await using var connection = await db.OpenAsync(ct); await using var command = Command(connection, null, "SELECT CAST(COALESCE(s.liters,0)+COALESCE(a.liters,0) AS decimal(28,9)) FROM dbo.tblMaterials m OUTER APPLY(SELECT SUM(ed.quitity) liters FROM dbo.tblStation_EntriesDetails ed JOIN dbo.tblEntries en ON en.id=ed.entryID WHERE ed.materialID=m.id AND en.theDate<=@date) s OUTER APPLY(SELECT SUM(a.quantity) liters FROM dbo.tblAmanatStore a JOIN dbo.tblAccounts ac ON ac.id=a.accountID WHERE a.materialID=m.id AND a.theDate<=@date) a WHERE m.id=@id");
        Id(command, "@id", materialId); Date(command, "@date", (asOf ?? DateOnly.FromDateTime(DateTime.Today)).ToDateTime(TimeOnly.MinValue)); var result = await command.ExecuteScalarAsync(ct);
        if (result is null or DBNull) throw new ApiException(4040, "المادة غير موجودة.", "materialId", 404); return Decimal(result);
    }
    public Task<TankDto> SaveTankAsync(long id, TankWrite request, UserContext actor, string key, CancellationToken ct)
    {
        actor.Demand("frm_TanksSetup", "btnSave"); var name = Required(request.Name, "name"); Positive(request.MaterialId, "materialId"); Quantity(request.CapacityLiters, "capacityLiters"); Quantity(request.AvailableLiters, "availableLiters", true);
        if (request.AvailableLiters > request.CapacityLiters) throw new ApiException(4000, "الكمية المتوفرة تتجاوز سعة الخزان.", "availableLiters");
        return writes.ExecuteAsync(actor, $"station:tanks:{(id == 0 ? "create" : "edit")}:{id}", key, request, async (connection, transaction, token) =>
        {
            await LockAsync(connection, transaction, EventsLock, token); await UniqueNameAsync(connection, transaction, "tblStation_Tanks", "tankName", name, id, token);
            await ExistsAsync(connection, transaction, "SELECT COUNT_BIG(*) FROM dbo.tblMaterials WITH(UPDLOCK,HOLDLOCK) WHERE id=@id", request.MaterialId, "materialId", token);
            TankDto? previous = null;
            if (id != 0)
            {
                previous = await ReadOneAsync(connection, transaction, TanksSql + " WHERE t.id=@id", id, Tank, token); VersionIs(request.Version, previous.Version);
                if (previous.MaterialId != request.MaterialId) await NoReferencesAsync(connection, transaction, "SELECT COUNT_BIG(*) FROM dbo.tblStation_TankMovements WITH(UPDLOCK,HOLDLOCK) WHERE tankID=@id", id, token);
            }
            await using var command = Command(connection, transaction, id == 0
                ? "INSERT dbo.tblStation_Tanks(tankName,materialID,capacityLiters,availableLiters) OUTPUT INSERTED.id VALUES(@name,@material,@capacity,@available)"
                : "UPDATE dbo.tblStation_Tanks SET tankName=@name,materialID=@material,capacityLiters=@capacity,availableLiters=@available,UpdatedAt=GETDATE() OUTPUT INSERTED.id WHERE id=@id");
            Text(command, "@name", name, 150, true); Id(command, "@material", request.MaterialId); Number(command, "@capacity", request.CapacityLiters, 3); Number(command, "@available", request.AvailableLiters, 3); Id(command, "@id", id);
            var savedId = Long(await command.ExecuteScalarAsync(token) ?? DBNull.Value); var delta = request.AvailableLiters - (previous?.AvailableLiters ?? 0);
            if (delta != 0) await TankMovementAsync(connection, transaction, savedId, request.MaterialId, Math.Sign(delta), Math.Abs(delta), DateTime.Now, id == 0 ? "رصيد افتتاحي" : "تسوية الخزانات", null, null, actor.UserId, id == 0 ? "الكمية المدخلة عند إنشاء الخزان" : "تعديل الكمية المتوفرة من شاشة تهيئة الخزانات", token);
            return await ReadOneAsync(connection, transaction, TanksSql + " WHERE t.id=@id", savedId, Tank, token);
        }, ["tanks"], ct);
    }
    private static async Task TankMovementAsync(SqlConnection connection, SqlTransaction transaction, long tankId, long materialId, int direction, decimal quantity, DateTime date, string method, long? relatedId, Guid? operationId, long actorId, string notes, CancellationToken ct)
    {
        await using var command = Command(connection, transaction, "INSERT dbo.tblStation_TankMovements(tankID,materialID,direction,quantityLiters,movementDate,movementMethod,relatedTankID,operationID,userID,notes) VALUES(@tank,@material,@direction,@quantity,@date,@method,@related,@operation,@user,@notes)");
        Id(command, "@tank", tankId); Id(command, "@material", materialId); command.Parameters.Add("@direction", SqlDbType.SmallInt).Value = direction; Number(command, "@quantity", quantity, 9); Date(command, "@date", date); Text(command, "@method", method, 100, true); Id(command, "@related", relatedId); command.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = operationId.HasValue ? operationId.Value : DBNull.Value; Id(command, "@user", actorId); Text(command, "@notes", notes, 250, true); await command.ExecuteNonQueryAsync(ct);
    }
    public async Task<TankTransferDraft> TransferDraftAsync(long sourceTankId,long targetTankId,UserContext actor,CancellationToken ct)
    {
        actor.Demand("frm_TankTransfer");Positive(sourceTankId,"sourceTankId");Positive(targetTankId,"targetTankId");
        if(sourceTankId==targetTankId)throw new ApiException(4000,"اختر خزان هدف مختلفاً.","targetTankId");
        await using var connection=await db.OpenAsync(ct);await using var transaction=(SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await LockAsync(connection,transaction,EventsLock,ct);
        var first=await ReadOneAsync(connection,transaction,TanksSql+" WHERE t.id=@id",Math.Min(sourceTankId,targetTankId),Tank,ct);
        var second=await ReadOneAsync(connection,transaction,TanksSql+" WHERE t.id=@id",Math.Max(sourceTankId,targetTankId),Tank,ct);
        var source=first.Id==sourceTankId?first:second;var target=first.Id==targetTankId?first:second;
        if(source.MaterialId!=target.MaterialId)throw new ApiException(4000,"لا يمكن التفريغ بين مادّتين مختلفتين.","targetTankId");
        var result=new TankTransferDraft(sourceTankId,targetTankId,source.MaterialId,source.AvailableLiters,target.AvailableLiters,Math.Max(0,Math.Min(source.AvailableLiters,target.CapacityLiters-target.AvailableLiters)),source.Version,target.Version);
        await transaction.CommitAsync(ct);return result;
    }
    public Task<TankTransferDto> TransferTanksAsync(TankTransferWrite request, UserContext actor, string key, CancellationToken ct)
    {
        actor.Demand("frm_TankTransfer", "btnTransfer"); Positive(request.SourceTankId, "sourceTankId"); Positive(request.TargetTankId, "targetTankId"); Quantity(request.QuantityLiters, "quantityLiters"); var notes = Optional(request.Notes, "notes", 250);
        if (request.SourceTankId == request.TargetTankId) throw new ApiException(4000, "اختر خزان هدف مختلفاً.", "targetTankId");
        return writes.ExecuteAsync(actor, "station:tanks:transfer:create", key, request, async (connection, transaction, token) =>
        {
            await LockAsync(connection, transaction, EventsLock, token);
            var first = await ReadOneAsync(connection, transaction, TanksSql + " WHERE t.id=@id", Math.Min(request.SourceTankId, request.TargetTankId), Tank, token);
            var second = await ReadOneAsync(connection, transaction, TanksSql + " WHERE t.id=@id", Math.Max(request.SourceTankId, request.TargetTankId), Tank, token);
            var source = first.Id == request.SourceTankId ? first : second; var target = first.Id == request.TargetTankId ? first : second;
            VersionIs(request.SourceVersion, source.Version); VersionIs(request.TargetVersion, target.Version);
            if (source.MaterialId != target.MaterialId) throw new ApiException(4000, "لا يمكن التفريغ بين مادّتين مختلفتين.", "targetTankId");
            if (source.AvailableLiters < request.QuantityLiters) throw new ApiException(4091, "كمية التفريغ تتجاوز رصيد الخزان المصدر.", "quantityLiters", 409);
            if (target.CapacityLiters - target.AvailableLiters < request.QuantityLiters) throw new ApiException(4091, "كمية التفريغ تتجاوز السعة المتبقية في الخزان الهدف.", "quantityLiters", 409);
            var operation = Guid.Parse(key); var date = DateTime.Now;
            await TankMovementAsync(connection, transaction, source.Id, source.MaterialId, -1, request.QuantityLiters, date, "تفريغ إلى خزان آخر", target.Id, operation, actor.UserId, notes, token);
            await TankMovementAsync(connection, transaction, target.Id, target.MaterialId, 1, request.QuantityLiters, date, "تفريغ من خزان آخر", source.Id, operation, actor.UserId, notes, token);
            await using var command = Command(connection, transaction, "UPDATE dbo.tblStation_Tanks SET availableLiters=CASE WHEN id=@source THEN @sourceBalance ELSE @targetBalance END,UpdatedAt=GETDATE() WHERE id IN(@source,@target)");
            Id(command, "@source", source.Id); Id(command, "@target", target.Id); Number(command, "@sourceBalance", source.AvailableLiters - request.QuantityLiters, 3); Number(command, "@targetBalance", target.AvailableLiters + request.QuantityLiters, 3);
            if (await command.ExecuteNonQueryAsync(token) != 2) throw new ApiException(4091, "تعذر تحديث الخزانين؛ لم تُحفظ العملية.", null, 409);
            return new TankTransferDto(operation, source.Id, target.Id, request.QuantityLiters, source.AvailableLiters - request.QuantityLiters, target.AvailableLiters + request.QuantityLiters);
        }, ["tanks"], ct);
    }
    private static TankTransferRecord TransferRecord(SqlDataReader reader)
    {
        var row = new TankTransferRecord(Long(reader["id"]), (DateTime)reader["movementDate"],
            Long(reader["sourceTankId"]), Long(reader["targetTankId"]), String(reader["sourceName"]),
            String(reader["targetName"]), String(reader["materialName"]), Decimal(reader["quantityLiters"]), "");
        return row with { Version = Version(row) };
    }
    public Task<IReadOnlyList<TankTransferRecord>> TransfersAsync(UserContext actor,CancellationToken ct)
    {
        actor.Demand("frm_TankTransfer");
        return ReadCatalogAsync(PetroX.Inventory.TankTransferSql.List+" ORDER BY m.movementDate,m.id",TransferRecord,ct);
    }
    public Task<StationMutationDto> ChangeTransferAsync(long id,TankTransferChange request,bool remove,UserContext actor,string key,CancellationToken ct)
    {
        actor.Demand("frm_TankTransfer",remove?"btnDelete":"btnEdit");
        Confirm(request.Confirm);
        if (!remove) { Positive(request.SourceTankId,"sourceTankId"); Positive(request.TargetTankId,"targetTankId"); Quantity(request.QuantityLiters,"quantityLiters"); }
        return writes.ExecuteAsync(actor,$"station:tanks:transfer:{(remove?"delete":"edit")}:{id}",key,request,async (c,t,token)=>{
            await LockAsync(c,t,EventsLock,token);
            var current=await ReadOneAsync(c,t,PetroX.Inventory.TankTransferSql.List+" AND m.id=@id",id,TransferRecord,token);
            VersionIs(request.Version,current.Version);
            await using var cmd=Command(c,t,PetroX.Inventory.TankTransferSql.Change);
            Id(cmd,"@id",id); Id(cmd,"@expectedSource",current.SourceTankId); Id(cmd,"@expectedTarget",current.TargetTankId);
            Number(cmd,"@expectedQuantity",current.QuantityLiters,3);
            Id(cmd,"@source",remove?current.SourceTankId:request.SourceTankId); Id(cmd,"@target",remove?current.TargetTankId:request.TargetTankId);
            Number(cmd,"@quantity",request.QuantityLiters,3); cmd.Parameters.Add("@remove",SqlDbType.Bit).Value=remove;
            try { await cmd.ExecuteNonQueryAsync(token); }
            catch(SqlException ex) when (ex.Number==50000){throw new ApiException(4091,ex.Message,"quantityLiters",409);}
            return new StationMutationDto(id,remove);
        },["tanks"],ct);
    }
    public Task<StationMutationDto> DeleteTankAsync(long id,StationDelete request,UserContext actor,string key,CancellationToken ct)
    {
        actor.Demand("frm_TanksSetup","btnDelete");Confirm(request.Confirm);
        return writes.ExecuteAsync(actor,$"station:tanks:delete:{id}",key,request,async (c,t,token)=>{
            await LockAsync(c,t,EventsLock,token);
            var old=await ReadOneAsync(c,t,TanksSql+" WHERE t.id=@id",id,Tank,token);
            VersionIs(request.Version,old.Version);
            await using var cmd=Command(c,t,@"IF EXISTS(SELECT 1 FROM dbo.tblStation_TankMovements WITH(UPDLOCK,HOLDLOCK)
                WHERE (tankID=@id OR relatedTankID=@id) AND (movementMethod<>N'رصيد افتتاحي' OR operationID IS NOT NULL OR relatedTankID IS NOT NULL))
                BEGIN RAISERROR(N'لا يمكن حذف خزان استُخدم في حركات المخزون.',16,1); RETURN; END;
                DELETE FROM dbo.tblStation_TankMovements WHERE tankID=@id AND movementMethod=N'رصيد افتتاحي';
                DELETE FROM dbo.tblStation_Tanks WHERE id=@id;");
            Id(cmd,"@id",id);
            try { await cmd.ExecuteNonQueryAsync(token); }
            catch(SqlException ex) when(ex.Number is 547 or 50000){throw new ApiException(4091,"الخزان مرتبط بحركات أو مضخات ولا يمكن حذفه.","id",409);}
            return new StationMutationDto(id,true);
        },["tanks"],ct);
    }
    private const string TankPumpsSql = "SELECT p.id pumpID,p.pumpName,CAST(CASE WHEN h.isSelected=1 AND h.tankID=@tank THEN 1 ELSE 0 END AS bit) selected,q.previousRead,CASE WHEN s.previousRead=q.previousRead THEN s.currentRead ELSE NULL END currentRead FROM dbo.tblPumps p OUTER APPLY(SELECT TOP(1) d.currentRead FROM dbo.tblStation_DailySalse d WHERE d.pumpID=p.id AND d.materialID=@material ORDER BY d.id DESC) d CROSS APPLY(SELECT CONVERT(decimal(18,3),COALESCE(d.currentRead,p.currentRead,0)) previousRead) q OUTER APPLY(SELECT TOP(1) x.tankID,x.isSelected FROM dbo.tblStation_TankPumpLinkHistory x WHERE x.pumpID=p.id AND x.materialID=@material AND x.isDeleted=0 ORDER BY x.id DESC) h LEFT JOIN dbo.tblStation_TankPumpStart s ON s.tankID=@tank AND s.pumpID=p.id AND s.materialID=@material WHERE p.materialID=@material ORDER BY p.pumpName,p.id";
    private static async Task<TankPumpStartDto> TankPumpsCoreAsync(SqlConnection connection, SqlTransaction transaction, long tankId, CancellationToken ct)
    {
        var tank = await ReadOneAsync(connection, transaction, TanksSql + " WHERE t.id=@id", tankId, Tank, ct); await using var command = Command(connection, transaction, TankPumpsSql); Id(command, "@tank", tankId); Id(command, "@material", tank.MaterialId);
        await using var reader = await command.ExecuteReaderAsync(ct); var rows = new List<TankPumpStartRowDto>();
        while (await reader.ReadAsync(ct)) { var previous = Decimal(reader["previousRead"]); decimal? current = reader["currentRead"] is DBNull ? null : Decimal(reader["currentRead"]); rows.Add(new(Long(reader["pumpID"]), String(reader["pumpName"]), Convert.ToBoolean(reader["selected"]), previous, current, current - previous)); }
        return new(tankId, tank.MaterialId, rows, Version(new { tankId, tank.MaterialId, rows }));
    }
    public async Task<TankPumpStartDto> TankPumpsAsync(long tankId, UserContext actor, CancellationToken ct)
    {
        actor.Demand("frm_TankConsumptionStart"); Positive(tankId, "tankId"); await using var connection = await db.OpenAsync(ct); await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var result = await TankPumpsCoreAsync(connection, transaction, tankId, ct); await transaction.CommitAsync(ct); return result;
    }
    public Task<TankPumpStartDto> SaveTankPumpsAsync(TankPumpStartWrite request, UserContext actor, string key, CancellationToken ct)
    {
        actor.Demand("frm_TankConsumptionStart", "btnSave"); Positive(request.TankId, "tankId"); NoNullItems(request.Rows,"rows"); if (request.Rows is null || request.Rows.Count is < 1 or > 10000 || request.Rows.Select(x => x.PumpId).Distinct().Count() != request.Rows.Count) throw new ApiException(4000, "أرسل صفوف المضخات كاملة دون تكرار.", "rows");
        foreach (var row in request.Rows) { Positive(row.PumpId, "pumpId"); Quantity(row.PreviousRead, "previousRead", true); if (row.CurrentRead.HasValue) { Quantity(row.CurrentRead.Value, "currentRead", true); if (row.CurrentRead.Value < row.PreviousRead) throw new ApiException(4000, "القراءة الحالية أقل من السابقة.", "currentRead"); } else if (row.Selected) throw new ApiException(4000, "أدخل القراءة الحالية للمضخة المختارة.", "currentRead"); }
        if (request.EffectiveAt < new DateTime(1900, 1, 1) || request.EffectiveAt > DateTime.Now.AddMinutes(5)) throw new ApiException(4000, "تاريخ بدء الربط غير صالح.", "effectiveAt");
        return writes.ExecuteAsync(actor, "station:tanks:pump-links:create", key, request, async (connection, transaction, token) =>
        {
            await LockAsync(connection, transaction, EventsLock, token); var current = await TankPumpsCoreAsync(connection, transaction, request.TankId, token); VersionIs(request.Version, current.Version);
            if (current.Rows.Count != request.Rows.Count || !current.Rows.Select(x => x.PumpId).ToHashSet().SetEquals(request.Rows.Select(x => x.PumpId))) throw new ApiException(4091, "تغيرت قائمة المضخات؛ حدّث القائمة.", "rows", 409);
            foreach (var row in request.Rows.OrderBy(x => x.PumpId))
            {
                if (current.Rows.Single(x => x.PumpId == row.PumpId).PreviousRead != row.PreviousRead) throw new ApiException(4091, "تغيرت القراءة السابقة؛ حدّث المضخات.", "previousRead", 409);
                await using var command = Command(connection, transaction, "dbo.usp_Station_SaveTankPumpLink"); command.CommandType = CommandType.StoredProcedure;
                Id(command, "@tankId", request.TankId); Id(command, "@pumpId", row.PumpId); Id(command, "@materialId", current.MaterialId); command.Parameters.Add("@IsSelected", SqlDbType.Bit).Value = row.Selected; Number(command, "@PreviousRead", row.PreviousRead, 3);
                var parameter = command.Parameters.Add("@CurrentRead", SqlDbType.Decimal); parameter.Precision = 18; parameter.Scale = 3; parameter.Value = row.CurrentRead.HasValue ? row.CurrentRead.Value : DBNull.Value; Date(command, "@EffectiveAt", request.EffectiveAt); Id(command, "@userId", actor.UserId); await command.ExecuteNonQueryAsync(token);
            }
            return await TankPumpsCoreAsync(connection, transaction, request.TankId, token);
        }, ["tanks", "pumps"], ct);
    }
    private const string HistorySql = "SELECT h.id,h.sourceTankID tankId,h.pumpID pumpId,h.materialID materialId,t.tankName,p.pumpName,m.materialName,h.previousRead,h.currentRead,h.effectiveAt,h.isSelected selected,CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.tblStation_TankPumpLinkHistory later WHERE later.pumpID=h.pumpID AND later.materialID=h.materialID AND later.isDeleted=0 AND later.id>h.id) OR EXISTS(SELECT 1 FROM dbo.tblStation_DailySalse laterSale JOIN dbo.tblStation_TankSaleBillBoundary laterBill ON laterBill.st_EntryID=laterSale.st_EntryID WHERE laterBill.historyCeilingID>=h.id) THEN 0 ELSE 1 END AS bit) canEdit FROM dbo.tblStation_TankPumpLinkHistory h JOIN dbo.tblStation_Tanks t ON t.id=h.sourceTankID JOIN dbo.tblPumps p ON p.id=h.pumpID JOIN dbo.tblMaterials m ON m.id=h.materialID WHERE h.isDeleted=0";
    private static IReadOnlyDictionary<string, object> History(SqlDataReader reader)
    {
        var row = Enumerable.Range(0, reader.FieldCount).ToDictionary(reader.GetName, i => reader.IsDBNull(i) ? (object)"" : reader.GetValue(i), StringComparer.Ordinal); row["version"] = Version(row); return row;
    }
    public async Task<IReadOnlyList<IReadOnlyDictionary<string, object>>> TankHistoryAsync(long tankId, UserContext actor, CancellationToken ct)
    {
        actor.Demand("frm_TankConsumptionHistory"); if (tankId < 0) throw new ApiException(4000, "الخزان غير صالح.", "tankId");
        await using var connection=await db.OpenAsync(ct);await using var command=Command(connection,null,HistorySql+" AND (@tank=0 OR h.sourceTankID=@tank) ORDER BY h.effectiveAt,h.id");Id(command,"@tank",tankId);await using var reader=await command.ExecuteReaderAsync(ct);var result=new List<IReadOnlyDictionary<string,object>>();while(await reader.ReadAsync(ct))result.Add(History(reader));return result;
    }
    public Task<StationMutationDto> EditTankHistoryAsync(long id, TankPumpHistoryEdit request, UserContext actor, string key, CancellationToken ct)
        => ChangeTankHistoryAsync(id, request.Version, request.Confirm, request, actor, key, ct);
    public Task<StationMutationDto> DeleteTankHistoryAsync(long id, StationDelete request, UserContext actor, string key, CancellationToken ct)
        => ChangeTankHistoryAsync(id, request.Version, request.Confirm, null, actor, key, ct);
    private Task<StationMutationDto> ChangeTankHistoryAsync(long id, string? version, bool confirm, TankPumpHistoryEdit? edit, UserContext actor, string key, CancellationToken ct)
    {
        actor.Demand("frm_TankConsumptionHistory", edit is null ? "btnDelete" : "btnEdit"); Positive(id, "id"); Confirm(confirm);
        if (edit is not null) { Quantity(edit.PreviousRead, "previousRead", true); Quantity(edit.CurrentRead, "currentRead", true); if (edit.CurrentRead < edit.PreviousRead || edit.EffectiveAt < new DateTime(1900, 1, 1) || edit.EffectiveAt > DateTime.Now.AddMinutes(5)) throw new ApiException(4000, "القراءة أو تاريخ الربط غير صالح.", "currentRead"); }
        return writes.ExecuteAsync(actor, $"station:tanks:history:{(edit is null ? "delete" : "edit")}:{id}", key, (object?)edit ?? new StationDelete(version, confirm), async (connection, transaction, token) =>
        {
            await LockAsync(connection, transaction, EventsLock, token); var row = await ReadOneAsync(connection, transaction, HistorySql + " AND h.id=@id", id, History, token); VersionIs(version, String(row["version"]));
            if (!Convert.ToBoolean(row["canEdit"])) throw new ApiException(4091, "لا يمكن تغيير هذا الربط بعد حركات لاحقة.", null, 409);
            await using var command = Command(connection, transaction, edit is null ? "dbo.usp_Station_DeleteTankPumpLink" : "dbo.usp_Station_EditTankPumpLink"); command.CommandType = CommandType.StoredProcedure; Id(command, "@LinkID", id); Id(command, "@UserID", actor.UserId);
            if (edit is not null) { Number(command, "@PreviousRead", edit.PreviousRead, 3); Number(command, "@CurrentRead", edit.CurrentRead, 3); Date(command, "@EffectiveAt", edit.EffectiveAt); }
            await command.ExecuteNonQueryAsync(token); return new StationMutationDto(id, edit is null);
        }, ["tanks", "pumps"], ct);
    }
}


