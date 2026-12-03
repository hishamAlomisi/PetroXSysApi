namespace PetroX.Api.Features.Lookups;

public sealed record AccountOption(long Id, string AccountNumber, string AccountName, long BranchId, string AccountType);
public sealed record AccountTreeOption(long Id, string AccountNumber, string AccountName, long? ParentId, string AccountType, bool IsLeaf,long BranchId=0);
public sealed record CurrencyOption(long Id, string Name, decimal ExchangePrice, bool IsDefault);
