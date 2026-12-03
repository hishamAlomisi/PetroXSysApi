using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using PetroX.Api.Features.Reports;
using PetroX.Api.Infrastructure;
using PetroX.Api.Services;

namespace PetroX.Api.Features.ReportsBackend;

public sealed class ReportsBackendService(Db db)
{
    internal const int MaximumRows = 100000;
    private static readonly Dictionary<string, string> ColumnKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["حساب الامانات"]="accountName", ["المادة"]="materialName", ["الكمية المتبقية"]="balance",
        ["الوحدة"]="unit", ["الوارد"]="incoming", ["المنصرف"]="outgoing", ["الرقم"]="id",
        ["الكمية الواردة"]="quantity", ["نسبة الفائدة"]="interestRate", ["كمية الفائدة"]="interestQuantity",
        ["التاريخ"]="date", ["ملاحظات"]="notes", ["المستخدم"]="userName", ["وقت الادخال"]="enteredAt",
        ["المضخة"]="pumpName", ["العامل"]="workerName", ["الكمية"]="quantity", ["الجهة"]="targetName",
        ["نوع المركبة"]="carType", ["رقم المركبة"]="carNumber", ["السائق"]="driverName",
        ["تلفون السائق"]="driverPhone", ["رقم امر الصرف"]="spendNumber", ["اسم الخزان"]="tankName",
        ["اسم المادة"]="materialName", ["نوع الحركة"]="movementType", ["طريقة الحركة"]="movementMethod",
        ["إجمالي وارد"]="incoming", ["إجمالي منصرف"]="outgoing", ["العملة"]="currencyName",
        ["رقم الحساب"]="accountNumber", ["اسم الحساب"]="accountName", ["رصيد سابق"]="openingBalance",
        ["يناير"]="month1", ["فبراير"]="month2", ["مارس"]="month3", ["أبريل"]="month4",
        ["مايو"]="month5", ["يونيو"]="month6", ["يوليو"]="month7", ["اغسطس"]="month8",
        ["سبتمبر"]="month9", ["اكتوبر"]="month10", ["نوفمبر"]="month11", ["ديسمبر"]="month12"
    };
    private static readonly Dictionary<string, string> TrialTitles = new()
    {
        ["openingDebit"]="رصيد أول المدة مدين", ["openingCredit"]="رصيد أول المدة دائن",
        ["debit"]="حركة مدين", ["credit"]="حركة دائن", ["closingDebit"]="رصيد آخر المدة مدين",
        ["closingCredit"]="رصيد آخر المدة دائن", ["accountNumber"]="رقم الحساب",
        ["accountName"]="اسم الحساب", ["level"]="المستوى"
    };

    public async Task<List<string>> ReportDocumentTypesAsync(string key, UserContext actor, CancellationToken ct)
    {
        var query = key switch {
            "cash-movement" => "SELECT DISTINCT doctype FROM dbo.vewFoundAmount WHERE doctype IS NOT NULL AND NOT EXISTS(SELECT 1 FROM #BackendReportExcludedAccounts x WHERE x.ID=accountID) ORDER BY doctype",
            "operation-history" => "SELECT DISTINCT doctype FROM dbo.tblHistory WHERE doctype IS NOT NULL ORDER BY doctype",
            _ => throw new ApiException(4040,"التقرير غير موجود.","key",404)
        };
        ReportsBackendCatalog.Demand(ReportsBackendCatalog.Find(key),actor);
        await using var connection=await db.OpenAsync(ct);
        await FillIdsAsync(connection,"#BackendReportExcludedAccounts",await LookupService.LoadForbiddenAccountIdsAsync(connection,null,actor,"report",ct),ct);
        await using var cmd=new SqlCommand(query,connection);
        await using var reader=await cmd.ExecuteReaderAsync(ct);
        var result=new List<string>();
        while (await reader.ReadAsync(ct)) result.Add(Text(reader[0]));
        return result;
    }

    public async Task<object> DifferenceAccountOptionsAsync(UserContext actor, CancellationToken ct)
    {
        ReportsBackendCatalog.Demand(ReportsBackendCatalog.Find("currency-differences"), actor);
        await using var connection = await db.OpenAsync(ct);
        var excluded = await LookupService.LoadForbiddenAccountIdsAsync(connection, null, actor, "report", ct);
        await FillIdsAsync(connection, "#BackendReportExcludedAccounts", excluded, ct);
        var scope = await PrepareReportBranchAsync(connection, actor, null, ct);
        const string sql = """
            SELECT ID, CASE WHEN UserGroupName=N'مدراء النظام' THEN N'المركز الرئيسي' ELSE UserGroupName END
            FROM dbo.tblUserGroup WHERE @scope=0 OR ID=@scope ORDER BY ID;
            SELECT a.ID, a.AccountName, b.BranchId
            FROM dbo.tblAccounts a LEFT JOIN #BackendBranchAccounts b ON b.ID=a.ID
            WHERE a.AccountNumber LIKE '412%' AND a.AccountNumber<>'412'
              AND (@scope=0 OR b.BranchId=@scope)
              AND NOT EXISTS(SELECT 1 FROM #BackendReportExcludedAccounts e WHERE e.ID=a.ID)
            ORDER BY a.AccountNumber,a.ID,b.BranchId;
            """;
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@scope", SqlDbType.BigInt).Value = scope;
        await using var reader = await command.ExecuteReaderAsync(ct);
        var branches = new List<object>();
        while (await reader.ReadAsync(ct))
            branches.Add(new { id = Convert.ToInt64(reader[0]), name = Text(reader[1]) });
        await reader.NextResultAsync(ct);
        var accounts = new List<object>();
        long? lastAccount = null;
        var branchIds = new List<long>();
        while (await reader.ReadAsync(ct))
        {
            long id = Convert.ToInt64(reader[0]);
            if (id != lastAccount)
            {
                lastAccount = id;
                branchIds = new List<long>();
                accounts.Add(new { id, name = Text(reader[1]), branchIds });
            }
            if (!reader.IsDBNull(2)) branchIds.Add(Convert.ToInt64(reader[2]));
        }
        return new { branches, accounts, scope };
    }

    public async Task<object> TrialAccountsAsync(UserContext actor, CancellationToken ct)
    {
        ReportsBackendCatalog.Demand(ReportsBackendCatalog.Find("trial-balance"), actor);
        await using var connection = await db.OpenAsync(ct);
        var excluded = await LookupService.LoadForbiddenAccountIdsAsync(connection, null, actor, "report", ct);
        using var support = new SqlCommand("SELECT CASE WHEN OBJECT_ID('dbo.tblBranches2') IS NOT NULL AND COL_LENGTH('dbo.tblAccounts','branchID') IS NOT NULL THEN 1 ELSE 0 END", connection);
        bool branchesAvailable = Convert.ToInt32(await support.ExecuteScalarAsync(ct)) == 1;
        var branches = new List<object>();
        if (branchesAvailable)
        {
            using var branchQuery = new SqlCommand("SELECT ID,BranchName FROM dbo.tblBranches2 ORDER BY ID", connection);
            await using var reader = await branchQuery.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) branches.Add(new { id = Convert.ToInt64(reader[0]), name = Text(reader[1]) });
        }
        string branchColumn = branchesAvailable ? "ISNULL(a.BranchID,0)" : "0";
        using var accountsQuery = new SqlCommand("SELECT a.ID,a.AccountNumber,a.AccountName,a.AccountType,p.ID," + branchColumn +
            " FROM dbo.tblAccounts a JOIN dbo.tblAccounts p ON p.AccountNumber=a.FatherNumber WHERE a.AccountNumber<>'0' ORDER BY a.AccountNumber,a.ID", connection);
        await using var accountsReader = await accountsQuery.ExecuteReaderAsync(ct);
        var accounts = new List<object>();
        while (await accountsReader.ReadAsync(ct))
        {
            long id = Convert.ToInt64(accountsReader[0]);
            if (!excluded.Contains(id)) accounts.Add(new { id, accountNumber = Text(accountsReader[1]), accountName = Text(accountsReader[2]),
                isLeaf = Text(accountsReader[3]) == "فرعي", parentId = Convert.ToInt64(accountsReader[4]), branchId = Convert.ToInt64(accountsReader[5]) });
        }
        return new { branches, accounts };
    }

    public async Task<BackendReportResult> QueryAsync(string key, BackendReportFilter filter, UserContext actor, CancellationToken ct = default)
    {
        var d = ReportsBackendCatalog.Find(key);
        var loaded = await LoadAsync(d, filter, actor, false, ct);
        using var data = loaded.Data;
        var columns = data.Columns.Cast<DataColumn>().Select(c => new BackendReportColumn(
            ColumnKeys.GetValueOrDefault(c.ColumnName, c.ColumnName),
            key == "trial-balance" ? TrialTitles.GetValueOrDefault(c.ColumnName, c.ColumnName) : c.ColumnName,
            c.DataType == typeof(string) && data.Rows.Cast<DataRow>().Select(row => Text(row[c])).FirstOrDefault(text => text.Trim().Length > 0) is string sample && ProjectedDecimal(sample, out _) ? "decimal" : TypeName(c.DataType), HiddenColumn(key,c,filter))).ToArray();
        List<Dictionary<string, object?>> rows = [];
        long start = (long)(filter.Page - 1) * filter.PageSize;
        foreach (DataRow r in data.Rows.Cast<DataRow>().Skip((int)start).Take(filter.PageSize))
        {
            var row = new Dictionary<string, object?>();
            for (int i=0; i<columns.Length; i++) row[columns[i].Key] = r.IsNull(i) ? null : r[i];
            var style = ReportRowStyle(key, r, (int)start + rows.Count, filter.ReportKind);
            row["rowKind"] = style.Kind;
            row["rowTone"] = style.Tone;
            if (data.ExtendedProperties["redRows"] is HashSet<int> red && red.Contains((int)start + rows.Count)) row["loss"] = true;
            rows.Add(row);
        }
        return new(key, loaded.Title, columns, rows, filter.Page, filter.PageSize, data.Rows.Count,
            loaded.Summary, loaded.AppliedFilters, loaded.Template);
    }

    internal static bool HiddenColumn(string key, DataColumn c, BackendReportFilter filter) =>
        c.ColumnName is "level" or "sort" or "det" or "pumpID" or "AccountID" or "currencyID" or "thenumber" or " المستوى" or "rowType" or "docid" or "columnsname" or "Description" or "DescriptionNew"
                || key=="currency-differences" && c.ColumnName=="العملة"
                || key=="operation-history" && c.ColumnName=="historyId"
                || key=="general-ledger" && (c.Ordinal==5 || c.ColumnName.Equals("accountID",StringComparison.OrdinalIgnoreCase))
                || (key is "financial-position" or "profit-loss") && c.Ordinal == 3
        || key=="currency-differences" && !filter.ShowBalanceDetails && (c.ColumnName is "الرصيد" or "حالته");

    internal async Task<LoadedBackendReport> LoadAsync(BackendReportDefinition d, BackendReportFilter f,
        UserContext actor, bool print, CancellationToken ct)
    {
        ReportsBackendCatalog.Demand(d, actor, print,f.RowIndexes is not null);
        Validate(d, f, print);
        var p = ResolvedPeriod.From(f);
        if (!p.EndExclusive.HasValue) throw new ApiException(4001, "الحد الأقصى لهذا التقرير هو 9999/12/30.", "date");
        await using var c = await db.OpenAsync(ct);
        var forbidden = await LookupService.LoadForbiddenAccountIdsAsync(c, null, actor, "report", ct);
        if (f.AccountId is >0 && forbidden.Contains(f.AccountId.Value)) throw new ApiException(4031, "ليس لديك صلاحية عرض هذا الحساب.", "accountId", 403);
        if (new[]{f.StorageAccountId,f.SupplierAccountId}.Any(id=>id is >0&&forbidden.Contains(id.Value)))throw new ApiException(4031,"ليس لديك صلاحية عرض أحد الحسابات المحددة.",null,403);
        await FillIdsAsync(c, "#BackendReportExcludedAccounts", forbidden, ct);
        var selected = f.AccountIds?.Distinct().ToArray() ?? (d.Key == "trial-balance" && f.AccountId is >0 ? [f.AccountId.Value] : Array.Empty<long>());
        if (selected.Any(forbidden.Contains)) throw new ApiException(4031, "ليس لديك صلاحية عرض أحد الحسابات المحددة.", "accountIds", 403);
        if (d.Key == "trial-balance")
        {
            await FillIdsAsync(c, "#BackendReportSelectedAccounts", selected, ct);
            await using var invalid = new SqlCommand("SELECT COUNT_BIG(*) FROM #BackendReportSelectedAccounts x WHERE NOT EXISTS(SELECT 1 FROM dbo.tblAccounts a WHERE a.ID=x.ID AND a.AccountType=N'فرعي' AND a.AccountNumber>'0')", c);
            if (Convert.ToInt64(await invalid.ExecuteScalarAsync(ct)) != 0) throw new ApiException(4001, "اختر الحسابات الفرعية من دليل الحسابات.", "accountIds");
        }
        if(d.Key=="overdue-accounts")
        {
            if(f.AccountId is >0)selected=selected.Append(f.AccountId.Value).Distinct().ToArray();
            await FillIdsAsync(c,"#BackendReportSelectedAccounts",selected,ct);
        }
        if(d.Key=="currency-trades")
        {
            if(f.AccountGroupId is >0)
            {
                await using var group=new SqlCommand("SELECT AccountsList FROM dbo.tblAccountsGroups WHERE ID=@id",c);group.Parameters.Add("@id",SqlDbType.BigInt).Value=f.AccountGroupId.Value;
                var raw=await group.ExecuteScalarAsync(ct);if(raw is null)throw new ApiException(4004,"مجموعة الحسابات غير موجودة.","accountGroupId",404);
                selected=Text(raw).Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Select(v=>long.TryParse(v,out var id)?id:0).Where(id=>id>0&&!forbidden.Contains(id)).Distinct().ToArray();
            }
            await FillIdsAsync(c,"#BackendReportSelectedAccounts",selected,ct);
        }
        long? effectiveGroup=null;
        decimal exchangePrice=1;
        if(d.Key is "branch-accounts" or "currency-differences" or "profit-loss")
        {
            effectiveGroup=await PrepareReportBranchAsync(c,actor,f.PermissionGroupId,ct);
            if(effectiveGroup>0)
            {
                await using var branch=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.tblUserGroup WHERE ID=@id",c);branch.Parameters.Add("@id",SqlDbType.BigInt).Value=effectiveGroup;
                if(Convert.ToInt64(await branch.ExecuteScalarAsync(ct))==0)throw new ApiException(4004,"الفرع المحدد غير موجود.","permissionGroupId",404);
            }
            if(f.AccountId is >0)selected=selected.Append(f.AccountId.Value).Distinct().ToArray();
            await FillIdsAsync(c,"#BackendReportSelectedAccounts",selected,ct);
            string invalidQuery=d.Key=="currency-differences"?CurrencyDifferenceReportsBackend.Selection:"SELECT COUNT_BIG(*) FROM #BackendReportSelectedAccounts x WHERE NOT EXISTS(SELECT 1 FROM dbo.tblAccounts a WHERE a.ID=x.ID)";
            await using(var invalid=new SqlCommand(invalidQuery,c))
                if(Convert.ToInt64(await invalid.ExecuteScalarAsync(ct))!=0)throw new ApiException(4001,d.Key=="currency-differences"?"اختر حسابات الفوارق التابعة للحساب 412.":"الحساب المحدد غير موجود.","accountIds");
            if(d.Key=="branch-accounts"&&f.ReportKind==2)
            {
                if(f.CurrencyId is not >0)throw new ApiException(4001,"اختر عملة التحويل.","currencyId");
                await using var rate=new SqlCommand("SELECT ExchangePrice FROM dbo.tblCurrencies WHERE ID=@id",c);rate.Parameters.Add("@id",SqlDbType.BigInt).Value=f.CurrencyId.Value;
                object? value=await rate.ExecuteScalarAsync(ct);if(value is null)throw new ApiException(4004,"العملة المحددة غير موجودة.","currencyId",404);
                exchangePrice=Amount(value);if(exchangePrice<=0)throw new ApiException(4001,"سعر تحويل العملة غير صحيح.","currencyId");
            }
        }
        string query = d.Key switch
        {
            "trial-balance" => ReportsBackendSql.TrialBalance,
            "monthly-balances" => ReportsBackendSql.Monthly,
            "amanat" => f.ReportKind switch { 0=>ReportsBackendSql.Amanat0, 1=>ReportsBackendSql.Amanat1, 2=>ReportsBackendSql.Amanat2, _=>ReportsBackendSql.Amanat3 },
            "tanks" => f.ReportKind switch { 0=>ReportsBackendSql.TankSummary, 1=>ReportsBackendSql.TankTotals, _=>ReportsBackendSql.TankDetails },
            "station-sales" => StationReportsBackendSql.Sales(f),
            "station-purchases" => StationReportsBackendSql.Purchases(f),
            "station-daily" => StationReportsBackendSql.Daily(f),
            "station-stock" => StationReportsBackendSql.Stock(f),
            "station-costs" => StationReportsBackendSql.Costs(f),
            "financial-position" => "SELECT ID,AccountNumber,AccountName,FatherNumber,AccountReference FROM dbo.tblAccounts WHERE NOT EXISTS(SELECT 1 FROM #BackendReportExcludedAccounts x WHERE x.ID=tblAccounts.ID) ORDER BY ID",
            "general-ledger" => AccountReportsBackendSql.GeneralLedger,
            "cash-movement" => f.ReportKind==0?AccountReportsBackendSql.Cash0(f):AccountReportsBackendSql.Cash3(f),
            "currency-trades" => CurrencyTradesSql(f,false),
            "branch-accounts" => BranchReportsBackendSql.Query(f),
            "currency-differences" => CurrencyDifferenceReportsBackend.Query(f),
            "profit-loss" => "SELECT ID,AccountNumber,AccountName,FatherNumber,AccountReference FROM dbo.tblAccounts WHERE NOT EXISTS(SELECT 1 FROM #BackendReportExcludedAccounts x WHERE x.ID=tblAccounts.ID) ORDER BY ID",
            "overdue-accounts" => OperationalReportsBackend.Overdue,
            "operation-history" => OperationalReportsBackend.History,
            _=>throw new InvalidOperationException("Report registry has no query.")
        };
        await using var cmd = new SqlCommand(query, c) { CommandTimeout=90 };
        Bind(cmd, f, p, selected.Length);
        if(effectiveGroup.HasValue)cmd.Parameters["@permissionGroupId"].Value=effectiveGroup.Value;
        cmd.Parameters.Add("@exchangePrice",SqlDbType.Decimal).Value=exchangePrice;
        DataTable table = await ReadAsync(cmd, ct);
        decimal? profitAmount=null,profitExpenses=null,profitIncome=null;
        if(d.Key=="operation-history"&&f.ReportKind==1)
        {
            using var history=table;table=OperationalReportsBackend.HistoryDetails(history);
        }
        if(d.Key=="profit-loss")
        {
            using var accounts=table;HashSet<long> excluded=[];
            await using(var exclusion=new SqlCommand("SELECT AccountsList FROM dbo.tblAccountsGroups WHERE ID=5",c))
                foreach(string token in Text(await exclusion.ExecuteScalarAsync(ct)).Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))if(long.TryParse(token,out var id)&&id>0)excluded.Add(id);
            string predicate="NOT EXISTS(SELECT 1 FROM #BackendReportExcludedAccounts x WHERE x.ID=v.AccountID) AND (@permissionGroupId=0 OR EXISTS(SELECT 1 FROM #BackendBranchAccounts b WHERE b.ID=v.AccountID AND b.BranchId=@permissionGroupId))";
            await using var valuesCommand=new SqlCommand("SELECT v.AccountNumber,N'' AS Father,SUM(v.exchangeAmount) AS Amount FROM dbo.view1 v WHERE (@fromDate IS NULL OR v.thed>=@fromDate) AND v.thed<@endDate AND "+predicate+" GROUP BY v.AccountNumber",c){CommandTimeout=90};Bind(valuesCommand,f,p,0);valuesCommand.Parameters["@permissionGroupId"].Value=effectiveGroup??0;
            using var values=await ReadAsync(valuesCommand,ct);var ledger=values.Rows.Cast<DataRow>().Select(r=>new FinancialLedgerValue(Text(r[0]),Text(r[1]),r.IsNull(2)?0:Convert.ToDecimal(r[2],CultureInfo.InvariantCulture))).ToArray();
            await using var presentCommand=new SqlCommand("SELECT DISTINCT v.AccountNumber FROM dbo.view1 v WHERE "+predicate,c){CommandTimeout=90};Bind(presentCommand,f,p,0);presentCommand.Parameters["@permissionGroupId"].Value=effectiveGroup??0;
            using var present=await ReadAsync(presentCommand,ct);var session=new ProfitSession(accounts,string.Join(',',excluded.Prepend(0)),excluded,ledger,present.Rows.Cast<DataRow>().Select(r=>Text(r[0])).ToArray(),ct);
            var result=ProfitLossReportsBackend.BuildProfitReport(session,new(){DisplayNumber = actor.DisplayNumber, Level=f.Level switch{1=>"1st",2=>"2nd",3=>"3rd",_=>"4th"}});
            table=result.Table;table.ExtendedProperties["redRows"]=result.RedRows;profitExpenses=result.Expenses;profitIncome=result.Income;profitAmount=result.Income+result.Expenses;
        }
        if(d.Key=="currency-differences")
        {
            using var ledger=table;
            table=CurrencyDifferenceReportsBackend.Build(ledger,f,p.Through?null:p.StartDate);
        }
        if(d.Key=="branch-accounts"&&f.ReportKind!=3&&table.Rows.Count>0)
        {
            await using var totalsCommand=new SqlCommand(BranchReportsBackendSql.Query(f,true),c){CommandTimeout=90};Bind(totalsCommand,f,p,selected.Length);
            totalsCommand.Parameters["@permissionGroupId"].Value=effectiveGroup??0;
            totalsCommand.Parameters.Add("@exchangePrice",SqlDbType.Decimal).Value=exchangePrice;
            using var totals=await ReadAsync(totalsCommand,ct);
            AppendBranchTotals(table,totals,f);
        }
        if(d.Key=="cash-movement"&&f.ReportKind==0&&table.Rows.Count>0)
        {
            foreach (var (marker, sql) in new[]{("firstTotal",AccountReportsBackendSql.Cash1(f)),("firstClosing",AccountReportsBackendSql.Cash2(f))})
            {
                table.ExtendedProperties[marker]=table.Rows.Count;
                await using var totalCmd=new SqlCommand(sql,c){CommandTimeout=90};
                Bind(totalCmd,f,p,0);using var total=await ReadAsync(totalCmd,ct);table.Merge(total);
            }
        }
        if(d.Key=="currency-trades")
        {await using var totalCmd=new SqlCommand(CurrencyTradesSql(f,true),c){CommandTimeout=90};Bind(totalCmd,f,p,selected.Length);using var total=await ReadAsync(totalCmd,ct);table.Merge(total);}
        if(d.Key=="financial-position")
        {
            using var accounts=table;
            string excludedSource="0";HashSet<long> excluded=[];
            await using(var excludedCommand=new SqlCommand("SELECT AccountsList FROM dbo.tblAccountsGroups WHERE ID=5",c))
            {
                excludedSource=Text(await excludedCommand.ExecuteScalarAsync(ct));
                foreach(string token in excludedSource.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
                    if(long.TryParse(token,out var id)&&id>0)excluded.Add(id);
            }
            await using var ledgerCommand=new SqlCommand("SELECT AccountNumber,Father,SUM(exchangeAmount) AS Amount FROM dbo.vewMain WHERE (@fromDate IS NULL OR thed>=@fromDate) AND thed<@endDate AND NOT EXISTS(SELECT 1 FROM #BackendReportExcludedAccounts x WHERE x.ID=vewMain.AccountID) GROUP BY AccountNumber,Father",c){CommandTimeout=90};Bind(ledgerCommand,f,p,0);
            using var ledger=await ReadAsync(ledgerCommand,ct);
            var values=ledger.Rows.Cast<DataRow>().Select(r=>new FinancialLedgerValue(Text(r[0]),Text(r[1]),r.IsNull(2)?0:Convert.ToDecimal(r[2],CultureInfo.InvariantCulture))).ToArray();
            var session=new FinancialSession(accounts,string.Join(',',excluded.Prepend(0)),excluded,values,ct,actor.DisplayNumber);
            string level=f.Level switch{0=>"AllLevels",1=>"1st",2=>"2nd",3=>"3rd",4=>"4th",_=>"5th"};
            table=FinancialReportsBackend.BuildReport(session,level,"");
        }
        if(d.Key=="station-stock"&&f.ReportKind==2&&table.Rows.Count>0)
        {
            await using var totalCommand=new SqlCommand(StationReportsBackendSql.StockTotal(),c){CommandTimeout=90};Bind(totalCommand,f,p,0);
            using var total=await ReadAsync(totalCommand,ct);table.Merge(total);
        }
        if (d.Key == "monthly-balances")
        {
            await using var openingCommand = new SqlCommand(ReportsBackendSql.MonthlyOpening, c) { CommandTimeout=90 };
            Bind(openingCommand, f, p, 0);
            using var openings = await ReadAsync(openingCommand, ct);
            var previous = openings.Rows.Cast<DataRow>().ToDictionary(r => (Text(r[1]), Text(r[2])), r => r[0]);
            foreach (DataRow r in table.Rows) if (previous.TryGetValue((Text(r[13]), Text(r[14])), out var value)) r[12]=value;
        }
        Dictionary<string, object?> summary = [];
        if(table.Rows.Count>MaximumRows){table.Dispose();throw new ApiException(4001,"التقرير كبير؛ اختر فترة أقصر أو مرشحاً محدداً.");}
        if(d.Key=="currency-differences")summary["currencies"]=table.Rows.Cast<DataRow>().Where(r=>Text(r["rowType"])=="total").Select(r=>new{currencyId=r["currencyID"],currency=r["العملة"],debit=r["مدين"],credit=r["دائن"],balance=r["الرصيد"],state=r["حالته"]}).ToArray();
        if(d.Key=="profit-loss"){summary["expenses"]=profitExpenses;summary["income"]=profitIncome;summary["profit"]=profitAmount;}
        if (d.Key == "trial-balance" && table.Rows.Count >0)
        {
            var total = table.Rows[table.Rows.Count - 1];
            foreach (var field in new[] { "openingDebit", "openingCredit", "debit", "credit", "closingDebit", "closingCredit" }) summary[field]=Amount(total[field]);
            decimal difference = Amount(total["closingCredit"]) - Amount(total["closingDebit"]);
            summary["difference"]=difference; summary["balanced"]=TrialBalanced(total);
        }
        var variant = d.Variants.Single(v => v.Value == f.ReportKind);
        var applied = new Dictionary<string, object?> { ["dateMode"]=f.DateMode, ["from"]=p.Through?null:p.Start,
            ["to"]=p.End, ["reportKind"]=f.ReportKind };
        if (d.Key == "trial-balance") { applied["level"]=f.Level; applied["hideZero"]=f.HideZero; applied["accountIds"]=selected; }
        if (d.Key == "monthly-balances") applied=new() { ["year"]=f.Year ?? f.Date.Year };
        if (d.Key == "amanat") { applied["accountId"]=f.AccountId; applied["materialId"]=f.MaterialId; if(f.ReportKind==3)applied["pumpId"]=f.PumpId; }
        if (d.Key == "tanks") { applied["materialId"]=f.MaterialId; applied["tankId"]=f.TankId; }
        if(d.Key=="profit-loss"){applied["level"]=f.Level;applied["permissionGroupId"]=effectiveGroup;}
        if(d.Key=="overdue-accounts"){applied["asOfDate"]=f.Date;applied["minimumDays"]=30;applied["accountId"]=f.AccountId;applied["accountIds"]=selected;}
        if(d.Key=="operation-history"){applied["userId"]=f.UserId;applied["historyId"]=f.HistoryId;applied["operationType"]=f.OperationType;applied["documentType"]=f.DocumentType;}
        if(d.Key is "branch-accounts" or "currency-differences")
        {
            applied["accountId"]=f.AccountId;applied["accountIds"]=selected;applied["currencyId"]=f.CurrencyId;applied["permissionGroupId"]=effectiveGroup;
            if(d.Key=="currency-differences")applied["noPreviousAmount"]=f.NoPreviousAmount;
            else{applied["side"]=f.Side;applied["includeUnassigned"]=f.IncludeUnassigned;applied["mergeProfitLoss"]=f.MergeProfitLoss;applied["hideIncomeExpense"]=f.HideIncomeExpense;if(f.ReportKind==2)applied["exchangePrice"]=exchangePrice;}
        }
        if(d.Key.StartsWith("station-",StringComparison.Ordinal)){applied["materialId"]=f.MaterialId;applied["storageAccountId"]=f.StorageAccountId;applied["supplierAccountId"]=f.SupplierAccountId;applied["pumpId"]=f.PumpId;applied["workerId"]=f.WorkerId;applied["timeId"]=f.TimeId;applied["groupTotals"]=f.GroupTotals;}
        string? template = d.Key switch
        {
            "trial-balance" => "trial-balance.rdlc",
            "amanat" => $"amanat-{f.ReportKind}.rdlc",
            "tanks" => f.ReportKind switch { 0 => "tank-summary.rdlc", 1 => "tank-totals.rdlc", _ => "tank-details.rdlc" },
            "monthly-balances" => null,
            "currency-differences" => f.ShowBalanceDetails ? "currency-differences-detail.rdlc" : "currency-differences-compact.rdlc",
            _ => "backend-table.rdlc"
        };
        return new(table, variant.Title + " " + (d.Key == "monthly-balances" ? (f.Year??f.Date.Year).ToString(CultureInfo.InvariantCulture) : Caption(p)), summary, applied, template, f.ReportKind);
    }

    private static void Validate(BackendReportDefinition d, BackendReportFilter f, bool print)
    {
        if(!d.Filters.Contains("dateMode")&&f.DateMode!="through")throw new ApiException(4001,"هذا التقرير لا يدعم تغيير نوع الفترة.","dateMode");
        if(!d.Filters.Contains("from")&&f.From.HasValue||!d.Filters.Contains("to")&&f.To.HasValue)throw new ApiException(4001,"هذا التقرير لا يدعم فترة مخصصة.","from");
        if (f.Page <1 || f.PageSize is <1 or >500 || (long)(f.Page-1)*f.PageSize>int.MaxValue)
            throw new ApiException(4001, "رقم الصفحة أو حجمها غير صحيح؛ الحد الأقصى 500 سجل.", "pageSize");
        if (!d.Variants.Any(v=>v.Value==f.ReportKind)) throw new ApiException(4001, "نوع التقرير غير صحيح.", "reportKind");
        if (f.Level is <0 or >5) throw new ApiException(4001, "المستوى غير صحيح.", "level");
        if(d.Key=="profit-loss"&&f.Level>4)throw new ApiException(4001,"الحد الأقصى لقائمة الأرباح والخسائر أربعة مستويات.","level");
        if(d.Key=="operation-history"&&f.ReportKind==1&&f.HistoryId is not >0)throw new ApiException(4001,"اختر رقم العملية لعرض تفاصيلها.","historyId");
        if (f.Year is <1753 or >9999) throw new ApiException(4001, "السنة غير صحيحة.", "year");
        if (new[]{f.AccountId,f.MaterialId,f.TankId,f.PumpId,f.WorkerId,f.TimeId,f.StorageAccountId,f.SupplierAccountId,f.CurrencyId,f.AccountGroupId,f.PermissionGroupId}.Any(v=>v<0)) throw new ApiException(4001, "اختر المعرّف من القائمة.");
        if(f.DocumentType?.Length>100)throw new ApiException(4001,"نوع المستند أطول من الحد المسموح.","documentType");
        if(f.OperationType?.Length>100||f.HistoryId<0||f.UserId<0)throw new ApiException(4001,"مرشحات سجل العمليات غير صحيحة.");
        if(f.Side is not ("all" or "debit" or "credit"))throw new ApiException(4001,"حالة الرصيد غير صحيحة.","side");
        if(f.RowIndexes is {Count:>10000}||f.RowIndexes?.Any(i=>i<0)==true)throw new ApiException(4001,"تحديد صفوف الطباعة غير صحيح.","rowIndexes");
        if(!print&&f.RowIndexes is not null)throw new ApiException(4001,"تحديد الصفوف متاح لطلب الطباعة.","rowIndexes");
        if (f.AccountIds is {Count:>10000} || f.AccountIds?.Any(x=>x<=0)==true) throw new ApiException(4001, "تحديد الحسابات غير صحيح.", "accountIds");
        foreach (var (name, used) in new[] { ("accountId", f.AccountId is >0), ("accountIds", f.AccountIds is {Count:>0}),
            ("materialId", f.MaterialId is >0), ("tankId", f.TankId is >0), ("pumpId", f.PumpId is >0),("hideZero",!f.HideZero),
            ("year", f.Year.HasValue), ("level", f.Level!=0), ("workerId",f.WorkerId is >0), ("timeId",f.TimeId is >0),
            ("storageAccountId",f.StorageAccountId is >0),("supplierAccountId",f.SupplierAccountId is >0),("groupTotals",f.GroupTotals),
            ("currencyId",f.CurrencyId is >0),("accountGroupId",f.AccountGroupId is >0),("permissionGroupId",f.PermissionGroupId is >0),("documentType",!string.IsNullOrWhiteSpace(f.DocumentType)),
            ("groupByAccount",f.GroupByAccount),("groupByDocument",f.GroupByDocument),("groupByDate",f.GroupByDate),
            ("noPreviousAmount",f.NoPreviousAmount),("includeUnassigned",!f.IncludeUnassigned),("mergeProfitLoss",f.MergeProfitLoss),("hideIncomeExpense",f.HideIncomeExpense),("side",f.Side!="all"),
            ("userId",f.UserId is >0),("historyId",f.HistoryId is >0),("operationType",!string.IsNullOrWhiteSpace(f.OperationType)) })
            if (used && !d.Filters.Contains(name) && !(d.Key=="trial-balance" && name=="accountId"))
                throw new ApiException(4001, "هذا المرشح غير متاح لهذا التقرير.", name);
        if (d.Key=="amanat" && f.ReportKind!=3 && f.PumpId is >0) throw new ApiException(4001, "مرشح المضخة متاح لتفاصيل المنصرف.", "pumpId");
    }

    private static void Bind(SqlCommand cmd, BackendReportFilter f, ResolvedPeriod p, int selected)
    {
        cmd.Parameters.Add("@fromDate", SqlDbType.DateTime2).Value=p.Through?DBNull.Value:p.StartDate;
        cmd.Parameters.Add("@endDate", SqlDbType.DateTime2).Value=p.EndExclusive!.Value;
        cmd.Parameters.Add("@year", SqlDbType.Int).Value=f.Year??f.Date.Year;
        cmd.Parameters.Add("@level", SqlDbType.Int).Value=f.Level;
        cmd.Parameters.Add("@hideZero", SqlDbType.Bit).Value=f.HideZero;
        cmd.Parameters.Add("@selectedCount", SqlDbType.Int).Value=selected;
        cmd.Parameters.Add("@accountId", SqlDbType.BigInt).Value=f.AccountId??0;
        cmd.Parameters.Add("@materialId", SqlDbType.BigInt).Value=f.MaterialId??0;
        cmd.Parameters.Add("@tankId", SqlDbType.BigInt).Value=f.TankId??0;
        cmd.Parameters.Add("@pumpId", SqlDbType.BigInt).Value=f.PumpId??0;
        cmd.Parameters.Add("@workerId",SqlDbType.BigInt).Value=f.WorkerId??0;
        cmd.Parameters.Add("@timeId",SqlDbType.BigInt).Value=f.TimeId??0;
        cmd.Parameters.Add("@storageId",SqlDbType.BigInt).Value=f.StorageAccountId??0;
        cmd.Parameters.Add("@supplierId",SqlDbType.BigInt).Value=f.SupplierAccountId??0;
        cmd.Parameters.Add("@currencyId",SqlDbType.BigInt).Value=f.CurrencyId??0;
        cmd.Parameters.Add("@permissionGroupId",SqlDbType.BigInt).Value=f.PermissionGroupId??0;
        cmd.Parameters.Add("@selectionActive",SqlDbType.Bit).Value=f.AccountGroupId is >0||selected>0;
        cmd.Parameters.Add("@noPreviousAmount",SqlDbType.Bit).Value=f.NoPreviousAmount;
        cmd.Parameters.Add("@includeUnassigned",SqlDbType.Bit).Value=f.IncludeUnassigned;
        cmd.Parameters.Add("@mergeProfitLoss",SqlDbType.Bit).Value=f.MergeProfitLoss;
        cmd.Parameters.Add("@hideIncomeExpense",SqlDbType.Bit).Value=f.HideIncomeExpense;
        cmd.Parameters.Add("@reportKind",SqlDbType.Int).Value=f.ReportKind;
        cmd.Parameters.Add("@side",SqlDbType.VarChar,6).Value=f.Side;
        cmd.Parameters.Add("@userId",SqlDbType.BigInt).Value=f.UserId??0;
        cmd.Parameters.Add("@ignoreHistoryDate",SqlDbType.Bit).Value=f.IgnoreHistoryDate;
        cmd.Parameters.Add("@historyId",SqlDbType.BigInt).Value=f.HistoryId??0;
        cmd.Parameters.Add("@operationType",SqlDbType.NVarChar,100).Value=string.IsNullOrWhiteSpace(f.OperationType)?DBNull.Value:f.OperationType;
        cmd.Parameters.Add("@documentExact",SqlDbType.NVarChar,100).Value=string.IsNullOrWhiteSpace(f.DocumentType)?DBNull.Value:f.DocumentType;
        cmd.Parameters.Add("@asOfDate",SqlDbType.DateTime2).Value=f.Date.ToDateTime(TimeOnly.MinValue);
        cmd.Parameters.Add("@documentType",SqlDbType.NVarChar,204).Value=string.IsNullOrWhiteSpace(f.DocumentType)?DBNull.Value:"%"+f.DocumentType.Replace("[","[[]").Replace("%","[%]").Replace("_","[_]")+"%";
    }

    internal static async Task FillIdsAsync(SqlConnection c, string table, IEnumerable<long> ids, CancellationToken ct,SqlTransaction? transaction=null)
    {
        if (table is not ("#BackendReportExcludedAccounts" or "#BackendReportSelectedAccounts")) throw new InvalidOperationException();
        await using (var create=new SqlCommand($"CREATE TABLE {table}(ID bigint NOT NULL PRIMARY KEY)",c,transaction)) await create.ExecuteNonQueryAsync(ct);
        foreach (var batch in ids.Distinct().Chunk(500))
        {
            await using var insert=new SqlCommand("",c,transaction);
            string[] values=batch.Select((id,i)=>{string name="@id"+i;insert.Parameters.Add(name,SqlDbType.BigInt).Value=id;return "SELECT "+name;}).ToArray();
            insert.CommandText=$"INSERT INTO {table}(ID) "+string.Join(" UNION ALL ",values);
            await insert.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task<long> PrepareReportBranchAsync(SqlConnection connection, UserContext actor, long? requested, CancellationToken ct)
    {
        // Desktop branch membership is based on tblUsers.UserGroupID.
        await using var command = new SqlCommand("SELECT g.ID,g.UserGroupName FROM dbo.tblUsers u JOIN dbo.tblUserGroup g ON g.ID=u.UserGroupID WHERE u.ID=@id",connection);
        command.Parameters.Add("@id",SqlDbType.BigInt).Value=actor.UserId;
        using var userBranch=await ReadAsync(command,ct);
        if(userBranch.Rows.Count!=1) throw new ApiException(4031,"تعذر تحديد فرع المستخدم.",null,403);
        long current=Convert.ToInt64(userBranch.Rows[0][0]);
        bool canChoose=Text(userBranch.Rows[0][1]).Contains("مدراء النظام",StringComparison.Ordinal);
        if(!canChoose && requested is >0 && requested!=current)
            throw new ApiException(4031,"ليس لديك صلاحية عرض الفرع المحدد.","permissionGroupId",403);
        await FillBranchDirectIdsAsync(connection,ct);
        await using var membership=new SqlCommand(BranchReportsBackendSql.Membership,connection){CommandTimeout=90};
        await membership.ExecuteNonQueryAsync(ct);
        return requested is >0 ? requested.Value : canChoose ? 0 : current;
    }

    internal static async Task FillBranchDirectIdsAsync(SqlConnection c,CancellationToken ct,SqlTransaction? transaction=null)
    {
        // Parsing stored legacy account CSV in .NET also supports SQL compatibility levels below 110.
        await using(var create=new SqlCommand("CREATE TABLE #BackendBranchDirectIds(ID bigint NOT NULL,BranchId bigint NOT NULL,PRIMARY KEY(ID,BranchId));",c,transaction))await create.ExecuteNonQueryAsync(ct);
        await using var cmd=new SqlCommand("SELECT g.usergroupID AS BranchId,a.AccountsList FROM (SELECT usergroupID,MIN(accountgroupID) AS accountgroupID FROM dbo.tbl_users_accounts GROUP BY usergroupID) g JOIN dbo.tblAccountsGroups a ON a.ID=g.accountgroupID UNION ALL SELECT groupID,CONVERT(varchar(30),accountID) FROM dbo.tbl_Accounts_permessions",c,transaction){CommandTimeout=90};
        using var lists=await ReadAsync(cmd,ct);using var data=new DataTable();data.Columns.Add("ID",typeof(long));data.Columns.Add("BranchId",typeof(long));HashSet<(long,long)> seen=[];
        foreach(DataRow list in lists.Rows)
        {
            if(!long.TryParse(Text(list[0]),out var group)||group<=0)continue;
            foreach(string token in Text(list[1]).Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
                if(long.TryParse(token,out var id)&&id>0&&seen.Add((id,group)))data.Rows.Add(id,group);
        }
        using var copy=new SqlBulkCopy(c,SqlBulkCopyOptions.Default,transaction){DestinationTableName="#BackendBranchDirectIds",BulkCopyTimeout=90};copy.ColumnMappings.Add("ID","ID");copy.ColumnMappings.Add("BranchId","BranchId");await copy.WriteToServerAsync(data,ct);
    }

    private static async Task<DataTable> ReadAsync(SqlCommand cmd, CancellationToken ct)
    {
        using var reader=await cmd.ExecuteReaderAsync(ct);
        var table=new DataTable();
        for(int i=0;i<reader.FieldCount;i++)table.Columns.Add(reader.GetName(i),reader.GetFieldType(i));
        while(await reader.ReadAsync(ct))
        {
            if(table.Rows.Count>=MaximumRows){table.Dispose();throw new ApiException(4001,"التقرير كبير؛ اختر فترة أقصر أو مرشحاً محدداً.");}
            var values=new object[reader.FieldCount];reader.GetValues(values);table.Rows.Add(values);
        }
        return table;
    }
    internal static string Text(object? value)=>Convert.ToString(value,CultureInfo.InvariantCulture)??"";
    internal static decimal Amount(object? value)=>decimal.TryParse(Text(value),NumberStyles.Number,CultureInfo.InvariantCulture,out var v)?v:0;
    internal static string Caption(ResolvedPeriod p)=>p.Through?"حتى يوم "+p.End.ToString("dd/MM/yyyy"):"من "+p.Start.ToString("dd/MM/yyyy")+" إلى "+p.End.ToString("dd/MM/yyyy");
    private static void AppendBranchTotals(DataTable table,DataTable totals,BackendReportFilter f)
    {
        decimal Sum(string name)=>totals.Rows.Cast<DataRow>().Sum(r=>Amount(r[name]));
        var total=table.NewRow();var closing=table.NewRow();
        total["اسم الفرع"]="الإجمالي";
        decimal mcDebit=Sum("المقابل مدين"),mcCredit=Sum("المقابل دائن");
        total["المقابل مدين"]=mcDebit;total["المقابل دائن"]=mcCredit;
        closing["المقابل مدين"]=Math.Max(mcDebit-mcCredit,0);closing["المقابل دائن"]=Math.Max(mcCredit-mcDebit,0);
        closing["اسم الفرع"]=mcCredit>mcDebit?"الرصيد لكم":mcCredit<mcDebit?"الرصيد عليكم":"الرصيد";
        if(table.Columns.Contains("مدين")&&f.CurrencyId is >0)
        {
            decimal debit=Sum("مدين"),credit=Sum("دائن");total["مدين"]=debit;total["دائن"]=credit;
            closing["مدين"]=Math.Max(debit-credit,0);closing["دائن"]=Math.Max(credit-debit,0);
            if(totals.Rows.Count>0){total["العملة"]=totals.Rows[0]["العملة"];closing["العملة"]=total["العملة"];}
        }
        table.Rows.Add(total);table.Rows.Add(closing);
    }
    private static string CurrencyTradesSql(BackendReportFilter f,bool totals)
    {
        string view=f.ReportKind<2?"dbo.vewbuys":"dbo.vewsells";
        bool detail=f.ReportKind%2==0&&!totals;
        string amount=detail?"amount":"SUM(amount)",mc=detail?"mcamount":"SUM(mcamount)";
        string account=totals?"N'الأجمــــالي'":"accountname";
        string sql=$"SELECT {account} AS [حساب المبلغ],CONVERT(varchar(64), CAST(ABS({amount}) AS decimal(38,18))) AS [المبلغ],currency AS [العملة],CONVERT(varchar(64), CAST(ABS({mc}) AS decimal(38,18))) AS [القيمة],mccurrency AS [ع.القيمة],"+(detail?"price":$"ROUND({mc}/NULLIF({amount},0),3)")+" AS [السعر]";
        if(f.ReportKind%2==0)sql+=detail?",CONVERT(varchar(100),thed,103) AS [التاريخ],notes AS [ملاحظــات]":",CAST(NULL AS varchar(100)) AS [التاريخ],N'' AS [ملاحظــات]";
        sql+=$" FROM {view} WHERE (@accountId=0 OR AccountID=@accountId) AND (@currencyId=0 OR currencyID=@currencyId) AND (@selectionActive=0 OR EXISTS(SELECT 1 FROM #BackendReportSelectedAccounts x WHERE x.ID=AccountID)) AND (@fromDate IS NULL OR thed>=@fromDate) AND thed<@endDate AND NOT EXISTS(SELECT 1 FROM #BackendReportExcludedAccounts x WHERE x.ID=AccountID)";
        if(!detail)sql+=" GROUP BY currency,mccurrency"+(totals?"":",accountname");
        else sql+=" ORDER BY thed,accountname,currency";
        return sql;
    }
    internal static bool ProjectedDecimal(string text, out decimal amount)
    {
        amount = 0;
        return text.Length >= 20 && text[^19] == '.' && decimal.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out amount);
    }

    private static string TypeName(Type t)=>t==typeof(DateTime)?"dateTime":t==typeof(decimal)||t==typeof(double)||t==typeof(float)?"decimal":t==typeof(long)||t==typeof(int)||t==typeof(short)||t==typeof(byte)?"integer":t==typeof(bool)?"boolean":"string";
    private static bool TrialBalanced(DataRow row) => Amount(row["openingDebit"]) == Amount(row["openingCredit"])
        && Amount(row["debit"]) == Amount(row["credit"]) && Amount(row["closingDebit"]) == Amount(row["closingCredit"]);

    internal static (string Kind,string Tone) ReportRowStyle(string key, DataRow row, int index, int variant)
    {
        string Cell(string name) => row.Table.Columns.Contains(name) ? Text(row[name]) : "";
        bool Total(string name) => Cell(name).Contains("اجمالي",StringComparison.Ordinal);
        int last = row.Table.Rows.Count - 1;
        string level = Cell(" المستوى");
        switch (key)
        {
            case "station-sales" when Total("المادة") && !Cell("المضخة").Contains("اجمالي الكل"): return ("total","lavender");
            case "station-purchases" when Cell("المادة")=="الاجمالي": return ("total","menu-bold");
            case "station-purchases" or "station-stock" when Total("المادة"): return ("total","lavender-bold");
            case "station-daily" when Total("نوع الحركة"): return ("total","lavender");
            case "station-costs" when row.Table.Columns.Contains("اسم الحساب") && Text(row[0]).Contains("اجمالي"): return ("total","lavender");
            case "amanat" when Total("حساب الامانات"): return ("total","lavender");
            case "monthly-balances": return ("data",index%2==0 ? "aqua" : "plain");
            case "trial-balance" when Cell("level")=="0": return ("total",TrialBalanced(row)?"balanced":"unbalanced");
            case "trial-balance": return ("account",Cell("level") switch { "1" => "root", "2" => "main", _ => "plain" });
            case "financial-position" when level=="12": return ("total","black");
            case "financial-position" when level=="15": return ("closing","sky");
            case "profit-loss" when level is "12" or "13": return ("total","menu-bold");
            case "profit-loss" when level=="15": return ("closing","sand");
            case "financial-position" or "profit-loss" when level is "1" or "2" or "11" or "22" or "3" or "66" or "5" or "55": return ("account","bold");
            case "general-ledger" when Cell("accountID").Contains('-'): return ("opening","sand");
            case "general-ledger" when Cell("accountID").Contains('+'): return ("closing","green");
            case "cash-movement" when row.Table.ExtendedProperties["firstClosing"] is int c && index>=c: return ("closing","sky");
            case "cash-movement" when row.Table.ExtendedProperties["firstTotal"] is int t && index>=t: return ("total","black");
            case "currency-trades" when index==last: return ("total","sky");
            case "branch-accounts" when variant!=3 && index==last: return ("closing","sky");
            case "branch-accounts" when variant!=3 && index==last-1: return ("total","black");
            case "currency-differences" when Cell("rowType")=="total": return ("total","black");
            case "currency-differences" when Cell("rowType")=="closing": return ("closing","sky");
        }
        string kind=Cell("rowType");
        return (kind.Length>0 ? kind : "data",key=="tanks" && index%2==1 ? "pale" : "plain");
    }
}

internal sealed record LoadedBackendReport(DataTable Data, string Title,
    IReadOnlyDictionary<string, object?> Summary, IReadOnlyDictionary<string, object?> AppliedFilters,
    string? Template, int ReportKind);
