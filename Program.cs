using System.IdentityModel.Tokens.Jwt;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.IdentityModel.Tokens;
using PetroX.Api.Contracts;
using PetroX.Api.Infrastructure;
using PetroX.Api.Services;
using PetroX.Api.Features.Auth;
using PetroX.Api.Features.Lookups;
using PetroX.Api.Features.Vouchers;
using PetroX.Api.Features.Reports;
using PetroX.Api.Features.Dashboard;
using PetroX.Api.Features.Printing;
using PetroX.Api.Features.Messages;
using PetroX.Api.Features.DisplaySettings;
using PetroX.Api.Features.DailySales;
using PetroX.Api.Features.Backend;
using PetroX.Api.Features.AccountingBackend;
using PetroX.Api.Features.ReportsBackend;
using PetroX.Api.Features.StationBackend;
using PetroX.Api.Features.SystemBackend;
using PetroX.Api.Features.DocumentPrinting;
using PetroX.Api.Features.ManagedDatabase;

// Explorer/shortcuts can launch a published EXE from a different working folder.
// Keep its editable settings, reports and database scripts beside the executable.
var contentRoot = File.Exists(Path.Combine(Directory.GetCurrentDirectory(), "petroX_api.csproj"))
    ? Directory.GetCurrentDirectory() : AppContext.BaseDirectory;
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = contentRoot });
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false).AddEnvironmentVariables();
builder.Configuration["Jwt:Key"] = LocalKey.LoadOrCreate(builder.Configuration, builder.Environment);
foreach (var key in new[] { "ArabicName", "EnglishName", "ArabicAddress", "EnglishAddress", "Telephone" })
{
    var path = "Printing:" + key;
    if (builder.Configuration[path] is string value)
    {
        var upgraded = PetroX.Printing.PrintIdentity.Upgrade(key, value);
        if (upgraded != value) builder.Configuration[path] = upgraded;
    }
}
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 1_048_576);
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.NumberHandling = JsonNumberHandling.AllowReadingFromString);
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
builder.Services.AddOpenApi();
builder.Services.AddRazorPages();
builder.Services.AddConnectionSetup();
builder.Services.AddMemoryCache();
builder.Services.AddBackendInfrastructure();
builder.Services.AddAccountingBackend();
builder.Services.AddReportsBackend();
builder.Services.AddStationBackend();
builder.Services.AddSystemBackend();
builder.Services.AddDocumentPrinting();
builder.Services.AddManagedDatabase();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<Db>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<LookupService>();
builder.Services.AddScoped<VoucherService>();
builder.Services.AddScoped<StatementService>();
builder.Services.AddScoped<AccountReconciliationService>();
builder.Services.AddScoped<DashboardService>();
builder.Services.AddScoped<PrintService>();
builder.Services.AddScoped<MessageService>();
builder.Services.AddScoped<DisplaySettingsService>();
builder.Services.AddScoped<DailySalesService>();
builder.Services.AddSignalR();
builder.Services.AddSingleton<MessageConnections>();
builder.Services.AddHostedService<MessageNotifier>();
builder.Services.AddScoped<ApiSchema>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddScoped(service => service.GetRequiredService<IHttpContextAccessor>().HttpContext?.Items["petrox-user"] as UserContext
    ?? throw new ApiException(4010, "يرجى تسجيل الدخول أولاً.", null, 401));
builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
    policy.WithOrigins(builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [])
        .AllowAnyHeader().AllowAnyMethod().WithExposedHeaders("X-PetroX-Request-Key", "X-PetroX-Operation")));
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    options.MapInboundClaims = false;
    options.TokenValidationParameters = new()
    {
        ValidateIssuer = true, ValidateAudience = true, ValidateLifetime = true, ValidateIssuerSigningKey = true,
        ValidIssuer = builder.Configuration["Jwt:Issuer"], ValidAudience = builder.Configuration["Jwt:Audience"],
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(builder.Configuration["Jwt:Key"]!)),
        ValidAlgorithms = [SecurityAlgorithms.HmacSha256], ClockSkew = TimeSpan.FromSeconds(10)
    };
    options.Events = new()
    {
        OnTokenValidated = async context =>
        {
            var tokens = context.HttpContext.RequestServices.GetRequiredService<TokenService>();
            var database=context.HttpContext.RequestServices.GetRequiredService<Db>();
            if (tokens.IsRevoked(context.Principal?.FindFirst(JwtRegisteredClaimNames.Jti)?.Value) ||
                context.Principal?.FindFirst("petrox_scope")?.Value!=tokens.DatabaseTokenScope(database.CacheScope) ||
                !long.TryParse(context.Principal?.FindFirst(JwtRegisteredClaimNames.Sub)?.Value, out var userId))
            { context.Fail("Invalid session"); return; }
            var auth = context.HttpContext.RequestServices.GetRequiredService<AuthService>();
            var actor = await auth.GetUserAsync(userId, context.HttpContext.RequestAborted);
            context.HttpContext.Items["petrox-user"] = actor;
            context.HttpContext.Response.Headers["X-PetroX-Decimal-Places"] = actor.DisplayDecimalPlaces.ToString(System.Globalization.CultureInfo.InvariantCulture);
        },
        OnChallenge = async context =>
        {
            context.HandleResponse();
            await ApiErrorsMiddleware.Write(context.HttpContext, 401, ApiResponse.Failure(4010, "انتهت الجلسة أو لم يتم تسجيل الدخول؛ يرجى تسجيل الدخول."));
        },
        OnForbidden = context => ApiErrorsMiddleware.Write(context.HttpContext, 403, ApiResponse.Failure(4030, "ليس لديك صلاحية لهذا الطلب."))
    };
});
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = 429;
    options.OnRejected = (context, _) => new ValueTask(ApiErrorsMiddleware.Write(context.HttpContext, 429,
        ApiResponse.Failure(4290, "طلبات كثيرة خلال وقت قصير. انتظر قليلاً ثم حاول مجدداً.")));
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
    {
        var login = context.Request.Path.StartsWithSegments("/api/v1/auth/login") ||
                    context.Request.Path.StartsWithSegments("/api/v1/auth/set-initial-password");
        var key = login ? "login:" + context.Connection.RemoteIpAddress : "user:" + context.User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value + ":" + context.Connection.RemoteIpAddress;
        return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        { PermitLimit = login ? 10 : 180, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true });
    });
});
var app = builder.Build();
app.UseMiddleware<ApiErrorsMiddleware>();
app.UseConnectionSetup();
var webContentTypes = new FileExtensionContentTypeProvider();
webContentTypes.Mappings[".mjs"] = "text/javascript";
webContentTypes.Mappings[".bcmap"] = "application/octet-stream";
webContentTypes.Mappings[".pfb"] = "application/octet-stream";
app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider = webContentTypes });
app.UseCors();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.MapOpenApi();
app.MapGet("/api/v1/health", () => Results.Ok(ApiResponse.Success(new { service = "petroX_api", version = "1.3.0", utc = DateTimeOffset.UtcNow }))).AllowAnonymous();
app.MapAuthEndpoints();
app.MapLookupEndpoints();
app.MapVoucherEndpoints();
app.MapReportEndpoints();
app.MapDashboardEndpoints();
app.MapPrintEndpoints();
app.MapMessageEndpoints();
app.MapDisplaySettingsEndpoints();
app.MapDailySalesEndpoints();
app.MapBackendInfrastructure();
app.MapStationBackendEndpoints();
app.MapSystemBackend();
app.MapDocumentPrinting();
app.MapManagedDatabase();
app.MapAccountingBackendEndpoints();
app.MapReportsBackendEndpoints();
app.MapConnectionSetup();
app.MapRazorPages();
app.MapHub<MessageHub>("/hubs/messages").AllowAnonymous();
app.MapPost("/api/v1/auth/logout", (HttpContext context, TokenService tokens) =>
{
    tokens.Revoke(context.User);
    return Results.Ok(ApiResponse.Success(null, ["تم تسجيل الخروج."]));
}).RequireAuthorization().WithTags("Authentication");
if (app.Services.GetRequiredService<ConnectionSettings>().Current is { Mode: "sql" })
{
    try
    {
        await using var scope = app.Services.CreateAsyncScope();
        var applied = await scope.ServiceProvider.GetRequiredService<ApiSchema>().InitializeAsync();
        app.Logger.LogInformation("Automatic database update check completed; {AppliedCount} migration(s) applied.", applied);
    }
    catch (Exception error)
    {
        app.Logger.LogError(error, "Automatic database update check failed. The API will start; review the connection and database, then retry from the connection setup page.");
    }
}
await app.RunAsync();

public partial class Program { }
