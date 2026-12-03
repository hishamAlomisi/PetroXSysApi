using PetroX.Api.Contracts;
using PetroX.Api.Infrastructure;

namespace PetroX.Api.Features.ManagedDatabase;

public static class ManagedDatabaseEndpoints
{
    public static IServiceCollection AddManagedDatabase(this IServiceCollection services)=>services.AddSingleton<ManagedDatabaseService>();
    public static IEndpointRouteBuilder MapManagedDatabase(this IEndpointRouteBuilder endpoints)
    {
        var g=endpoints.MapGroup("/api/v1/system/database").RequireAuthorization().WithTags("Managed database maintenance");
        g.MapGet("/operations",async(UserContext actor,Db db,ManagedDatabaseService service,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await service.ListAsync(db,actor,ct))));
        g.MapGet("/operations/{id:guid}",async(Guid id,UserContext actor,Db db,ManagedDatabaseService service,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await service.GetAsync(id,db,actor,ct))));
        g.MapPost("/backups",async(ManagedBackupRequest request,HttpContext context,UserContext actor,Db db,ManagedDatabaseService service,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await service.BackupAsync(db,actor,context.Request.Headers["Idempotency-Key"].ToString(),ct))));
        g.MapPost("/restores",async(ManagedRestoreRequest request,HttpContext context,UserContext actor,Db db,ManagedDatabaseService service,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await service.RestoreAsync(request,db,actor,context.Request.Headers["Idempotency-Key"].ToString(),ct))));
        return endpoints;
    }
}
