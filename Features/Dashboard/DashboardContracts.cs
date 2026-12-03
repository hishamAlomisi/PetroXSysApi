using PetroX.Api.Features.Reports;

namespace PetroX.Api.Features.Dashboard;

public sealed class DashboardFilter : DateFilter
{
    public bool IncludeAllRevenueExpenses { get; set; }
}
public sealed record DashboardMetric(string Key, string Title, decimal? Value, string Unit, string Note, string Accent);
public sealed record DashboardDailySale(DateOnly Date, decimal Liters, decimal Amount);
public sealed record DashboardFuelStock(long TankId, string Name, string MaterialName, decimal Liters, decimal? Capacity, decimal? Percentage, string Color);
public sealed record DashboardPump(string Name, string Fuel, string Status, decimal? Reading);
public sealed record DashboardPayment(string Name, decimal Amount);
public sealed record DashboardOperation(long ShiftId, string Title, string Subtitle, DateTime? Date, string Status);
public sealed record DashboardDebtAge(string Name, decimal Amount);
public sealed record DashboardResult(DateOnly PeriodStart, DateOnly PeriodEnd, DateTime UpdatedAt, string Currency,
    IReadOnlyList<DashboardMetric> Metrics, IReadOnlyList<DashboardDailySale>? DailySales,
    IReadOnlyList<DashboardFuelStock>? FuelStocks, IReadOnlyList<DashboardPump>? Pumps,
    IReadOnlyList<DashboardPayment>? Payments, IReadOnlyList<DashboardOperation>? Operations,
    IReadOnlyList<DashboardDebtAge>? DebtAges)
{ public IReadOnlyList<DashboardConfiguredValue>? ConfiguredItems {get;init;} }
public sealed record DashboardValuePoint(string Label,string Detail,string Value,string Capacity="");
public sealed record DashboardConfiguredValue(long Id,string Title,string DisplayKind,string SourceKind,string BuiltinKey,string Unit,string Value,IReadOnlyList<DashboardValuePoint> Points,string Description)
{ public string IconKey { get; init; } = ""; }
