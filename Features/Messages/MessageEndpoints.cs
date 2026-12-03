using PetroX.Api.Contracts;
using PetroX.Api.Infrastructure;
using PetroX.Api.Services;

namespace PetroX.Api.Features.Messages;

public static class MessageEndpoints
{
    public static IEndpointRouteBuilder MapMessageEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/messages").WithTags("Messages");
        group.MapPost("/device", async (MessageDeviceRequest request, UserContext actor, MessageService service, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(await service.EnrollAsync(actor, request.Name, ct)))).RequireAuthorization();
        group.MapDelete("/device/{deviceId}", async (string deviceId, UserContext actor, MessageService service, CancellationToken ct) =>
        { await service.RevokeAsync(actor, deviceId, ct); return Results.Ok(ApiResponse.Success(null)); }).RequireAuthorization();
        group.MapGet("/pending", async (int? limit, HttpContext context, MessageService service, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(new { items = await service.PendingAsync(DeviceToken(context), limit ?? 50, ct) }))).AllowAnonymous();
        group.MapPost("/{id:long}/claim", async (long id, MessageLeaseRequest request, HttpContext context, MessageService service, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(await service.ClaimAsync(DeviceToken(context), id, request.Version, ct)))).AllowAnonymous();
        group.MapPost("/{id:long}/renew", async (long id, MessageLeaseRequest request, HttpContext context, MessageService service, CancellationToken ct) =>
        { await service.RenewAsync(DeviceToken(context), id, request, ct); return Results.Ok(ApiResponse.Success(new { leaseSeconds = MessageService.LeaseSeconds })); }).AllowAnonymous();
        group.MapPost("/{id:long}/release", async (long id, MessageLeaseRequest request, HttpContext context, MessageService service, CancellationToken ct) =>
        { await service.ReleaseAsync(DeviceToken(context), id, request, ct); return Results.Ok(ApiResponse.Success(null)); }).AllowAnonymous();
        group.MapPost("/{id:long}/delivery", async (long id, MessageDeliveryRequest request, HttpContext context, MessageService service, CancellationToken ct) =>
        { await service.DeliveryAsync(DeviceToken(context), id, request, ct); return Results.Ok(ApiResponse.Success(new { leaseSeconds = MessageService.LeaseSeconds })); }).AllowAnonymous();
        group.MapPost("/{id:long}/begin", async (long id, MessageAttemptRequest request, HttpContext context, MessageService service, CancellationToken ct) =>
        { await service.BeginAttemptAsync(DeviceToken(context), id, request, ct); return Results.Ok(ApiResponse.Success(new { requestId = request.RequestId })); }).AllowAnonymous();
        group.MapPost("/{id:long}/attempt-failed", async (long id, MessageAttemptRequest request, HttpContext context, MessageService service, CancellationToken ct) =>
        { await service.FailAttemptAsync(DeviceToken(context), id, request, ct); return Results.Ok(ApiResponse.Success(null)); }).AllowAnonymous();
        group.MapPost("/{id:long}/complete", async (long id, MessageLeaseRequest request, HttpContext context, MessageService service, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(await service.CompleteAsync(DeviceToken(context), id, request, ct)))).AllowAnonymous();
        return app;
    }

    private static string DeviceToken(HttpContext context) => context.Request.Headers["X-PetroX-Device-Token"].ToString();
}
