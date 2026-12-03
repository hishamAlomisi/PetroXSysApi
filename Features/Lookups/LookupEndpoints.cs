using PetroX.Api.Contracts;
using PetroX.Api.Infrastructure;
using PetroX.Api.Services;

namespace PetroX.Api.Features.Lookups;

public static class LookupEndpoints
{
    public static IEndpointRouteBuilder MapLookupEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/lookups/account-tree", async (UserContext actor, LookupService service, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(await service.AccountTreeAsync(actor, ct)))).RequireAuthorization().WithTags("Lookups");
        app.MapGet("/api/v1/lookups/accounts", async (string? purpose, UserContext actor, LookupService service, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(await service.AccountsAsync(actor, purpose ?? "report", ct)))).RequireAuthorization().WithTags("Lookups");
        app.MapGet("/api/v1/lookups/funds", async (UserContext actor, LookupService service, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(await service.FundsAsync(actor, ct)))).RequireAuthorization().WithTags("Lookups");
        app.MapGet("/api/v1/lookups/currencies", async (LookupService service, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(await service.CurrenciesAsync(ct)))).RequireAuthorization().WithTags("Lookups");
        return app;
    }
}
