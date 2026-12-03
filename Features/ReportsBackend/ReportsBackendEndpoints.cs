using PetroX.Api.Contracts;
using PetroX.Api.Infrastructure;

namespace PetroX.Api.Features.ReportsBackend;

public static class ReportsBackendEndpoints
{
    public static IServiceCollection AddReportsBackend(this IServiceCollection services)
    {
        services.AddScoped<ReportsBackendService>();
        services.AddScoped<ReportsBackendPrinter>();
        return services;
    }

    public static void MapReportsBackendEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/backend/reports").RequireAuthorization();
        group.MapGet("/{key}/document-types",async(string key, UserContext actor, ReportsBackendService service,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await service.ReportDocumentTypesAsync(key,actor,ct))));
        group.MapGet("/options", (UserContext actor) => Results.Ok(ApiResponse.Success(new
        {
            reports = ReportsBackendCatalog.Definitions.Where(d => CanRead(d, actor)),
            dateModes = new[] { new { value="through", title="حتى يوم" }, new { value="day", title="خلال يوم" },
                new { value="range", title="خلال الفترة" }, new { value="month", title="خلال شهر" }, new { value="year", title="خلال سنة" } },
            levels = new[] { new { value=0, title="كافة المستويات" }, new { value=1, title="المستوى الأول" },
                new { value=2, title="المستوى الثاني" }, new { value=3, title="المستوى الثالث" },
                new { value=4, title="المستوى الرابع" }, new { value=5, title="الحسابات الفرعية" } },
            maximumPageSize = 500
        })));
        group.MapGet("/trial-balance/accounts", async (ReportsBackendService service, UserContext actor, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(await service.TrialAccountsAsync(actor, ct))));
        group.MapGet("/currency-differences/accounts", async (ReportsBackendService service, UserContext actor, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(await service.DifferenceAccountOptionsAsync(actor, ct))));
        group.MapPost("/{reportKey}/query", async (string reportKey, BackendReportFilter filter,
            ReportsBackendService service, UserContext actor, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(await service.QueryAsync(reportKey, filter, actor, ct))));
        group.MapPost("/{reportKey}/pdf", async (string reportKey, BackendReportFilter filter,
            ReportsBackendPrinter service, UserContext actor, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(await service.PrintAsync(reportKey, filter, actor, ct))));
    }

    private static bool CanRead(BackendReportDefinition d, UserContext actor)
    {
        try { ReportsBackendCatalog.Demand(d, actor); return true; }
        catch (ApiException e) when (e.HttpStatus == 403) { return false; }
    }
}
