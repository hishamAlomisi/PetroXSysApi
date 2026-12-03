using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;

namespace PetroX.Api.Features.StationBackend;

public sealed partial class StationService
{
    private static async Task JournalAsync(SqlConnection connection,SqlTransaction transaction,long entryId,PostingAccountRole role,decimal amount,long currencyId,decimal rate,string notes,UserContext actor,CancellationToken ct)
    {
        var accountId=await PostingAccountResolver.ResolveAsync(connection,transaction,role,ct);
        await JournalAsync(connection,transaction,entryId,accountId,amount,currencyId,rate,notes,actor,ct);
    }
}
