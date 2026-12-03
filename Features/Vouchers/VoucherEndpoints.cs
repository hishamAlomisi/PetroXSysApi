using PetroX.Api.Contracts;
using PetroX.Api.Infrastructure;
using PetroX.Api.Services;

namespace PetroX.Api.Features.Vouchers;

public static class VoucherEndpoints
{
    public static IEndpointRouteBuilder MapVoucherEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/vouchers").RequireAuthorization().WithTags("Vouchers");
        group.MapGet("/requests/{key}", async (string key, UserContext actor, VoucherService service, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(await service.RequestStateAsync(key, actor, ct))));
        group.MapGet("/{kind}", async (string kind, DateOnly? from, DateOnly? to, int? page, int? pageSize, bool? mineOnly,
            UserContext actor, VoucherService service, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(await service.ListAsync(kind, actor, from, to, page ?? 1, pageSize ?? 30, mineOnly ?? false, ct))));
        group.MapGet("/{kind}/{entryId:long}", async (string kind, long entryId, UserContext actor, VoucherService service, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(await service.GetAsync(kind, entryId, actor, ct))));
        group.MapPost("/{kind}", async (string kind, VoucherWriteRequest request, HttpContext context, UserContext actor, VoucherService service, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(await service.CreateAsync(kind, request, actor, context.Request.Headers["Idempotency-Key"].ToString(), ct), ["تم حفظ السند بنجاح."])));
        group.MapPut("/{kind}/{entryId:long}", async (string kind, long entryId, VoucherEditRequest request, HttpContext context, UserContext actor, VoucherService service, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(await service.EditAsync(kind, entryId, request, actor, context.Request.Headers["Idempotency-Key"].ToString(), ct), ["تم تعديل السند بنجاح."])));
        group.MapDelete("/{kind}/{entryId:long}", async (string kind, long entryId, [Microsoft.AspNetCore.Mvc.FromBody] VoucherDeleteRequest request,
            HttpContext context, UserContext actor, VoucherService service, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(await service.DeleteAsync(kind, entryId, request, actor, context.Request.Headers["Idempotency-Key"].ToString(), ct), ["تم حذف السند بنجاح."])));
        return app;
    }
}
