using System.Data;
using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;
using PetroX.Api.Services;

namespace PetroX.Api.Features.AccountingBackend;

public sealed partial class AccountingService
{
    private async Task<AccountingPage> LiveListAsync(AccountingEntity entity,string search,int page,int pageSize,UserContext actor,CancellationToken ct)
    {
        await using var connection=await db.OpenAsync(ct);
        var forbidden=await LookupService.LoadForbiddenAccountIdsAsync(connection,null,actor,"report",ct);
        var where=" WHERE (@search='' OR "+string.Join(" OR ",entity.Fields.Select(f=>"CONVERT(nvarchar(max),a."+Q(f.Name)+") LIKE @like"))+")";
        if(forbidden.Count>0) where+=" AND a.AccountID NOT IN("+string.Join(",",forbidden.Order())+")";
        await using var count=new SqlCommand("SELECT COUNT_BIG(*) FROM "+From(entity)+where+";",connection);
        count.Parameters.Add("@search",SqlDbType.NVarChar,150).Value=search;count.Parameters.Add("@like",SqlDbType.NVarChar,302).Value="%"+search.Replace("[","[[]").Replace("%","[%]").Replace("_","[_]")+"%";
        var total=Convert.ToInt64(await count.ExecuteScalarAsync(ct));
        await using var command=new SqlCommand("SELECT "+SelectColumns(entity)+" FROM "+From(entity)+" JOIN (SELECT a.ID,ROW_NUMBER() OVER(ORDER BY CAST(a.TheDate AS date),a.ID) AS RowNumber FROM "+From(entity)+where+") paged ON paged.ID=a.ID WHERE paged.RowNumber>@skip AND paged.RowNumber<=CONVERT(bigint,@skip)+@take ORDER BY paged.RowNumber;",connection);
        command.Parameters.Add("@search",SqlDbType.NVarChar,150).Value=search;command.Parameters.Add("@like",SqlDbType.NVarChar,302).Value=count.Parameters["@like"].Value;command.Parameters.Add("@skip",SqlDbType.Int).Value=checked((page-1)*pageSize);command.Parameters.Add("@take",SqlDbType.Int).Value=pageSize;
        return new(entity.Key,page,pageSize,total,await ReadRecordsAsync(entity,command,ct));
    }
}
