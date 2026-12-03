using PetroX.Api.Contracts;
using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;

namespace PetroX.Api.Features.Backend;

public static class BackendEndpoints
{
    public static IServiceCollection AddBackendInfrastructure(this IServiceCollection services)
    {
        services.AddSingleton<BackendCache>();
        services.AddScoped<BackendWriteRunner>();
        services.AddScoped<BackendReferenceService>();
        return services;
    }

    public static IEndpointRouteBuilder MapBackendInfrastructure(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/backend").RequireAuthorization().WithTags("Backend infrastructure");
        group.MapGet("/screens", (UserContext actor) => Results.Ok(ApiResponse.Success(BackendScreenService.Screens(actor))));
        group.MapGet("/requests/{requestKey}", async (string requestKey, BackendWriteRunner runner, UserContext actor, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(await runner.GetStateAsync(actor, requestKey, ct))));
        group.MapGet("/cache", (BackendCache cache, Db db) => Results.Ok(ApiResponse.Success(cache.Status(db.CacheScope))));
        group.MapPost("/cache/refresh", async (BackendRefreshRequest request, UserContext actor, BackendReferenceService service, CancellationToken ct) => Results.Ok(ApiResponse.Success(await service.RefreshAsync(request, actor, ct))));
        group.MapGet("/references/{family}", async (string family, string? purpose, UserContext actor, BackendReferenceService service, CancellationToken ct) => Results.Ok(ApiResponse.Success(await service.GetAsync(family, actor, purpose ?? "report", ct))));
        return endpoints;
    }
}
