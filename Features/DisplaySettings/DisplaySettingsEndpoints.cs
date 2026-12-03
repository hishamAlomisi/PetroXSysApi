using PetroX.Api.Contracts;
using PetroX.Api.Infrastructure;
using PetroX.Api.Services;

namespace PetroX.Api.Features.DisplaySettings;

public static class DisplaySettingsEndpoints
{
    public static IEndpointRouteBuilder MapDisplaySettingsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/display-settings", async (DisplaySettingsService service, UserContext actor, CancellationToken ct) =>
        { actor.Demand("frm_DisplaySettings"); return Results.Ok(ApiResponse.Success(await service.GetAsync(ct))); }).RequireAuthorization().WithTags("Display settings");
        app.MapPut("/api/v1/display-settings", async (SaveDisplaySettingsRequest request, UserContext actor, DisplaySettingsService service, HttpContext context, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(await service.SaveAsync(request, actor, context.Request.Headers["Idempotency-Key"].ToString(),ct),
                [request.Preferences.ValueKind == System.Text.Json.JsonValueKind.Undefined ? "حُفظت إعدادات عرض الويب." : "حُفظت إعدادات العرض المشتركة."]))).RequireAuthorization().WithTags("Display settings");
        return app;
    }
}
