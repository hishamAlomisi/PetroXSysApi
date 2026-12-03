namespace PetroX.Api.Features.StationBackend;

public sealed record MaterialWrite(string? Name, decimal Price, long StorageAccountId, string? Notes = "", string? Version = null, bool ConfirmDuplicate = false);
public sealed record PumpWrite(string? Name, long MaterialId, decimal CurrentRead, int PortsCount = 1, string? Notes = "", string? Version = null, bool ConfirmDuplicate = false);
public sealed record WorkerWrite(string? Name, long WorkTimeId, string? Phone = "", string? Notes = "", string? Version = null, bool ConfirmDuplicate = false);
public sealed record WorkerPumpWrite(long WorkerId, long PumpId, string? Notes = "", string? Version = null, bool ConfirmDuplicate = false);
public sealed record StationDelete(string? Version, bool Confirm = false);
public sealed record MaterialDto(long Id, string Name, decimal Price, long StorageAccountId, string Notes, string Version);
public sealed record PumpDto(long Id, string Name, long MaterialId, string MaterialName, decimal CurrentRead, int PortsCount, string Notes, string Version);
public sealed record WorkerDto(long Id, string Name, long WorkTimeId, string WorkTimeName, long AccountId, string Phone, string Notes, string Version);
public sealed record WorkerPumpDto(long Id, long WorkerId, string WorkerName, long PumpId, string PumpName, string Notes, string Version);
public sealed record TankWrite(string? Name, long MaterialId, decimal CapacityLiters, decimal AvailableLiters, string? Version = null, bool ConfirmDuplicate = false);
public sealed record TankDto(long Id, string Name, long MaterialId, string MaterialName, decimal CapacityLiters, decimal AvailableLiters, string Version);
public sealed record TankTransferWrite(long SourceTankId, long TargetTankId, decimal QuantityLiters, string? SourceVersion, string? TargetVersion, string? Notes = "", bool ConfirmDuplicate = false);
public sealed record TankTransferRecord(long Id,DateTime MovementDate,long SourceTankId,long TargetTankId,string SourceName,string TargetName,string MaterialName,decimal QuantityLiters,string Version);
public sealed record TankTransferChange(long SourceTankId,long TargetTankId,decimal QuantityLiters,string Version,bool Confirm=false);
public sealed record TankTransferDto(Guid OperationId, long SourceTankId, long TargetTankId, decimal QuantityLiters, decimal SourceBalance, decimal TargetBalance);
public sealed record TankTransferDraft(long SourceTankId,long TargetTankId,long MaterialId,decimal SourceBalance,decimal TargetBalance,decimal MaximumQuantityLiters,string SourceVersion,string TargetVersion);
public sealed record TankPumpStartRow(long PumpId, bool Selected, decimal PreviousRead, decimal? CurrentRead);
public sealed record TankPumpStartWrite(long TankId, DateTime EffectiveAt, IReadOnlyList<TankPumpStartRow>? Rows, string? Version, bool ConfirmDuplicate = false);
public sealed record TankPumpStartDto(long TankId, long MaterialId, IReadOnlyList<TankPumpStartRowDto> Rows, string Version);
public sealed record TankPumpStartRowDto(long PumpId, string PumpName, bool Selected, decimal PreviousRead, decimal? CurrentRead, decimal? Quantity);
public sealed record TankPumpHistoryEdit(decimal PreviousRead, decimal CurrentRead, DateTime EffectiveAt, string? Version, bool Confirm = false);
public sealed record StationMutationDto(long Id, bool Deleted = false);
public sealed record StationPage<T>(IReadOnlyList<T> Items, long Total, int Page, int PageSize);
public sealed record AmanatIncomeWrite(DateOnly Date, long AccountId, long MaterialId, decimal Quantity, decimal Percent = 0, string? Notes = "", string? Version = null, bool ConfirmDifferentDate = false, bool ConfirmDuplicate = false, bool ConfirmCreditLimit = false);
public sealed record AmanatSpendWrite(DateOnly Date, long AccountId, long MaterialId, long PumpId, long WorkerId, decimal Quantity, string? TargetName,
    string? CarType = "", string? CarNumber = "", string? DriverName = "", string? Phone = "", string? SpendNumber = "", string? Notes = "", string? Version = null, bool ConfirmDifferentDate = false, bool ConfirmInsufficientStock = false, bool ConfirmDuplicate = false, bool ConfirmCreditLimit = false);
public sealed record AmanatIncomeDto(long Id, long StoreEntryId, DateOnly Date, long AccountId, string AccountName, long MaterialId, string MaterialName, decimal Quantity, decimal Percent, string Notes, bool CanEdit, string Version);
public sealed record AmanatSpendDto(long Id, long StoreEntryId, DateOnly Date, long AccountId, string AccountName, long MaterialId, string MaterialName, long PumpId, string PumpName, long WorkerId, string WorkerName,
    decimal Quantity, decimal PreviousRead, decimal CurrentRead, string TargetName, string CarType, string CarNumber, string DriverName, string Phone, string SpendNumber, string Notes, long LastSaleEntryId, bool CanEdit, string Version);
