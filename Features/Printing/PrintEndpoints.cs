using PetroX.Api.Contracts;
using PetroX.Api.Features.Reports;
using PetroX.Api.Infrastructure;
using PetroX.Api.Services;

namespace PetroX.Api.Features.Printing;

public sealed record PdfResult(string FileName, string MimeType, string Base64);

public static class PrintEndpoints
{
    public static IEndpointRouteBuilder MapPrintEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/print").RequireAuthorization().WithTags("Printing");
        group.MapPost("/vouchers/{kind}/{entryId:long}", async (string kind, long entryId, PrintService service, UserContext user, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(await service.VoucherAsync(kind, entryId, user, ct))));
        group.MapPost("/reports/accounts", async (AllAccountsPrintFilter filter, PrintService service, UserContext user, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(await service.AllAccountsAsync(filter, user, ct))));
        group.MapPost("/reports/account", async (AccountPrintFilter filter, PrintService service, UserContext user, CancellationToken ct) =>
            Results.Ok(ApiResponse.Success(await service.AccountAsync(filter, user, ct))));
        return app;
    }
}
