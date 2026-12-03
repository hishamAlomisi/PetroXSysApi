using PetroX.Api.Contracts;
using PetroX.Api.Infrastructure;
using PetroX.Api.Services;

namespace PetroX.Api.Features.Reports;

public static class ReportEndpoints
{
    public static void MapReportEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/v1/reports/account/reconciliation-draft",async(long entryId,long accountId,long currencyId,AccountReconciliationService service,UserContext actor,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await service.DraftAsync(entryId,accountId,currencyId,actor,ct)))).RequireAuthorization();
        endpoints.MapPost("/api/v1/reports/account/reconciliations",async(AccountReconciliationWrite request,AccountReconciliationService service,UserContext actor,HttpContext context,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await service.SaveAsync(request,true,actor,context.Request.Headers["Idempotency-Key"].ToString(),ct)))).RequireAuthorization();
        endpoints.MapDelete("/api/v1/reports/account/reconciliations",async([Microsoft.AspNetCore.Mvc.FromBody]AccountReconciliationWrite request,AccountReconciliationService service,UserContext actor,HttpContext context,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await service.SaveAsync(request,false,actor,context.Request.Headers["Idempotency-Key"].ToString(),ct)))).RequireAuthorization();
        endpoints.MapGet("/api/v1/reports/options",async(StatementService service,UserContext actor,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await service.OptionsAsync(actor,ct)))).RequireAuthorization();
        endpoints.MapPost("/api/v1/reports/accounts/query",async(AllAccountsFilter filter,StatementService service,UserContext actor,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await service.AllAsync(filter,actor,ct)))).RequireAuthorization();
        endpoints.MapPost("/api/v1/reports/account/query",async(AccountFilter filter,StatementService service,UserContext actor,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await service.SingleAsync(filter,actor,ct)))).RequireAuthorization();
    }
}