public sealed record AmanatBalanceDto(long AccountId, long MaterialId, decimal GrossQuantity, decimal CommissionQuantity, decimal AvailableQuantity);
public sealed record StationReportFilter(DateOnly? From = null, DateOnly? To = null, long MaterialId = 0, long AccountId = 0, long TankId = 0, long WorkerId = 0, long PumpId = 0, long CurrencyId = 0, long WorkTimeId = 0, int Kind = 0, int Page = 1, int PageSize = 100);
public sealed record StationReportColumn(string Key, string Name, string Type);
public sealed record StationReportDto(IReadOnlyList<StationReportColumn> Columns, IReadOnlyList<IReadOnlyDictionary<string, object>> Rows, int Page, int PageSize, long TotalRows);

// The stock and accounting values displayed by these forms are computed by the server.
public sealed record StationInvoiceRow(long MaterialId, decimal Quantity, decimal Price);
public sealed record StationTankAllocation(long TankId, long MaterialId, decimal Quantity);
public sealed record StationCharge(long AccountId, decimal Amount, string? Notes = "");
public sealed record StationInvoiceWrite(DateOnly Date, long CurrencyId, long AccountId, decimal PayAmount,
    IReadOnlyList<StationInvoiceRow>? Rows, long SupplierAccountId = 0, long DifferenceAccountId = 0,
    string? PaymentMethod = "نقد", string? DriverName = "", string? TruckNumber = "", string? SupplierNotes = "", string? ReceiverName = "",
    bool SeparateReturnStorage = false, IReadOnlyList<StationTankAllocation>? TankAllocations = null,
    string? Notes = "", string? Version = null, bool Confirm = false, bool ConfirmDifferentDate = false, bool ConfirmDifference = false, bool ConfirmDuplicate = false, bool ConfirmCreditLimit = false);
public sealed record StationOpeningWrite(DateOnly Date, long MaterialId, decimal Quantity, decimal BuyPrice, long AccountId,
    IReadOnlyList<StationTankAllocation>? TankAllocations, string? StockVersion, string? Notes = "", string? Version = null, bool Confirm = false, bool ConfirmDifferentDate = false, bool ConfirmDuplicate = false, bool ConfirmCreditLimit = false);
public sealed record StationSettlementWrite(DateOnly Date, long MaterialId, decimal CurrentQuantity, long DifferenceAccountId,
    IReadOnlyList<StationTankAllocation>? TankAllocations, string? StockVersion, string? Notes = "", string? Version = null, bool Confirm = false, bool ConfirmDifferentDate = false, bool ConfirmDuplicate = false, bool ConfirmCreditLimit = false);
public sealed record StationPriceWrite(DateOnly Date, long MaterialId, decimal NewPrice, long SupplierAccountId, long CurrencyId,
    decimal ApprovedAmount, long ApprovedAccountId, long RemainingAccountId, string? StockVersion,
    string? Notes = "", string? Version = null, bool Confirm = false, bool ConfirmDifferentDate = false, bool ConfirmDuplicate = false, bool ConfirmCreditLimit = false);
public sealed record StationSpecialPurchaseWrite(DateOnly Date, long MaterialId, decimal Quantity, decimal MaterialAmount, decimal SalePrice,
    long SupplierAccountId, long CurrencyId, long PaymentAccountId, decimal PayAmount, long ChargesPaymentAccountId,
    IReadOnlyList<StationCharge>? Charges, bool CapitalizeCharges, IReadOnlyList<StationTankAllocation>? TankAllocations,
    string? StockVersion, string? Notes = "", string? Version = null, bool Confirm = false, bool ConfirmDifferentDate = false, bool ConfirmDifference = false, bool ConfirmDuplicate = false, bool ConfirmCreditLimit = false);
public sealed record StationStockDto(long MaterialId, decimal Quantity, decimal SalePrice, decimal BuyPrice, string Version);
public sealed record StationJournalDto(long AccountId, decimal Amount, long CurrencyId, decimal MainAmount, string Notes);
public sealed record StationDocumentDto(long EntryId, long DocumentId, string Kind, DateOnly Date, string Notes,
    IReadOnlyDictionary<string, object> Header, IReadOnlyList<IReadOnlyDictionary<string, object>> Rows,
    IReadOnlyList<StationJournalDto> Journal, IReadOnlyList<StationTankAllocation> TankAllocations, bool CanEdit, string Version);
public sealed record StationQuickSalesWrite(DateOnly Date, long CurrencyId, long WorkTimeId, string? PaymentMethod,
    long AccountId, decimal PayAmount, long DifferenceAccountId, IReadOnlyList<PetroX.Api.Features.DailySales.DailySalesRowWrite>? Rows,
    string? DraftVersion, string? Notes = "", string? Version = null, bool Confirm = false, bool ConfirmDifferentDate = false,
    bool ConfirmDifference = false, bool ConfirmInsufficientStock = false, bool ConfirmDuplicate = false, bool ConfirmCreditLimit = false);
public sealed record StationQuickSalesDraft(DateOnly Date, long WorkTimeId, IReadOnlyList<PetroX.Api.Features.DailySales.DailySalesRow> Rows, string Version);
