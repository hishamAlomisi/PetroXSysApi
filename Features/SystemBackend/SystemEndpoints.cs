using Microsoft.AspNetCore.Mvc;
using PetroX.Api.Contracts;
using PetroX.Api.Infrastructure;

namespace PetroX.Api.Features.SystemBackend;

public static class SystemEndpoints
{
    public static IServiceCollection AddSystemBackend(this IServiceCollection services)=>services.AddScoped<SystemService>();
    public static IEndpointRouteBuilder MapSystemBackend(this IEndpointRouteBuilder endpoints)
    {
        var g=endpoints.MapGroup("/api/v1/system").RequireAuthorization().WithTags("System configuration");
        g.MapGet("/basic-settings",async(UserContext actor,SystemService s,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await s.BasicAsync(actor,ct))));
        g.MapPut("/basic-settings",async(BasicSettingsWrite r,UserContext actor,SystemService s,HttpContext context,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await s.SaveBasicAsync(r,actor,Key(context),ct))));
        g.MapGet("/account-notifications",async(UserContext actor,SystemService s,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await s.NotificationsAsync(actor,ct))));
        g.MapGet("/account-notifications/{id:long}",async(long id,UserContext actor,SystemService s,CancellationToken ct)=>Results.Ok(ApiResponse.Success((await s.NotificationsAsync(actor,ct)).SingleOrDefault(x=>x.Id==id)??throw new ApiException(4040,"السجل لم يعد موجوداً.","id",404))));
        g.MapPost("/account-notifications",async(NotificationWrite r,UserContext actor,SystemService s,HttpContext context,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await s.SaveNotificationAsync(0,r,actor,Key(context),ct))));
        g.MapPut("/account-notifications/{id:long}",async(long id,NotificationWrite r,UserContext actor,SystemService s,HttpContext context,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await s.SaveNotificationAsync(id,r,actor,Key(context),ct))));
        g.MapDelete("/account-notifications/{id:long}",async(long id,[FromBody]SystemDelete r,UserContext actor,SystemService s,HttpContext context,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await s.DeleteNotificationAsync(id,r,actor,Key(context),ct))));
        g.MapGet("/dashboard-items",async(UserContext actor,SystemService s,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await s.DashboardItemsAsync(actor,ct))));
        g.MapGet("/dashboard-items/{id:long}",async(long id,UserContext actor,SystemService s,CancellationToken ct)=>Results.Ok(ApiResponse.Success((await s.DashboardItemsAsync(actor,ct)).SingleOrDefault(x=>x.Id==id)??throw new ApiException(4040,"العنصر لم يعد موجوداً.","id",404))));
        g.MapPost("/dashboard-items",async(DashboardItemWrite r,UserContext actor,SystemService s,HttpContext context,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await s.SaveDashboardItemAsync(0,r,actor,Key(context),ct))));
        g.MapPut("/dashboard-items/{id:long}",async(long id,DashboardItemWrite r,UserContext actor,SystemService s,HttpContext context,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await s.SaveDashboardItemAsync(id,r,actor,Key(context),ct))));
        g.MapDelete("/dashboard-items/{id:long}",async(long id,[FromBody]SystemDelete r,UserContext actor,SystemService s,HttpContext context,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await s.DeleteDashboardItemAsync(id,r,actor,Key(context),ct))));
        g.MapGet("/dashboard-access/{id:long}",async(long id,UserContext actor,SystemService s,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await s.DashboardAccessAsync(id,actor,ct))));
        g.MapPut("/dashboard-access/{id:long}",async(long id,DashboardAccessWrite r,UserContext actor,SystemService s,HttpContext context,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await s.SaveDashboardAccessAsync(id,r,actor,Key(context),ct))));
        g.MapGet("/dashboard-items/visible",async(UserContext actor,SystemService s,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await s.VisibleDashboardAsync(actor,ct))));
        g.MapGet("/diagnostics",async(UserContext actor,SystemService s,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await s.DiagnosticsAsync(actor,ct))));
        return endpoints;
    }
    private static string Key(HttpContext context)=>context.Request.Headers["Idempotency-Key"].ToString();
}
