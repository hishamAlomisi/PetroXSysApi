using PetroX.Api.Contracts;
using PetroX.Api.Infrastructure;
using PetroX.Api.Services;

namespace PetroX.Api.Features.Dashboard;

public static class DashboardEndpoints
{
    public static void MapDashboardEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/v1/dashboard/query",async(DashboardFilter filter,DashboardService service,UserContext actor,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await service.QueryAsync(filter,actor,ct)))).RequireAuthorization();
    }
}
