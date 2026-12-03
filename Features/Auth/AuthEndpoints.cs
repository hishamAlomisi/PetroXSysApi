using PetroX.Api.Contracts;
using PetroX.Api.Infrastructure;
using PetroX.Api.Services;

namespace PetroX.Api.Features.Auth;

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/auth/login", async (LoginRequest request, AuthService service, TokenService tokens, Db db, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(tokens.Create(await service.LoginAsync(request, ct),db.CacheScope), ["تم تسجيل الدخول بنجاح."])))
            .AllowAnonymous().WithTags("Authentication");
        app.MapPost("/api/v1/auth/set-initial-password", async (InitialPasswordRequest request, AuthService service, TokenService tokens, Db db, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(tokens.Create(await service.SetInitialPasswordAsync(request, ct),db.CacheScope), ["تم تعيين كلمة المرور وتسجيل الدخول بنجاح."])))
            .AllowAnonymous().WithTags("Authentication");
        app.MapGet("/api/v1/auth/me", (UserContext actor) => Results.Ok(ApiResponse.Success(actor)))
            .RequireAuthorization().WithTags("Authentication");
        return app;
    }
}
