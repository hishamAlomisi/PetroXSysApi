using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using PetroX.Api.Features.Dashboard;
using PetroX.Api.Features.Reports;
using PetroX.Api.Infrastructure;
using PetroX.Api.Features.SystemBackend;
using PetroX.Api.Infrastructure.Backend;

namespace PetroX.Api.Services;

/// <summary>Queries and signs match the final desktop DashboardRepository. No business table is changed.</summary>
public sealed partial class DashboardService(Db db, IConfiguration configuration, SystemService? system = null)
{
    private static readonly string[] Titles = ["المبيعات", "تكلفة المبيعات", "إجمالي المخزون", "مردود مبيعات", "ديون العملاء والفواتير", "مستحقات الموردين", "اجمالي الإيرادات", "اجمالي المصروفات"];
    private static readonly string[] Keys = ["sales", "salesCost", "inventory", "salesReturns", "customerDebt", "supplierDues", "revenue", "expenses"];
    private static readonly string[] Accents = ["#149F79", "#3685DC", "#DC9723", "#9167CC", "#DE695C", "#D39724", "#1DA5A6", "#7579CF"];
    private sealed record Balance(long Id, string Number, int AgeBand, decimal Value);
    private sealed class Account { public long Id, FatherId; public string Number = "", FatherNumber = "", Name = "", Type = ""; }

