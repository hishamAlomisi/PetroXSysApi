using System.Data;
using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;
using static PetroX.Api.Features.StationBackend.StationSql;

namespace PetroX.Api.Features.StationBackend;

public sealed partial class StationService
{
    private static string AllocationTable(string kind)=>kind=="sales-returns"?"tblStation_ReturnTankAllocation":"tblStation_IncomingTankAllocation";
    private static async Task<IReadOnlyList<StationTankAllocation>> ReadAllocationsAsync(SqlConnection connection,SqlTransaction? transaction,string kind,long entryId,CancellationToken ct)
    {
        if(kind is "price-changes" or "quick-sales")return [];await using var command=Command(connection,transaction,$"SELECT a.tankID,m.materialID,m.quantityLiters FROM dbo.{AllocationTable(kind)} a JOIN dbo.tblStation_TankMovements m ON m.id=a.movementID WHERE a.entryID=@entry ORDER BY a.tankID");Id(command,"@entry",entryId);await using var reader=await command.ExecuteReaderAsync(ct);var rows=new List<StationTankAllocation>();while(await reader.ReadAsync(ct))rows.Add(new(Long(reader[0]),Long(reader[1]),Decimal(reader[2])));return rows;
    }
    private sealed record AllocationMovement(long Id,long TankId,long MaterialId,DateTime Date,decimal Quantity,int Direction,string Method);
    private static async Task ReplaceAllocationsAsync(SqlConnection connection,SqlTransaction transaction,string kind,long entryId,DateOnly date,IReadOnlyDictionary<long,decimal> required,IReadOnlyList<StationTankAllocation>? requested,UserContext actor,string key,string notes,CancellationToken ct)
    {
        if(kind is "price-changes" or "quick-sales")return;
        var plan=requested??[];NoNullItems(plan,"tankAllocations");
        if(plan.Count>10000||plan.Select(x=>x.TankId).Distinct().Count()!=plan.Count)throw new ApiException(4000,"توزيع الخزانات مكرر أو طويل.","tankAllocations");
        foreach(var row in plan){Positive(row.TankId,"tankId");Positive(row.MaterialId,"materialId");Quantity(row.Quantity,"quantity",false,9);if(!required.ContainsKey(row.MaterialId))throw new ApiException(4000,"مادة توزيع الخزان غير موجودة في الفاتورة.","tankAllocations");}
        foreach(var row in required.Where(x=>x.Value>0))if(plan.Where(x=>x.MaterialId==row.Key).Sum(x=>x.Quantity)!=row.Value)throw new ApiException(4000,"يجب توزيع كامل الكمية الواردة على خزانات المادة.","tankAllocations");
        var table=AllocationTable(kind);var method=Document(kind).MovementMethod;var previous=new List<AllocationMovement>();
        await using(var command=Command(connection,transaction,$"SELECT m.id,m.tankID,m.materialID,m.movementDate,m.quantityLiters,m.direction,m.movementMethod FROM dbo.{table} a WITH(UPDLOCK,HOLDLOCK) JOIN dbo.tblStation_TankMovements m WITH(UPDLOCK,HOLDLOCK) ON m.id=a.movementID WHERE a.entryID=@entry ORDER BY m.id"))
        {Id(command,"@entry",entryId);await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct)){var row=new AllocationMovement(Long(reader[0]),Long(reader[1]),Long(reader[2]),Convert.ToDateTime(reader[3]),Decimal(reader[4]),Convert.ToInt32(reader[5]),String(reader[6]));if(row.Direction!=1||row.Method!=method)throw new ApiException(4091,"حركة توزيع الخزان لا تطابق الفاتورة.",null,409);previous.Add(row);}}
        var ids=previous.Select(x=>x.TankId).Concat(plan.Select(x=>x.TankId)).Distinct().OrderBy(x=>x).ToList();
        foreach(var tankId in ids)
        {
            var tank=await ReadOneAsync(connection,transaction,TanksSql+" WHERE t.id=@id",tankId,Tank,ct);
            if(plan.Any(x=>x.TankId==tankId&&x.MaterialId!=tank.MaterialId))throw new ApiException(4000,"الخزان لا يخزن مادة الفاتورة.","tankAllocations");
            var before=new Dictionary<DateTime,decimal>();var after=new Dictionary<DateTime,decimal>();var removed=previous.Select(x=>x.Id).ToHashSet();
            await using(var command=Command(connection,transaction,"SELECT id,movementDate,direction*quantityLiters quantity FROM dbo.tblStation_TankMovements WITH(UPDLOCK,HOLDLOCK) WHERE tankID=@id ORDER BY movementDate,id"))
            {Id(command,"@id",tankId);await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct)){var moment=Convert.ToDateTime(reader[1]);var quantity=Decimal(reader[2]);before[moment]=before.GetValueOrDefault(moment)+quantity;if(!removed.Contains(Long(reader[0])))after[moment]=after.GetValueOrDefault(moment)+quantity;}}
            var added=plan.Where(x=>x.TankId==tankId).Sum(x=>x.Quantity);if(added>0){var moment=date.ToDateTime(TimeOnly.MinValue);after[moment]=after.GetValueOrDefault(moment)+added;}
            decimal original=0,proposed=0;foreach(var moment in before.Keys.Concat(after.Keys).Distinct().OrderBy(x=>x)){original+=before.GetValueOrDefault(moment);proposed+=after.GetValueOrDefault(moment);if(proposed>tank.CapacityLiters&&proposed>original)throw new ApiException(4091,"التوزيع يتجاوز سعة الخزان في تاريخ الفاتورة أو حركة لاحقة.","tankAllocations",409);if(proposed<0&&proposed<original)throw new ApiException(4091,"استُهلكت كميات تعتمد على هذه الفاتورة؛ لا يمكن تعديل أو إلغاء التوزيع.","tankAllocations",409);}
        }
        await using(var command=Command(connection,transaction,$"DECLARE @old TABLE(id bigint PRIMARY KEY);INSERT @old SELECT movementID FROM dbo.{table} WHERE entryID=@entry; DELETE dbo.{table} WHERE entryID=@entry; DELETE m FROM dbo.tblStation_TankMovements m JOIN @old x ON x.id=m.id;")){Id(command,"@entry",entryId);await command.ExecuteNonQueryAsync(ct);}
        foreach(var row in plan.OrderBy(x=>x.TankId))
        {
            await using var command=Command(connection,transaction,$"INSERT dbo.tblStation_TankMovements(tankID,materialID,direction,quantityLiters,movementDate,movementMethod,relatedTankID,operationID,userID,notes) VALUES(@tank,@material,1,@quantity,@date,@method,NULL,@operation,@user,@notes); DECLARE @movement bigint=CONVERT(bigint,SCOPE_IDENTITY()); INSERT dbo.{table}(entryID,tankID,movementID) VALUES(@entry,@tank,@movement);");Id(command,"@tank",row.TankId);Id(command,"@material",row.MaterialId);Number(command,"@quantity",row.Quantity,9);Date(command,"@date",date.ToDateTime(TimeOnly.MinValue));Text(command,"@method",method,100,true);command.Parameters.Add("@operation",SqlDbType.UniqueIdentifier).Value=Guid.Parse(key);Id(command,"@user",actor.UserId);Text(command,"@notes",notes.Length>250?notes[..250]:notes,250,true);Id(command,"@entry",entryId);await command.ExecuteNonQueryAsync(ct);
        }
        foreach(var id in ids)
        {await using var command=Command(connection,transaction,"UPDATE t SET availableLiters=CONVERT(decimal(18,3),COALESCE(b.balance,0)),UpdatedAt=GETDATE() FROM dbo.tblStation_Tanks t OUTER APPLY(SELECT SUM(direction*quantityLiters) balance FROM dbo.tblStation_TankMovements WHERE tankID=t.id) b WHERE t.id=@id");Id(command,"@id",id);await command.ExecuteNonQueryAsync(ct);}
    }
    public Task<StationMutationDto> DeleteDocumentAsync(string kind,long entryId,StationDelete request,UserContext actor,string key,CancellationToken ct)
    {
        var definition=Document(kind);actor.Demand(definition.Form,kind is "purchases" or "supplies" or "sales-returns" ? "buttonX8" : "btnPumpDelete");Positive(entryId,"entryId");Confirm(request.Confirm);
        return writes.ExecuteAsync(actor,$"station:{kind}:delete:{entryId}",key,request,async(connection,transaction,token)=>
        {
            await LockAsync(connection,transaction,EventsLock,token);var old=await BeforeEditAsync(connection,transaction,kind,entryId,request.Version,request.Confirm,actor,token);
            await ReplaceAllocationsAsync(connection,transaction,kind,entryId,old!.Date,new Dictionary<long,decimal>(),[],actor,key,old.Notes,token);
            if(kind is "special-purchases" or "price-changes")
            {
                var material=Long(old.Header["materialID"]);var prior=kind=="special-purchases"?Decimal(old.Header["perSalePrice"]):Decimal(old.Header["currentprice"]);
                await using var restore=Command(connection,transaction,"UPDATE dbo.tblMaterials SET materialPrice=@price WHERE id=@id");Number(restore,"@price",prior);Id(restore,"@id",material);await restore.ExecuteNonQueryAsync(token);
            }
            await using var command=Command(connection,transaction,"DELETE dbo.tblEntries WHERE ID=@id AND DocType=@type");Id(command,"@id",entryId);Text(command,"@type",definition.Type,50);if(await command.ExecuteNonQueryAsync(token)!=1)throw new ApiException(4091,"تغير السجل أثناء الإلغاء.",null,409);
            await RefreshLastPricesAsync(connection,transaction,token);return new StationMutationDto(entryId,true);
        },["materials","tanks","pumps","reports"],ct);
    }
    private static async Task RefreshLastPricesAsync(SqlConnection connection,SqlTransaction transaction,CancellationToken ct)
    {
        await using var command=Command(connection,transaction,"UPDATE p SET lastPrice=COALESCE(d.price,0) FROM dbo.tblMaterialsPrices p OUTER APPLY(SELECT TOP(1) price FROM dbo.tblStation_EntriesDetails d WHERE d.materialID=p.materialID AND d.quitity>0 ORDER BY d.id DESC) d;");await command.ExecuteNonQueryAsync(ct);
    }
}



