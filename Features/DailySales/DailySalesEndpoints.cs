using Microsoft.AspNetCore.Mvc;
using PetroX.Api.Contracts;
using PetroX.Api.Infrastructure;
using PetroX.Api.Services;

namespace PetroX.Api.Features.DailySales;

public static class DailySalesEndpoints
{
    public static IEndpointRouteBuilder MapDailySalesEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/daily-sales").RequireAuthorization().WithTags("DailySales");
        group.MapGet("/lookups", async (UserContext actor, DailySalesService service, CancellationToken ct) => Results.Ok(ApiResponse.Success(await service.LookupsAsync(actor, ct))));
        group.MapGet("/draft", async (DateOnly date, UserContext actor, DailySalesService service, CancellationToken ct) => Results.Ok(ApiResponse.Success(await service.DraftAsync(date, actor, ct))));
        group.MapGet("/requests/{key}", async (string key, UserContext actor, DailySalesService service, CancellationToken ct) => Results.Ok(ApiResponse.Success(await service.RequestStateAsync(key, actor, ct))));
        group.MapGet("", async (DateOnly? from, DateOnly? to, int? page, int? pageSize, bool? mineOnly, UserContext actor, DailySalesService service, CancellationToken ct) => Results.Ok(ApiResponse.Success(await service.ListAsync(actor, from, to, page ?? 1, pageSize ?? 30, mineOnly ?? false, ct))));
        group.MapGet("/{entryId:long}", async (long entryId, UserContext actor, DailySalesService service, CancellationToken ct) => Results.Ok(ApiResponse.Success(await service.GetAsync(entryId, actor, ct))));
        group.MapPost("/preview", async (DailySalesWrite request, long? entryId, UserContext actor, DailySalesService service, CancellationToken ct) => Results.Ok(ApiResponse.Success(await service.PreviewAsync(request, entryId, actor, ct))));
        group.MapPost("", async (DailySalesWrite request, HttpContext context, UserContext actor, DailySalesService service, CancellationToken ct) => Results.Ok(ApiResponse.Success(await service.CreateAsync(request, actor, context.Request.Headers["Idempotency-Key"].ToString(), ct), ["تم حفظ فاتورة البيع اليومية."])));
        group.MapPut("/{entryId:long}", async (long entryId, DailySalesEdit request, HttpContext context, UserContext actor, DailySalesService service, CancellationToken ct) => Results.Ok(ApiResponse.Success(await service.EditAsync(entryId, request, actor, context.Request.Headers["Idempotency-Key"].ToString(), ct), ["تم تعديل فاتورة البيع اليومية."])));
        group.MapDelete("/{entryId:long}", async (long entryId, [FromBody] DailySalesDelete request, HttpContext context, UserContext actor, DailySalesService service, CancellationToken ct) => Results.Ok(ApiResponse.Success(await service.DeleteAsync(entryId, request, actor, context.Request.Headers["Idempotency-Key"].ToString(), ct), ["تم إلغاء فاتورة البيع اليومية."])));
        group.MapGet("/{entryId:long}/print", async (long entryId, UserContext actor, PrintService service, CancellationToken ct) => Results.Ok(ApiResponse.Success(await service.DailySaleAsync(entryId, actor, ct))));
        return app;
    }
}