    public async Task<DashboardResult> QueryAsync(DashboardFilter filter, UserContext actor, CancellationToken ct = default)
    {
        actor.Demand("frm_dashboard");
        var period = ResolvedPeriod.From(filter);
        var configured=system is null ? null : await system.VisibleDashboardAsync(actor,ct);
        if(configured is {Count:0}) return new(period.Start,period.End,DateTime.Now,"",[],null,null,null,null,null,null){ConfiguredItems=[]};
        bool sales = CanRead(actor, "شاشةالمبيعات3ToolStripMenuItem", "frmDailySalse3", "المحطاتToolStripMenuItem")
            || CanRead(actor, "تقريرعامالحركةاليوميةToolStripMenuItem", "frmGeneralReport", "تقاريرالمحطةToolStripMenuItem");
        bool stock = CanRead(actor, "تقريرالمخزونToolStripMenuItem", "frmStoreReport", "تقاريرالمحطةToolStripMenuItem");
        bool pumps = CanRead(actor, "تهيئةنظامالمحطاتToolStripMenuItem", "frmPumps", "المحطاتToolStripMenuItem");
        bool cash = CanRead(actor, "نقديةالصندوقToolStripMenuItem", "frm_FoundAmounts", "ts6");
        bool accounts = CanRead(actor, "كشفحسابToolStripMenuItem", "frmAccountsReports", "ts6");
        if(configured is not null)
        {
            bool Has(string key)=>configured.Any(x=>BackendSql.Text(x.Values["BuiltinKey"])==key);
            sales=Has("metric:0")||Has("metric:1")||Has("metric:3")||Has("section:sales")||Has("section:shifts");
            stock=Has("metric:2")||configured.Any(x=>BackendSql.Text(x.Values["SourceKind"]) is "Tanks" or "Stock");
            pumps=Has("section:pumps");cash=Has("section:payments");
            accounts=Has("metric:4")||Has("metric:5")||Has("metric:6")||Has("metric:7")||Has("section:debts")||configured.Any(x=>BackendSql.Text(x.Values["SourceKind"])=="Accounts");
        }
        await using var connection = await db.OpenAsync(ct);
        long currencyId = configuration.GetValue("PetroX:GeneralCurrencyId", 1L);
        string currency = "";
        await using (var command = new SqlCommand("SELECT CurrencyName FROM dbo.tblCurrencies WHERE ID=@currency", connection))
        { command.Parameters.Add("@currency", SqlDbType.BigInt).Value = currencyId; currency = Convert.ToString(await command.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture) ?? ""; }
        var values = new decimal?[8];
        var notes = Enumerable.Repeat("لا تتوفر صلاحية عرض هذا القسم", 8).ToArray();
        List<Balance> balances = [];
        if (sales || stock || cash || accounts)
        {
            if (sales || stock || accounts)
            {
            string rawSql = """
                SELECT
                COALESCE(SUM(CASE WHEN a.AccountNumber='431' THEN CONVERT(decimal(28,8),v.exchangeAmount) ELSE 0 END),0) AS Sales,
                COALESCE(SUM(CASE WHEN a.AccountNumber='328' THEN CONVERT(decimal(28,8),v.exchangeAmount) ELSE 0 END),0) AS Cost,
                COALESCE(SUM(CASE WHEN a.AccountNumber LIKE '1237%' THEN CONVERT(decimal(28,8),v.exchangeAmount) ELSE 0 END),0) AS Stock,
                COALESCE(SUM(CASE WHEN v.exchangeAmount<0 AND v.docType=N'فاتورة مرتجع مبيعات' THEN CONVERT(decimal(28,8),v.exchangeAmount) ELSE 0 END),0) AS Returns,
                COALESCE(SUM(CASE WHEN a.AccountNumber LIKE '123%' AND a.AccountNumber NOT LIKE '1238%' AND a.AccountNumber NOT LIKE '1237%' AND a.AccountNumber NOT LIKE '1233%' THEN CONVERT(decimal(28,8),v.exchangeAmount) ELSE 0 END),0) AS Customers,
                COALESCE(SUM(CASE WHEN a.AccountNumber LIKE '1238%' THEN CONVERT(decimal(28,8),v.exchangeAmount) ELSE 0 END),0) AS Suppliers,
                COALESCE(SUM(CASE WHEN a.AccountNumber LIKE '4%' AND (@all=1 OR a.AccountNumber NOT IN ('431','432')) THEN CONVERT(decimal(28,8),v.exchangeAmount) ELSE 0 END),0) AS Revenue,
                COALESCE(SUM(CASE WHEN a.AccountNumber LIKE '3%' AND (@all=1 OR a.AccountNumber<>'328') THEN CONVERT(decimal(28,8),v.exchangeAmount) ELSE 0 END),0) AS Expenses
                FROM dbo.vewMain2 v INNER JOIN dbo.tblAccounts a ON a.ID=v.AccountID
                WHERE (a.AccountNumber LIKE '123%' OR a.AccountNumber LIKE '3%' OR a.AccountNumber LIKE '4%'
                    OR (v.exchangeAmount<0 AND v.docType=N'فاتورة مرتجع مبيعات'))
                """ + period.Sql("v.theDate");
            await using (var command = Command(connection, period, rawSql))
            {
                command.Parameters.Add("@all", SqlDbType.Bit).Value = filter.IncludeAllRevenueExpenses;
                await using var reader = await command.ExecuteReaderAsync(ct);
                await reader.ReadAsync(ct);
                if (sales) { values[0] = Number(reader[0]); values[1] = -Number(reader[1]); values[3] = -Number(reader[3]); }
                if (stock) values[2] = Number(reader[2]);
                if (accounts) { values[4] = -Number(reader[4]); values[5] = Number(reader[5]); values[6] = Number(reader[6]); values[7] = -Number(reader[7]); }
            }
            }
            if (cash || accounts)
            {
                const string balanceSql = """
                    SELECT v.AccountID,LTRIM(RTRIM(a.AccountNumber)) AS AccountNumber,
                    CASE WHEN DATEDIFF(day,v.theDate,@asOf)<=30 THEN 0 WHEN DATEDIFF(day,v.theDate,@asOf)<=60 THEN 1 ELSE 2 END AS AgeBand,
                    -SUM(CONVERT(decimal(28,8),v.exchangeAmount)) AS Balance
                    FROM dbo.vewMain2 v INNER JOIN dbo.tblAccounts a ON a.ID=v.AccountID
                    WHERE (a.AccountNumber LIKE '121%' OR a.AccountNumber LIKE '123%')
                    """;
                await using var command = Command(connection, period, balanceSql + period.Sql("v.theDate") + " GROUP BY v.AccountID,LTRIM(RTRIM(a.AccountNumber)),CASE WHEN DATEDIFF(day,v.theDate,@asOf)<=30 THEN 0 WHEN DATEDIFF(day,v.theDate,@asOf)<=60 THEN 1 ELSE 2 END");
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct)) balances.Add(new(Convert.ToInt64(reader[0]), Convert.ToString(reader[1]) ?? "", Convert.ToInt32(reader[2]), Number(reader[3])));
            }
        }
        for (int i = 0; i < values.Length; i++) if (values[i].HasValue) notes[i] = i switch
        {
            0 => "ناتج استعلام المبيعات • الحساب 431", 1 => "تكلفة المبيعات • الحساب 328 • عكس إشارة ناتج الاستعلام",
            2 => "قيمة المخزون في حسابات 1237", 3 => "فواتير مرتجع المبيعات • القيود السالبة فقط",
            4 => "حسابات 123 باستثناء 1238 و1237 و1233 • عكس إشارة ناتج الاستعلام", 5 => "ناتج استعلام حسابات الموردين 1238",
            6 => filter.IncludeAllRevenueExpenses ? "جميع حسابات الإيرادات 4" : "حسابات الإيرادات 4 باستثناء 431 و432",
            _ => filter.IncludeAllRevenueExpenses ? "جميع حسابات المصروفات 3 • عكس الإشارة" : "حسابات المصروفات 3 باستثناء 328 • عكس الإشارة"
        };
        var metrics = Enumerable.Range(0, 8).Select(i => new DashboardMetric(Keys[i], Titles[i], values[i], currency, notes[i], Accents[i])).ToList();
        var dailySales = sales ? await ReadSales(connection, period, ct) : null;
        var tanks = stock ? await ReadTanks(connection, period, ct,configured is not null) : null;
        var pumpList = pumps ? await ReadPumps(connection, period, ct) : null;
        var paymentList = cash ? await ReadPayments(connection, balances, ct) : null;
        var shifts = sales ? await ReadShifts(connection, ct) : null;
        var ages = accounts ? Enumerable.Range(0, 3).Select(i => new DashboardDebtAge(new[] { "0 - 30 يوم", "31 - 60 يوم", "أكثر من 60 يوم" }[i], balances.Where(b => b.AgeBand == i && IsCustomer(b.Number)).Sum(b => b.Value))).ToList() : null;
        var result=new DashboardResult(period.Start, period.End, DateTime.Now, currency, metrics, dailySales, tanks, pumpList, paymentList, shifts, ages);
        return configured is null ? result : await ApplyConfigurationAsync(connection,result,configured,actor,period,ct);
    }

    private static bool IsCustomer(string n) => n.StartsWith("123", StringComparison.Ordinal) && !n.StartsWith("1238", StringComparison.Ordinal) && !n.StartsWith("1237", StringComparison.Ordinal) && !n.StartsWith("1233", StringComparison.Ordinal);
    private static SqlCommand Command(SqlConnection c, ResolvedPeriod p, string sql) { var cmd = new SqlCommand(sql, c) { CommandTimeout = 90 }; p.Bind(cmd); return cmd; }
    private static decimal Number(object v) => v is DBNull ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
    private static bool CanRead(UserContext actor, string menu, string form, params string[] parentMenus)
    {
        if (actor.PermissionGroupId == 1) return true;
        bool menuAllowed = false;
        foreach (var p in actor.Permissions)
        {
            if (p.ObjectName == "frm_container" && !p.Allowed && parentMenus.Contains(p.ControlName)) return false;
            if (p.ObjectName == "frm_container" && p.ControlName == menu) { if (!p.Allowed) return false; menuAllowed = true; }
            if (p.ObjectName == form && !p.Allowed) return false;
        }
        return menuAllowed;
    }

    private static async Task<List<DashboardDailySale>> ReadSales(SqlConnection c, ResolvedPeriod p, CancellationToken ct)
    {
        await using var cmd = Command(c, p, "SELECT CONVERT(date,e.theDate) AS SaleDate,COALESCE(SUM(CONVERT(decimal(28,8),d.deff)),0) AS Liters FROM dbo.tblStation_DailySalse d INNER JOIN dbo.tblStation_Entries s ON s.ID=d.st_EntryID INNER JOIN dbo.tblEntries e ON e.ID=s.entryID WHERE 1=1" + p.Sql("e.theDate") + " GROUP BY CONVERT(date,e.theDate) ORDER BY SaleDate");
        await using var r = await cmd.ExecuteReaderAsync(ct); List<DashboardDailySale> rows = [];
        while (await r.ReadAsync(ct)) rows.Add(new(DateOnly.FromDateTime(Convert.ToDateTime(r[0])), Number(r[1]), 0m));
        return rows;
    }
    private static async Task<List<DashboardFuelStock>> ReadTanks(SqlConnection c, ResolvedPeriod p, CancellationToken ct,bool current=false)
    {
        await using var cmd = Command(c, p, "SELECT t.id,t.tankName,m.materialName,t.capacityLiters,ISNULL(q.balance,0) AS Liters FROM dbo.tblStation_Tanks t LEFT JOIN dbo.tblMaterials m ON m.id=t.materialID LEFT JOIN (SELECT tankID,materialID,SUM(CASE WHEN direction=1 THEN quantityLiters ELSE -quantityLiters END) AS balance FROM dbo.tblStation_TankMovements WHERE 1=1" + (current?"":p.BeforeEnd("movementDate")) + " GROUP BY tankID,materialID) q ON q.tankID=t.id AND q.materialID=t.materialID ORDER BY t.tankName,t.id");
        await using var r = await cmd.ExecuteReaderAsync(ct); List<DashboardFuelStock> rows = [];
        while (await r.ReadAsync(ct))
        {
            decimal? capacity = r.IsDBNull(3) ? null : Number(r[3]); decimal liters = Number(r[4]);
            decimal? percentage = capacity > 0 ? Math.Clamp(liters / capacity.Value * 100m, 0m, 100m) : null;
            string color = percentage is null ? "#8B9BAD" : percentage < 30 ? "#FF5D65" : percentage < 50 ? "#F2B14C" : percentage < 85 ? "#25B3F4" : "#00CF91";
            rows.Add(new(Convert.ToInt64(r[0]), Convert.ToString(r[1]) ?? "", r.IsDBNull(2) ? "غير محددة" : Convert.ToString(r[2]) ?? "", liters, capacity, percentage, color));
        }
        return rows;
    }
    private static async Task<List<DashboardPump>> ReadPumps(SqlConnection c, ResolvedPeriod p, CancellationToken ct)
    {
        await using var cmd = Command(c, p, "SELECT p.pumpName,m.materialName,q.CurrentRead,q.MovementCount FROM dbo.tblPumps p LEFT JOIN dbo.tblMaterials m ON m.ID=p.materialID LEFT JOIN (SELECT d.pumpID,MAX(d.currentRead) AS CurrentRead,COUNT_BIG(*) AS MovementCount FROM dbo.tblStation_DailySalse d INNER JOIN dbo.tblStation_Entries s ON s.ID=d.st_EntryID INNER JOIN dbo.tblEntries e ON e.ID=s.entryID WHERE 1=1" + p.Sql("e.theDate") + " GROUP BY d.pumpID) q ON q.pumpID=p.ID ORDER BY p.ID");
        await using var r = await cmd.ExecuteReaderAsync(ct); List<DashboardPump> rows = [];
        while (await r.ReadAsync(ct)) rows.Add(new(Convert.ToString(r[0]) ?? "", r.IsDBNull(1) ? "غير محددة" : Convert.ToString(r[1]) ?? "", !r.IsDBNull(3) && Convert.ToInt64(r[3]) > 0 ? "نشط - ضخ جاري" : "متوقفة", r.IsDBNull(2) ? null : Number(r[2])));
        return rows;
    }
    private static async Task<List<DashboardPayment>> ReadPayments(SqlConnection c, List<Balance> balances, CancellationToken ct)
    {
        var all = new Dictionary<long, Account>();
        await using (var cmd = new SqlCommand("SELECT ID,FatherID,FatherNumber,AccountNumber,AccountName,AccountType FROM dbo.tblAccounts", c))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) { var a = new Account { Id = Convert.ToInt64(r[0]), FatherId = r.IsDBNull(1) ? 0 : Convert.ToInt64(r[1]), FatherNumber = Convert.ToString(r[2])?.Trim() ?? "", Number = Convert.ToString(r[3])?.Trim() ?? "", Name = Convert.ToString(r[4]) ?? "", Type = Convert.ToString(r[5])?.Trim() ?? "" }; all.Add(a.Id, a); }
        var numbers = all.Values.GroupBy(a => a.Number).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First());
        foreach (var a in all.Values) { if (numbers.TryGetValue(a.FatherNumber, out var father)) a.FatherId = father.Id; else if (!all.ContainsKey(a.FatherId)) a.FatherId = 0; }
        var roots = all.Values.Where(a => a.Number.StartsWith("121", StringComparison.Ordinal) && a.Number != "121" && a.Type == "رئيسي").Where(a => !HasAncestor(a, all)).OrderBy(a => a.Number, StringComparer.Ordinal).ThenBy(a => a.Id).ToList();
        var totals = roots.ToDictionary(a => a.Id, _ => 0m);
        foreach (var row in balances.Where(b => b.Number.StartsWith("121", StringComparison.Ordinal)))
        {
            if (!all.TryGetValue(row.Id, out var a) || a.Type != "فرعي") continue;
            var seen = new HashSet<long>();
            while (a != null && seen.Add(a.Id)) { if (totals.ContainsKey(a.Id)) { totals[a.Id] += row.Value; break; } a = all.GetValueOrDefault(a.FatherId); }
        }
        return roots.Select(a => new DashboardPayment(a.Name + " (" + a.Number + ")", totals[a.Id])).ToList();
    }
    private static bool HasAncestor(Account a, Dictionary<long, Account> all)
    {
        var seen = new HashSet<long> { a.Id };
        while (all.TryGetValue(a.FatherId, out var f) && seen.Add(f.Id)) { if (f.Number != "121" && f.Number.StartsWith("121", StringComparison.Ordinal) && f.Type == "رئيسي") return true; a = f; }
        return false;
    }
    private static async Task<List<DashboardOperation>> ReadShifts(SqlConnection c, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("SELECT ID,workTime FROM dbo.tblWorkTimes WHERE ID>1 ORDER BY ID", c);
        await using var r = await cmd.ExecuteReaderAsync(ct); List<DashboardOperation> rows = []; var now = DateTime.Now; var time = now.TimeOfDay;
        while (await r.ReadAsync(ct))
        {
            long id = Convert.ToInt64(r[0]); bool open = id == 2 ? time >= TimeSpan.FromHours(8) && time < TimeSpan.FromHours(17.5) : id == 3 && (time >= TimeSpan.FromHours(17.5) || time < TimeSpan.FromHours(2));
            var date = id == 2 ? now.Date.AddHours(8) : id == 3 ? now.Date.AddDays(time < TimeSpan.FromHours(2) ? -1 : 0).AddHours(17.5) : (DateTime?)null;
            rows.Add(new(id, Convert.ToString(r[1]) ?? "", id == 2 ? "08:00 – 17:30" : id == 3 ? "17:30 – 02:00" : "وقت الوردية غير محدد", date, id is 2 or 3 ? open ? "مفتوحة" : "مغلقة" : "غير محددة"));
        }
        return rows;
    }
}
