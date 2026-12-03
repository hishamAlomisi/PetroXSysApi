namespace PetroX.Api.Features.Reports;

public class DateFilter
{
    public string DateMode { get; set; } = "day";
    public DateOnly Date { get; set; } = DateOnly.FromDateTime(DateTime.Today);
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
}

public class AllAccountsFilter : DateFilter
{
    public AllAccountsFilter() { DateMode = "through"; }
    public string ReportType { get; set; } = "balances";
    public long? CurrencyId { get; set; }
    public long? BranchId { get; set; }
    public string Side { get; set; } = "all";
    public bool HideZero { get; set; } = true;
    public bool HideRevenueExpenses { get; set; }
    public bool ShowRevenueExpenseDetails { get; set; }
    public IReadOnlyList<long>? AccountIds { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 100;
}

public class AccountFilter : DateFilter
{
    public AccountFilter() { DateMode = "through"; }
    public long AccountId { get; set; }
    public string CurrencyMode { get; set; } = "total";
    public long? CurrencyId { get; set; }
    public string? DocumentType { get; set; }
    public bool ShowBalance { get; set; } = true;
    public bool WithoutOpeningBalance { get; set; }
    public bool ShowInvoiceDetails { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 100;
}

public sealed record ReportColumn(string Key, string Title, bool Hidden = false);
public sealed class AllAccountsPrintFilter : AllAccountsFilter { public IReadOnlyList<int>? SelectedRowIndexes { get; set; } public string ExpectedSnapshotVersion { get; set; } = ""; }
public sealed class AccountPrintFilter : AccountFilter { public IReadOnlyList<int>? SelectedRowIndexes { get; set; } public string ExpectedSnapshotVersion { get; set; } = ""; }
public sealed record ReportCurrencyTotal(long? CurrencyId, string CurrencyName, decimal Debit, decimal Credit, decimal McDebit, decimal McCredit, decimal Balance);
public sealed record ReportResult(string Title, IReadOnlyList<ReportColumn> Columns,
    IReadOnlyList<Dictionary<string, object?>> Rows, int Page, int PageSize, int TotalRows,
    IReadOnlyList<ReportCurrencyTotal> Totals, string Template, string SnapshotVersion = "");

public sealed record ReportOptions(IReadOnlyList<object> DateModes, IReadOnlyList<object> ReportTypes,
    IReadOnlyList<object> CurrencyModes, IReadOnlyList<object> Sides, IReadOnlyList<object> Branches,
    IReadOnlyList<string> DocumentTypes, bool BranchFilteringSupported);
