namespace PetroX.Api.Features.Vouchers;

public sealed record VoucherRequestState(string State, System.Text.Json.JsonElement? Result = null);

public record VoucherWriteRequest
{
    public DateOnly Date { get; init; }
    public decimal Amount { get; init; }
    public long CurrencyId { get; init; }
    public long? FromAccountId { get; init; }
    public long? ToAccountId { get; init; }
    public long? AccountId { get; init; }
    public long? FundAccountId { get; init; }
    public string Notes { get; init; } = "";
    public string HandedBy { get; init; } = "";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ReferenceNumber { get; init; }
    public bool ConfirmDifferentDate { get; init; }
    public bool ConfirmCreditLimit { get; init; }
    public bool ConfirmDuplicate { get; init; }
    // A client that copies a displayed voucher can retain its source identity.
    public long? SourceEntryId { get; init; }
}

public sealed record VoucherEditRequest : VoucherWriteRequest
{
    public string Version { get; init; } = "";
}

public sealed record VoucherDeleteRequest(string Version, bool Confirmed);
public sealed record VoucherDeleted(long EntryId, bool Deleted = true);

public sealed record VoucherDto
{
    public string Kind { get; init; } = "";
    public long EntryId { get; init; }
    public long DocumentId { get; init; }
    public long DocumentNumber { get; init; }
    public long LegacyNumber { get; init; }
    public string ReferenceNumber { get; init; } = "";
    public string DocumentType { get; init; } = "";
    public string PaymentMethod { get; init; } = "";
    public DateOnly Date { get; init; }
    public decimal Amount { get; init; }
    public string AmountText => Amount.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public long CurrencyId { get; init; }
    public string CurrencyName { get; init; } = "";
    public long FromAccountId { get; init; }
    public string FromAccountName { get; init; } = "";
    public long ToAccountId { get; init; }
    public string ToAccountName { get; init; } = "";
    public long? AccountId { get; init; }
    public string? AccountName { get; init; }
    public long? FundAccountId { get; init; }
    public string? FundAccountName { get; init; }
    public decimal? AccountAmount { get; init; }
    public string? AccountAmountText => AccountAmount?.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public long? AccountCurrencyId { get; init; }
    public string Notes { get; init; } = "";
    public string HandedBy { get; init; } = "";
    public long UserId { get; init; }
    public string UserName { get; init; } = "";
    public long Prints { get; init; }
    public string EnterTime { get; init; } = "";
    public bool Posted { get; init; }
    public bool CanEdit { get; init; }
    public string Version { get; init; } = "";
}

public sealed record VoucherPage(IReadOnlyList<VoucherDto> Items, int Page, int PageSize, long TotalCount, bool HasMore);
