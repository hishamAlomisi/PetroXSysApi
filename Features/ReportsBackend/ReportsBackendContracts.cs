using PetroX.Api.Features.Reports;

namespace PetroX.Api.Features.ReportsBackend;

public sealed class BackendReportFilter : DateFilter
{
    public BackendReportFilter() { DateMode = "through"; }
    public int ReportKind { get; set; }
    public int Level { get; set; }
    public bool HideZero { get; set; } = true;
    public int? Year { get; set; }
    public long? AccountId { get; set; }
    public IReadOnlyList<long>? AccountIds { get; set; }
    public long? MaterialId { get; set; }
    public long? TankId { get; set; }
    public long? PumpId { get; set; }
    public long? WorkerId { get; set; }
    public long? TimeId { get; set; }
    public long? StorageAccountId { get; set; }
    public long? SupplierAccountId { get; set; }
    public bool GroupTotals { get; set; }
    public long? CurrencyId { get; set; }
    public long? AccountGroupId { get; set; }
    public long? PermissionGroupId { get; set; }
    public string? DocumentType { get; set; }
    public bool GroupByAccount { get; set; }
    public bool GroupByDocument { get; set; }
    public bool GroupByDate { get; set; }
    public bool NoPreviousAmount { get; set; }
    public bool IncludeUnassigned { get; set; } = true;
    public bool MergeProfitLoss { get; set; }
    public bool HideIncomeExpense { get; set; }
    public string Side { get; set; } = "all";
    public long? UserId { get; set; }
    public bool ShowBalanceDetails { get; set; } = true;
    public bool OnlySelectedAccounts { get; set; }
    public bool IgnoreHistoryDate { get; set; }
    public long? HistoryId { get; set; }
    public string? OperationType { get; set; }
    public IReadOnlyList<int>? RowIndexes { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 100;
}

public sealed record BackendReportVariant(int Value, string Title);
public sealed record BackendReportDefinition(string Key, string Title, string FormName, string Domain,
    IReadOnlyList<string> Filters, IReadOnlyList<BackendReportVariant> Variants, bool PdfSupported,
    string QueryRoute, string? PdfRoute);
public sealed record BackendReportColumn(string Key, string Title, string ValueType, bool Hidden = false);
public sealed record BackendReportResult(string ReportKey, string Title,
    IReadOnlyList<BackendReportColumn> Columns, IReadOnlyList<Dictionary<string, object?>> Rows,
    int Page, int PageSize, int TotalRows, IReadOnlyDictionary<string, object?> Summary,
    IReadOnlyDictionary<string, object?> AppliedFilters, string? Template);
