using PetroX.Api.Contracts;
using PetroX.Api.Infrastructure;
using PetroX.Api.Features.AccountingBackend;

namespace PetroX.Api.Features.DocumentPrinting;

public static class DocumentPrintEndpoints
{
    public static IServiceCollection AddDocumentPrinting(this IServiceCollection services)=>services.AddScoped<BackendDocumentPrintService>();
    public static IEndpointRouteBuilder MapDocumentPrinting(this IEndpointRouteBuilder endpoints)
    {
        var group=endpoints.MapGroup("/api/v1/document-print").RequireAuthorization().WithTags("Saved document printing");
        group.MapPost("/station/{kind}/{entryId:long}",async(string kind,long entryId,UserContext actor,BackendDocumentPrintService service,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await service.StationAsync(kind,entryId,actor,ct))));
        group.MapPost("/journals/{kind}/{entryId:long}",async(string kind,long entryId,UserContext actor,BackendDocumentPrintService service,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await service.JournalAsync(kind,entryId,actor,ct))));
        group.MapPost("/currency-trades/{kind}/{entryId:long}",async(string kind,long entryId,UserContext actor,BackendDocumentPrintService service,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await service.TradeAsync(kind,entryId,actor,ct))));
        group.MapPost("/account-directory",async(AccountDirectoryPrintFilter filter,UserContext actor,BackendDocumentPrintService service,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await service.AccountDirectoryAsync(filter,actor,ct))));
        group.MapPost("/account-closure",async(ClosurePrintFilter filter,UserContext actor,BackendDocumentPrintService service,AccountingService accounting,CancellationToken ct)=>Results.Ok(ApiResponse.Success(await service.ClosureAsync(filter,actor,accounting,ct))));
        return endpoints;
    }
}
