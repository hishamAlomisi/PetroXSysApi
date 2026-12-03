using System.Globalization;

namespace PetroX.Api.Features.DailySales;

public static class SalesNumbers { public static string Text(decimal value) => value.ToString("0.############################", CultureInfo.InvariantCulture); }
public record DailySalesRowWrite
{
    public long PumpId { get; init; }
    public long MaterialId { get; init; }
    public long WorkerId { get; init; }
    public decimal PreviousRead { get; init; }
    public decimal CurrentRead { get; init; }
    public decimal Price { get; init; }
    public decimal Amanat { get; init; }
}
public record DailySalesPaymentWrite
{
    public long AccountId { get; init; }
    public decimal Amount { get; init; }
    public string Kind { get; init; } = "cash";
    public string Notes { get; init; } = "";
}
public record DailySalesWrite
{
    public DateOnly Date { get; init; }
    public long CurrencyId { get; init; }
    public long WorkTimeId { get; init; }
    public string Notes { get; init; } = "";
    public string DraftVersion { get; init; } = "";
    public IReadOnlyList<DailySalesRowWrite> Rows { get; init; } = [];
    public IReadOnlyList<DailySalesPaymentWrite> Payments { get; init; } = [];
    public long? DifferenceAccountId { get; init; }
    public bool ConfirmDifferentDate { get; init; }
    public bool ConfirmInsufficientStock { get; init; }
    public bool ConfirmDuplicate { get; init; }
    public bool ConfirmCreditLimit { get; init; }
}
public sealed record DailySalesEdit : DailySalesWrite
{
    public string Version { get; init; } = "";
    public bool Confirmed { get; init; }
}
public sealed record DailySalesDelete(string Version, bool Confirmed, bool DeleteAmanat = false);
public sealed record DailySalesDeleted(long EntryId, long DocumentId, bool Deleted = true);
public sealed record DailySalesRequestState(string State, System.Text.Json.JsonElement? Result = null);
public sealed record SalesWorker(long Id, string Name, long WorkTimeId, long AccountId);
public sealed record SalesOption(long Id, string Name);
public sealed record SalesCurrency(long Id, string Name, decimal ExchangeRate) { public string ExchangeRateText => SalesNumbers.Text(ExchangeRate); }
public sealed record SalesAccount(long Id, string Name, string Number, string ParentNumber);
public sealed record SalesPermissions(bool CanAdd, bool CanEdit, bool CanDelete, bool CanPrint);
public sealed record DailySalesLookups(IReadOnlyList<SalesCurrency> Currencies, IReadOnlyList<SalesOption> WorkTimes, IReadOnlyList<SalesWorker> Workers,
    IReadOnlyList<SalesOption> Materials, IReadOnlyList<SalesAccount> CashAccounts, IReadOnlyList<SalesAccount> BankAccounts,
    IReadOnlyList<SalesAccount> CreditAccounts, IReadOnlyList<SalesAccount> DifferenceAccounts, SalesPermissions Permissions);
public sealed record DailySalesRow
{
    public long RowId { get; init; }
    public long PumpId { get; init; }
    public string PumpName { get; init; } = "";
    public long MaterialId { get; init; }
    public string MaterialName { get; init; } = "";
    public long StorageId { get; init; }
    public long WorkerId { get; init; }
    public string WorkerName { get; init; } = "";
    public decimal PreviousRead { get; init; }
    public decimal? CurrentRead { get; init; }
    public decimal Amanat { get; init; }
    public decimal SoldQuantity { get; init; }
    public decimal TotalQuantity { get; init; }
    public decimal Price { get; init; }
    public decimal TotalAmount { get; init; }
    public decimal CostPrice { get; init; }
    public decimal AvailableStock { get; init; }
    public IReadOnlyList<SalesWorker> AllowedWorkers { get; init; } = [];
    public string PreviousReadText => SalesNumbers.Text(PreviousRead);
    public string? CurrentReadText => CurrentRead.HasValue ? SalesNumbers.Text(CurrentRead.Value) : null;
    public string AmanatText => SalesNumbers.Text(Amanat);
    public string SoldQuantityText => SalesNumbers.Text(SoldQuantity);
    public string TotalQuantityText => SalesNumbers.Text(TotalQuantity);
    public string PriceText => SalesNumbers.Text(Price);
    public string TotalAmountText => SalesNumbers.Text(TotalAmount);
    public string CostPriceText => SalesNumbers.Text(CostPrice);
    public string AvailableStockText => SalesNumbers.Text(AvailableStock);
}
public sealed record DailySalesDraft(DateOnly Date, long NextNumber, string Version, IReadOnlyList<DailySalesRow> Rows);
public sealed record DailySalesPayment : DailySalesPaymentWrite
{
    public string AccountName { get; init; } = "";
    public string AccountNumber { get; init; } = "";
    public string AmountText => SalesNumbers.Text(Amount);
}
public sealed record SalesMaterialTotal(long MaterialId, string MaterialName, decimal SoldQuantity, decimal Amanat, decimal TotalQuantity, decimal TotalAmount)
{
    public string SoldQuantityText => SalesNumbers.Text(SoldQuantity);
    public string AmanatText => SalesNumbers.Text(Amanat);
    public string TotalQuantityText => SalesNumbers.Text(TotalQuantity);
    public string TotalAmountText => SalesNumbers.Text(TotalAmount);
}
public record DailySaleDto
{
    public long EntryId { get; init; }
    public long DocumentId { get; init; }
    public long DocumentNumber { get; init; }
    public DateOnly Date { get; init; }
    public long CurrencyId { get; init; }
    public string CurrencyName { get; init; } = "";
    public long WorkTimeId { get; init; }
    public string WorkTimeName { get; init; } = "";
    public decimal BillTotal { get; init; }
    public decimal PayAmount { get; init; }
    public decimal Remaining { get; init; }
    public string PaymentMethod { get; init; } = "";
    public long AccountId { get; init; }
    public string AccountName { get; init; } = "";
    public long? DifferenceAccountId { get; init; }
    public string DifferenceAccountName { get; init; } = "";
    public string Notes { get; init; } = "";
    public long UserId { get; init; }
    public string UserName { get; init; } = "";
    public string EnterTime { get; init; } = "";
    public bool CanEdit { get; init; }
    public bool CanDelete { get; init; }
    public string BlockedReason { get; init; } = "";
    public string Version { get; init; } = "";
    public IReadOnlyList<DailySalesRow> Rows { get; init; } = [];
    public IReadOnlyList<DailySalesPayment> Payments { get; init; } = [];
    public IReadOnlyList<SalesMaterialTotal> MaterialTotals { get; init; } = [];
    public string BillTotalText => SalesNumbers.Text(BillTotal);
    public string PayAmountText => SalesNumbers.Text(PayAmount);
    public string RemainingText => SalesNumbers.Text(Remaining);
}
public sealed record DailySalesPage(IReadOnlyList<DailySaleDto> Items, int Page, int PageSize, long TotalCount, bool HasMore);
public sealed record DailySalesPreview(decimal BillTotal, decimal PayAmount, decimal Remaining, decimal CostTotal,
    IReadOnlyList<DailySalesRow> Rows, IReadOnlyList<SalesMaterialTotal> MaterialTotals, IReadOnlyList<string> Warnings)
{
    public string BillTotalText => SalesNumbers.Text(BillTotal);
    public string PayAmountText => SalesNumbers.Text(PayAmount);
    public string RemainingText => SalesNumbers.Text(Remaining);
    public string CostTotalText => SalesNumbers.Text(CostTotal);
}
