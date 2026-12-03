using Microsoft.Data.SqlClient;
using System.Data;
using PetroX.Api.Infrastructure;

namespace PetroX.Api.Features.Reports;

public sealed record ResolvedPeriod(DateOnly Start, DateOnly End, bool Through)
{
    public DateTime StartDate => Start.ToDateTime(TimeOnly.MinValue);
    public DateTime? EndExclusive => End == DateOnly.MaxValue ? null : End.AddDays(1).ToDateTime(TimeOnly.MinValue);
    public DateTime EndInclusive => End.ToDateTime(TimeOnly.MaxValue);
    public string Sql(string column) => (Through ? "" : $" AND {column}>=@start") + BeforeEnd(column);
    public string BeforeEnd(string column) => $" AND {column}" + (EndExclusive.HasValue ? "<@end" : "<=@end");
    public void Bind(SqlCommand command)
    {
        command.Parameters.Add("@start", SqlDbType.DateTime2).Value = StartDate;
        command.Parameters.Add("@end", SqlDbType.DateTime2).Value = EndExclusive ?? EndInclusive;
        command.Parameters.Add("@asOf", SqlDbType.DateTime2).Value = End.ToDateTime(TimeOnly.MinValue);
    }
    public static ResolvedPeriod From(DateFilter filter)
    {
        DateOnly start, end;
        var mode = filter.DateMode?.Trim().ToLowerInvariant() ?? "";
        switch (mode)
        {
            case "through": start = new DateOnly(1753, 1, 1); end = filter.Date; break;
            case "day": start = end = filter.Date; break;
            case "range":
                if (!filter.From.HasValue || !filter.To.HasValue) throw new ApiException(4001, "حدد بداية الفترة ونهايتها.", "from");
                start = filter.From.Value; end = filter.To.Value; break;
            case "month": start = new DateOnly(filter.Date.Year, filter.Date.Month, 1); end = new DateOnly(filter.Date.Year, filter.Date.Month, DateTime.DaysInMonth(filter.Date.Year, filter.Date.Month)); break;
            case "year": start = new DateOnly(filter.Date.Year, 1, 1); end = new DateOnly(filter.Date.Year, 12, 31); break;
            default: throw new ApiException(4001, "نوع الفترة غير صحيح.", "dateMode");
        }
        if (start > end) throw new ApiException(4001, "بداية الفترة يجب ألا تكون بعد نهايتها.", "from");
        if (start < new DateOnly(1753, 1, 1)) throw new ApiException(4001, "تاريخ التقرير يجب ألا يسبق 1753/01/01.", "date");
        return new(start, end, mode == "through");
    }
}
