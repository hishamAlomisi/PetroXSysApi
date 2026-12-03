using PetroX.Api.Infrastructure;
using static PetroX.Api.Features.StationBackend.StationSql;

namespace PetroX.Api.Features.StationBackend;

public sealed partial class StationService
{
    public async Task<object> CatalogItemAsync(string kind,long id,UserContext actor,CancellationToken ct)
    {
        Positive(id,"id");actor.Demand(kind=="tanks"?"frm_TanksSetup":SetupForm);await using var connection=await db.OpenAsync(ct);await using var transaction=(Microsoft.Data.SqlClient.SqlTransaction)await connection.BeginTransactionAsync(ct);
        object result=kind switch
        {
            "materials"=>await ReadOneAsync(connection,transaction,MaterialsSql+" WHERE id=@id",id,Material,ct),
            "pumps"=>await ReadOneAsync(connection,transaction,PumpsSql+" WHERE p.id=@id",id,Pump,ct),
            "workers"=>await ReadOneAsync(connection,transaction,WorkersSql+" WHERE w.id=@id",id,Worker,ct),
            "worker-pumps"=>await ReadOneAsync(connection,transaction,LinksSql+" WHERE l.id=@id",id,Link,ct),
            "tanks"=>await ReadOneAsync(connection,transaction,TanksSql+" WHERE t.id=@id",id,Tank,ct),
            _=>throw new ApiException(4040,"النوع غير موجود.","kind",404)
        };await transaction.CommitAsync(ct);return result;
    }
    public async Task<object> AmanatItemAsync(string kind,long id,UserContext actor,CancellationToken ct)
    {
        if(kind is not("income" or "spend"))throw new ApiException(4040,"النوع غير موجود.","kind",404);Positive(id,"id");actor.Demand(kind=="income"?"frmIncomMaterials":"frmSpendMaterial");await using var connection=await db.OpenAsync(ct);await using var transaction=(Microsoft.Data.SqlClient.SqlTransaction)await connection.BeginTransactionAsync(ct);object result;long account;
        if(kind=="income"){var value=await ReadOneAsync(connection,transaction,IncomeSql+" WHERE i.id=@id",id,Income,ct);result=value;account=value.AccountId;}else{var value=await ReadOneAsync(connection,transaction,SpendSql+" WHERE x.id=@id",id,Spend,ct);result=value;account=value.AccountId;}
        await DemandAmanatAccountAsync(connection,transaction,actor,account,"report",ct);await transaction.CommitAsync(ct);return result;
    }
}
