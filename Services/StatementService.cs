using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using PetroX.Api.Features.Reports;
using PetroX.Api.Infrastructure;

namespace PetroX.Api.Services;

/// <summary>All-account aggregates and the current desktop one-account statement query, with typed parameters.</summary>
public sealed class StatementService(Db db, IWebHostEnvironment environment)
{
    private const int MaximumPrintRows = 100000;
    private string? statementSql;
    private static readonly Dictionary<string, string> ColumnKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["مدين"]="debit",["دائن"]="credit",["العملة"]="currency",["الحساب"]="accountName",
        ["المقابل مدين"]="mcDebit",["المقابل دائن"]="mcCredit",["الرصيد"]="balance",["حالته"]="balanceStatus",
        ["العملية"]="documentType",["رقمها"]="documentNumber",["التاريخ"]="date",["البيان"]="notes",
        ["Currency"]="sourceCurrency",["Conf"]="conformity",["EntryID"]="entryId"
    };
    private static readonly HashSet<string> HiddenColumns = new(StringComparer.OrdinalIgnoreCase) { "Currency", "Conf", "EntryID", "CurrencyID" };

    public async Task<ReportOptions> OptionsAsync(UserContext actor, CancellationToken ct = default)
    {
        actor.Demand("frmAccountsReports");
        await using var c = await db.OpenAsync(ct);
        bool branchSupport = await HasAccountBranchAsync(c, ct);
        List<object> branches = [new { id = 0L, name = "كافة الفروع" }];
        if (branchSupport)
        {
            await using var cmd = new SqlCommand("SELECT id,branchName FROM dbo.tblBranches2 ORDER BY id", c);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) branches.Add(new { id = Convert.ToInt64(reader[0]), name = Convert.ToString(reader[1]) ?? "" });
        }
        List<string> documents = [];
        await using (var cmd = new SqlCommand("SELECT DISTINCT docType FROM dbo.tblEntries WHERE Debited=1 AND docType IS NOT NULL ORDER BY docType", c))
        await using (var r = await cmd.ExecuteReaderAsync(ct)) while (await r.ReadAsync(ct)) documents.Add(Convert.ToString(r[0]) ?? "");
        return new(
            [new { value="through",name="حتى يوم" },new { value="day",name="خلال يوم" },new { value="range",name="خلال الفترة" },new { value="month",name="خلال شهر" },new { value="year",name="خلال سنة" }],
            [new { value="balances",name="كشف كافة الحسابات" },new { value="totals",name="كشف اجمالي كافة الحسابات" },new { value="converted",name="كشف كافة الحسابات محول إلى عملة واحدة" }],
            [new { value="total",name="اجمالي كافة العملات" },new { value="all",name="تفصيلي كافة العملات" },new { value="single",name="عملة محددة" }],
            [new { value="all",name="الدائنون والمدينون" },new { value="credit",name="الدائنون فقط" },new { value="debit",name="المدينون فقط" }], branches, documents, branchSupport);
    }

    public async Task<ReportResult> AllAsync(AllAccountsFilter filter, UserContext actor, CancellationToken ct = default, bool forPrint = false, bool selectedPrint = false)
    {
        using var snapshotHash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        actor.Demand("frmAccountsReports",forPrint ? selectedPrint ? "btnPrintOne1" : "btnPrintAll1" : "btnRefersh");
        CheckPage(filter.Page, filter.PageSize, forPrint);
        var period = ResolvedPeriod.From(filter);
        string type = filter.ReportType?.Trim().ToLowerInvariant() ?? "";
        if (type is not ("balances" or "totals" or "converted")) throw new ApiException(4001,"نوع كشف الحسابات غير صحيح.","reportType");
        int side = Side(filter.Side);
        if (type == "converted" && filter.CurrencyId is not > 0) throw new ApiException(4001,"اختر العملة التي يحول إليها الكشف.","currencyId");
        if (filter.CurrencyId < 0 || filter.BranchId < 0) throw new ApiException(4001,"معرّف العملة أو الفرع غير صحيح.");
        await using var c = await db.OpenAsync(ct);
        string selectedCurrency = ""; decimal exchangeRate = 1;
        if (filter.CurrencyId is > 0)
        {
            await using var currency = new SqlCommand("SELECT CurrencyName,ExchangePrice FROM dbo.tblCurrencies WHERE ID=@id", c);
            currency.Parameters.Add("@id", SqlDbType.BigInt).Value=filter.CurrencyId.Value;
            await using var r = await currency.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new ApiException(4004,"العملة المطلوبة غير موجودة.","currencyId",404);
            selectedCurrency=Convert.ToString(r[0]) ?? "";
            exchangeRate=r.IsDBNull(1)?0:Convert.ToDecimal(r[1],CultureInfo.InvariantCulture);
            if (type=="converted" && exchangeRate<=0) throw new ApiException(4001,"سعر صرف العملة يجب أن يكون أكبر من صفر.","currencyId");
        }
        string branchSql="";
        if(filter.BranchId is >0)
        {
            if(!await HasAccountBranchAsync(c,ct)) throw new ApiException(4001,"قاعدة البيانات الحالية لا تتضمن ربط الحسابات بالفروع؛ اختر كافة الفروع.","branchId");
            branchSql=" AND a.BranchID=@branch";
        }
        var forbidden=await LookupService.LoadForbiddenAccountIdsAsync(c,null,actor,"report",ct);
        await CreateExclusions(c,forbidden,ct);
        string selectedSql = "";
        if (filter.AccountIds != null)
        {
            var selected = filter.AccountIds.ToHashSet();
            if (selected.Count > 10000 || selected.Any(id => id <= 0)) throw new ApiException(4001,"تحديد الحسابات غير صحيح.","accountIds");
            var eligible = new HashSet<long>();
            await using (var eligibleCommand = new SqlCommand("SELECT a.ID FROM dbo.tblAccounts a WHERE a.AccountType=N'فرعي' AND EXISTS(SELECT 1 FROM dbo.tblAccounts p WHERE p.AccountNumber=a.FatherNumber)", c))
            await using (var reader = await eligibleCommand.ExecuteReaderAsync(ct))
                while (await reader.ReadAsync(ct)) eligible.Add(Convert.ToInt64(reader[0]));
            if (selected.Any(id => forbidden.Contains(id))) throw new ApiException(4031,"لا تتوفر صلاحية عرض أحد الحسابات المحددة.","accountIds",403);
            if (selected.Any(id => !eligible.Contains(id))) throw new ApiException(4001,"اختر الحسابات الفرعية من دليل الحسابات.","accountIds");
            await using (var create = new SqlCommand("CREATE TABLE #ApiSelectedAccounts(ID bigint NOT NULL PRIMARY KEY)", c)) await create.ExecuteNonQueryAsync(ct);
            foreach (var batch in selected.Chunk(500))
            {
                await using var insert = new SqlCommand("", c);
                var values = new List<string>(); int index = 0;
                foreach (var id in batch) { var name = "@id" + index++; values.Add("SELECT " + name); insert.Parameters.Add(name, SqlDbType.BigInt).Value = id; }
                insert.CommandText = "INSERT INTO #ApiSelectedAccounts(ID) " + string.Join(" UNION ALL ", values);
                await insert.ExecuteNonQueryAsync(ct);
            }
            selectedSql = " AND EXISTS(SELECT 1 FROM #ApiSelectedAccounts s WHERE s.ID=v.AccountID)";
        }
        bool converted=type=="converted", totals=type=="totals";
        string amount=converted?"v.exchangeAmount/@rate":"v.amount";
        string account=totals?"N''":filter.ShowRevenueExpenseDetails?"v.accountName":"CASE WHEN LEFT(v.AccountNumber,1)='3' THEN N'المصروفات' WHEN LEFT(v.AccountNumber,1)='4' THEN N'الايرادات' ELSE v.accountName END";
        string currencyName=converted?"@currencyName":"v.currency";
        string group=converted?account:totals?"v.currencyID,v.currency":$"v.currencyID,v.currency,{account}";
        if(!totals&&!filter.ShowRevenueExpenseDetails)group+=",CASE WHEN LEFT(v.AccountNumber,1)='3' THEN 3 WHEN LEFT(v.AccountNumber,1)='4' THEN 4 ELSE 0 END";
        string sql=$"""
            SELECT SUM(CONVERT(decimal(28,8),{amount})) AS SignedAmount,
                SUM(CONVERT(decimal(28,8),v.mcAmount)) AS SignedMcAmount,
                {currencyName} AS CurrencyName,{account} AS AccountName,
                CASE WHEN SUM(CONVERT(decimal(28,8),{amount}))<0 THEN CONVERT(varchar(64), CAST(ABS(SUM(CONVERT(decimal(28,8),{amount}))) AS decimal(38,18))) ELSE '' END AS Debit,
                CASE WHEN SUM(CONVERT(decimal(28,8),{amount}))>0 THEN CONVERT(varchar(64), CAST(ABS(SUM(CONVERT(decimal(28,8),{amount}))) AS decimal(38,18))) ELSE '' END AS Credit,
                CASE WHEN SUM(CONVERT(decimal(28,8),v.mcAmount))<0 THEN CONVERT(varchar(64), CAST(ABS(SUM(CONVERT(decimal(28,8),v.mcAmount))) AS decimal(38,18))) ELSE '' END AS McDebit,
                CASE WHEN SUM(CONVERT(decimal(28,8),v.mcAmount))>0 THEN CONVERT(varchar(64), CAST(ABS(SUM(CONVERT(decimal(28,8),v.mcAmount))) AS decimal(38,18))) ELSE '' END AS McCredit
            FROM dbo.vewMain2 v INNER JOIN dbo.tblAccounts a ON a.ID=v.AccountID
            WHERE v.currencyID<>0 AND a.AccountType=N'فرعي'
                AND NOT EXISTS(SELECT 1 FROM #ApiExcludedAccounts x WHERE x.ID=v.AccountID)
                AND (@currency IS NULL OR v.currencyID=@currency)
                AND (@hideRevenue=0 OR (v.AccountNumber NOT LIKE '3%' AND v.AccountNumber NOT LIKE '4%'))
            """+branchSql+selectedSql+period.Sql("v.theDate")+$" GROUP BY {group} HAVING (@side=0 OR (@side=1 AND SUM(CONVERT(decimal(28,8),v.mcAmount))<0) OR (@side=2 AND SUM(CONVERT(decimal(28,8),v.mcAmount))>0)) AND (@hideZero=0 OR (SUM(CONVERT(decimal(28,8),{amount}))<>0 AND SUM(CONVERT(decimal(28,8),v.mcAmount))<>0)) ORDER BY CurrencyName,AccountName";
        await using var cmd=new SqlCommand(sql,c){CommandTimeout=90};
        period.Bind(cmd);
        cmd.Parameters.Add("@currency",SqlDbType.BigInt).Value=!converted&&filter.CurrencyId is >0?filter.CurrencyId.Value:DBNull.Value;
        cmd.Parameters.Add("@currencyName",SqlDbType.NVarChar,150).Value=selectedCurrency;
        var rate=cmd.Parameters.Add("@rate",SqlDbType.Decimal);rate.Precision=28;rate.Scale=8;rate.Value=exchangeRate;
        cmd.Parameters.Add("@branch",SqlDbType.BigInt).Value=filter.BranchId??0;
        cmd.Parameters.Add("@side",SqlDbType.Int).Value=side;
        cmd.Parameters.Add("@hideRevenue",SqlDbType.Bit).Value=filter.HideRevenueExpenses;
        cmd.Parameters.Add("@hideZero",SqlDbType.Bit).Value=filter.HideZero;
        var columns=new List<ReportColumn>{new("debit","مدين"),new("credit","دائن"),new("currency","العملة")};
        if(!totals)columns.Add(new("accountName","الحساب"));
        if(!converted){columns.Add(new("mcDebit","المقابل مدين"));columns.Add(new("mcCredit","المقابل دائن"));}
        List<Dictionary<string,object?>> rows=[];
        var currencyTotals=new Dictionary<string,(decimal d,decimal c,decimal md,decimal mc)>();
        int totalRows=0;
        await using(var r=await cmd.ExecuteReaderAsync(ct))
        while(await r.ReadAsync(ct))
        {
            var row=new Dictionary<string,object?>{["debit"]=Text(r[4]),["credit"]=Text(r[5]),["currency"]=Text(r[2]),["accountName"]=Text(r[3]),["mcDebit"]=Text(r[6]),["mcCredit"]=Text(r[7]),["rowKind"]="balance"};
            string cur=Text(r[2]);var previous=currencyTotals.GetValueOrDefault(cur);
            currencyTotals[cur]=(previous.d+Parse(row["debit"]),previous.c+Parse(row["credit"]),previous.md+Parse(row["mcDebit"]),previous.mc+Parse(row["mcCredit"]));
            AddPage(rows,row,totalRows++,filter.Page,filter.PageSize,forPrint,snapshotHash);
        }
        // Totals are grouped by currency; the desktop's printable total includes displayed account balances.
        var totalsList=currencyTotals.Select(p=>new ReportCurrencyTotal(converted?filter.CurrencyId:null,p.Key,p.Value.d,p.Value.c,p.Value.md,p.Value.mc,p.Value.c-p.Value.d)).ToList();
        if(totalRows>0)
        {
            if(filter.CurrencyId is >0)
            {
                decimal d=totalsList.Sum(t=>t.Debit),cr=totalsList.Sum(t=>t.Credit),md=totalsList.Sum(t=>t.McDebit),mc=totalsList.Sum(t=>t.McCredit);
                var total=new Dictionary<string,object?>{["debit"]=Format(d),["credit"]=Format(cr),["currency"]=selectedCurrency,["accountName"]="الاجمالي",["mcDebit"]=Format(md),["mcCredit"]=Format(mc),["rowKind"]="total"};
                AddPage(rows,total,totalRows++,filter.Page,filter.PageSize,forPrint,snapshotHash);
                var balance=new Dictionary<string,object?>{["debit"]=cr-d<0?Format(cr-d):"0",["credit"]=cr-d>0?Format(cr-d):"0",["currency"]=selectedCurrency,["accountName"]="",["mcDebit"]=mc-md<0?Format(mc-md):"0",["mcCredit"]=mc-md>0?Format(mc-md):"0",["rowKind"]="closing"};
                AddPage(rows,balance,totalRows++,filter.Page,filter.PageSize,forPrint,snapshotHash);
            }
            else if(!converted)
            {
                decimal md=totalsList.Sum(t=>t.McDebit),mc=totalsList.Sum(t=>t.McCredit);
                var total=new Dictionary<string,object?>{["debit"]="",["credit"]="",["currency"]="",["accountName"]="الاجمالي",["mcDebit"]=Format(md),["mcCredit"]=Format(mc),["rowKind"]="total"};
                AddPage(rows,total,totalRows++,filter.Page,filter.PageSize,forPrint,snapshotHash);
                var balance=new Dictionary<string,object?>{["debit"]="",["credit"]="",["currency"]="",["accountName"]="",["mcDebit"]=mc-md<0?Format(mc-md):"0",["mcCredit"]=mc-md>0?Format(mc-md):"0",["rowKind"]="closing"};
                AddPage(rows,balance,totalRows++,filter.Page,filter.PageSize,forPrint,snapshotHash);
            }
        }
        return new("تقرير كافة الحسابات "+Caption(filter,period)+" "+(filter.CurrencyId is >0?selectedCurrency:"<كافة العملات>"),columns,rows,forPrint?1:filter.Page,forPrint?totalRows:filter.PageSize,totalRows,totalsList,converted?"rptAllAccountsByOneCurrency.rdlc":"rptAllAccounts.rdlc",Convert.ToHexString(snapshotHash.GetHashAndReset()));
    }

    public async Task<ReportResult> SingleAsync(AccountFilter filter,UserContext actor,CancellationToken ct=default,bool forPrint=false,bool selectedPrint=false)
    {
        using var snapshotHash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        actor.Demand("frmAccountsReports",forPrint ? selectedPrint ? "btnPrintOne2" : "btnPrintAll2" : "btnRefresh2");CheckPage(filter.Page,filter.PageSize,forPrint);
        if(filter.AccountId<=0)throw new ApiException(4001,"اختر الحساب المطلوب.","accountId");
        string currencyMode=filter.CurrencyMode?.Trim().ToLowerInvariant() ?? "";
        if(currencyMode is not("total" or "all" or "single"))throw new ApiException(4001,"نوع عرض العملات غير صحيح.","currencyMode");
        if(currencyMode=="single"&&filter.CurrencyId is not >0)throw new ApiException(4001,"اختر العملة المطلوبة.","currencyId");
        if(filter.DocumentType?.Length>50)throw new ApiException(4001,"نوع المستند أطول من الحد المسموح.","documentType");
        var period=ResolvedPeriod.From(filter);
        if(period.End==DateOnly.MaxValue)throw new ApiException(4001,"الحد الأقصى لكشف حساب تفصيلي هو 9999/12/30.","date");
        await using var c=await db.OpenAsync(ct);
        var forbidden=await LookupService.LoadForbiddenAccountIdsAsync(c,null,actor,"report",ct);
        if(forbidden.Contains(filter.AccountId))throw new ApiException(4031,"لا تتوفر صلاحية عرض هذا الحساب.","accountId",403);
        string accountName;
        await using(var cmd=new SqlCommand("SELECT a.AccountName FROM dbo.tblAccounts a WHERE a.ID=@id AND a.AccountType=N'فرعي' AND EXISTS(SELECT 1 FROM dbo.tblAccounts p WHERE p.AccountNumber=a.FatherNumber)",c))
        {cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=filter.AccountId;accountName=Convert.ToString(await cmd.ExecuteScalarAsync(ct),CultureInfo.InvariantCulture)??"";}
        if(accountName=="")throw new ApiException(4004,"الحساب الفرعي المطلوب غير موجود.","accountId",404);
        string selectedCurrency="";
        if(currencyMode=="single")
        {await using var currency=new SqlCommand("SELECT CurrencyName FROM dbo.tblCurrencies WHERE ID=@id",c);currency.Parameters.Add("@id",SqlDbType.BigInt).Value=filter.CurrencyId!.Value;selectedCurrency=Convert.ToString(await currency.ExecuteScalarAsync(ct))??"";if(selectedCurrency=="")throw new ApiException(4004,"العملة المطلوبة غير موجودة.","currencyId",404);}
        if(currencyMode=="total")return await SingleTotal(c,filter,period,accountName,forPrint,ct);
        statementSql??=await File.ReadAllTextAsync(Path.Combine(environment.ContentRootPath,"Features","Reports","Sql","OneAccountStatement.sql"),ct);
        await using var statement=new SqlCommand(statementSql,c){CommandTimeout=90};
        statement.Parameters.Add("@AccountID",SqlDbType.BigInt).Value=filter.AccountId;
        statement.Parameters.Add("@CurrencyID",SqlDbType.BigInt).Value=currencyMode=="single"?filter.CurrencyId!.Value:DBNull.Value;
        statement.Parameters.Add("@DateFrom",SqlDbType.Date).Value=period.Through?new DateTime(2010,1,1):period.StartDate;
        statement.Parameters.Add("@DateTo",SqlDbType.Date).Value=period.End.ToDateTime(TimeOnly.MinValue);
        statement.Parameters.Add("@WithoutLastBalance",SqlDbType.Bit).Value=filter.WithoutOpeningBalance;
        statement.Parameters.Add("@ShowBalance",SqlDbType.Bit).Value=filter.ShowBalance;
        statement.Parameters.Add("@DocType",SqlDbType.NVarChar,50).Value=string.IsNullOrWhiteSpace(filter.DocumentType)?DBNull.Value:filter.DocumentType;
        statement.Parameters.Add("@ShowInvoiceDetails",SqlDbType.Bit).Value=filter.ShowInvoiceDetails;
        statement.Parameters.Add("@UserID",SqlDbType.BigInt).Value=DBNull.Value;
        statement.Parameters.Add("@FiscalYear",SqlDbType.VarChar,50).Value=DBNull.Value;
        statement.Parameters.Add("@Side",SqlDbType.TinyInt).Value=0;
        statement.Parameters.Add("@IncludeConformingNotes",SqlDbType.Bit).Value=true;
        statement.Parameters.Add("@RoundDigits",SqlDbType.Int).Value=2;
        await using var reader=await statement.ExecuteReaderAsync(ct);
        var columns=Enumerable.Range(0,reader.FieldCount).Select(i=>new ReportColumn(ColumnKeys.GetValueOrDefault(reader.GetName(i),reader.GetName(i)),reader.GetName(i),HiddenColumns.Contains(reader.GetName(i)))).ToList();
        List<Dictionary<string,object?>> rows=[];var totals=new Dictionary<string,ReportCurrencyTotal>();int totalRows=0;
        while(await reader.ReadAsync(ct))
        {
            var row=new Dictionary<string,object?>();for(int i=0;i<reader.FieldCount;i++)row[columns[i].Key]=reader.IsDBNull(i)?"":reader.GetValue(i);
            string balance=Text(row.GetValueOrDefault("balance")),cur=Text(row.GetValueOrDefault("currency")),notes=Text(row.GetValueOrDefault("notes"));
            string kind=balance=="الاجمالي"||cur=="الاجمالي"?"total":balance=="الرصيد"||cur=="الرصيد"?"balance":notes=="رصيد سابق"?"opening":"movement";
            row["rowKind"]=kind;
            if(kind=="total")
            {string source=Text(row.GetValueOrDefault("sourceCurrency"));decimal debit=Parse(row.GetValueOrDefault("debit")),credit=Parse(row.GetValueOrDefault("credit"));totals[source]=new(currencyMode=="single"?filter.CurrencyId:null,source,debit,credit,0,0,credit-debit);}
            AddPage(rows,row,totalRows++,filter.Page,filter.PageSize,forPrint,snapshotHash);
        }
        return new("كشف حساب "+accountName+" "+Caption(filter,period)+" "+(currencyMode=="single"?selectedCurrency:"<تفصيلي كافة العملات>"),columns,rows,forPrint?1:filter.Page,forPrint?totalRows:filter.PageSize,totalRows,totals.Values.ToList(),filter.ShowBalance?"rptOneDetails2.rdlc":"rptOneDetails1.rdlc",Convert.ToHexString(snapshotHash.GetHashAndReset()));
    }

    private static async Task<ReportResult> SingleTotal(SqlConnection c,AccountFilter f,ResolvedPeriod p,string name,bool forPrint,CancellationToken ct)
    {
        using var snapshotHash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        string sql="SELECT CASE WHEN SUM(amount)<0 THEN CONVERT(varchar(64), CAST(ABS(SUM(amount)) AS decimal(38,18))) ELSE '' END AS [مدين],CASE WHEN SUM(amount)>0 THEN CONVERT(varchar(64), CAST(ABS(SUM(amount)) AS decimal(38,18))) ELSE '' END AS [دائن],currency AS [العملة],CASE WHEN SUM(mcAmount)<0 THEN CONVERT(varchar(64), CAST(ABS(SUM(mcAmount)) AS decimal(38,18))) ELSE '' END AS [المقابل مدين],CASE WHEN SUM(mcAmount)>0 THEN CONVERT(varchar(64), CAST(ABS(SUM(mcAmount)) AS decimal(38,18))) ELSE '' END AS [المقابل دائن] FROM dbo.vewMain2 WHERE accountID=@account AND (@doc IS NULL OR docType=@doc)"+p.Sql("theDate")+" GROUP BY currency HAVING SUM(amount)<>0 ORDER BY currency";
        await using var cmd=new SqlCommand(sql,c){CommandTimeout=90};p.Bind(cmd);cmd.Parameters.Add("@account",SqlDbType.BigInt).Value=f.AccountId;cmd.Parameters.Add("@doc",SqlDbType.NVarChar,50).Value=string.IsNullOrWhiteSpace(f.DocumentType)?DBNull.Value:f.DocumentType;
        await using var reader=await cmd.ExecuteReaderAsync(ct);List<Dictionary<string,object?>> rows=[];List<ReportCurrencyTotal> totals=[];int totalRows=0;
        var columns=new List<ReportColumn>{new("debit","مدين"),new("credit","دائن"),new("currency","العملة"),new("mcDebit","المقابل مدين"),new("mcCredit","المقابل دائن")};
        while(await reader.ReadAsync(ct))
        {var row=new Dictionary<string,object?>();for(int i=0;i<5;i++)row[columns[i].Key]=Text(reader[i]);row["rowKind"]="balance";decimal d=Parse(row["debit"]),cr=Parse(row["credit"]);totals.Add(new(null,Text(row["currency"]),d,cr,Parse(row["mcDebit"]),Parse(row["mcCredit"]),cr-d));AddPage(rows,row,totalRows++,f.Page,f.PageSize,forPrint,snapshotHash);}
        if(totalRows>0)
        {
            decimal md=totals.Sum(t=>t.McDebit),mc=totals.Sum(t=>t.McCredit);
            var total=new Dictionary<string,object?>{["debit"]="",["credit"]="",["currency"]="",["mcDebit"]=Format(md),["mcCredit"]=Format(mc),["rowKind"]="total"};
            AddPage(rows,total,totalRows++,f.Page,f.PageSize,forPrint,snapshotHash);
            var balance=new Dictionary<string,object?>{["debit"]="",["credit"]="",["currency"]="",["mcDebit"]=mc-md<0?Format(Math.Abs(mc-md)):"",["mcCredit"]=mc-md>0?Format(mc-md):"",["rowKind"]="closing"};
            AddPage(rows,balance,totalRows++,f.Page,f.PageSize,forPrint,snapshotHash);
        }
        return new("كشف حساب "+name+" "+Caption(f,p)+" <اجمالي كافة العملات>",columns,rows,forPrint?1:f.Page,forPrint?totalRows:f.PageSize,totalRows,totals,"rptOneAccountTotal.rdlc",Convert.ToHexString(snapshotHash.GetHashAndReset()));
    }

    private static void CheckPage(int page,int size,bool forPrint)
    {if(page<1||(!forPrint&&(size<1||size>500)))throw new ApiException(4001,"رقم الصفحة أو حجمها غير صحيح؛ الحد الأقصى 500 سجل.","pageSize");if((long)(page-1)*size>int.MaxValue)throw new ApiException(4001,"رقم الصفحة أكبر من الحد المسموح.","page");}
    private static void AddPage(List<Dictionary<string,object?>> rows,Dictionary<string,object?> row,int offset,int page,int size,bool forPrint,IncrementalHash snapshotHash)
    {snapshotHash.AppendData(JsonSerializer.SerializeToUtf8Bytes(row));if(forPrint){if(rows.Count>=MaximumPrintRows)throw new ApiException(4001,"الكشف كبير جداً للطباعة؛ حدد فترة أقصر أو عملة محددة.");rows.Add(row);}else if(offset>=(long)(page-1)*size&&offset<(long)page*size)rows.Add(row);}
    private static int Side(string side)=>(side?.Trim().ToLowerInvariant() ?? "") switch{"all"=>0,"debit"=>1,"credit"=>2,_=>throw new ApiException(4001,"اختر الدائنين أو المدينين أو كليهما.","side")};
    private static string Caption(DateFilter f,ResolvedPeriod p)=>(f.DateMode?.Trim().ToLowerInvariant()??"") switch
    {
        "through"=>"حتى يوم "+p.End.ToString("dd/MM/yyyy"),
        "day"=>"خلال يوم "+p.Start.ToString("dd/MM/yyyy"),
        "range"=>"خلال الفترة من "+p.Start.ToString("dd/MM/yyyy")+" الى "+p.End.ToString("dd/MM/yyyy"),
        "month"=>"خلال شهر "+f.Date.ToDateTime(TimeOnly.MinValue).ToString("MMMM",CultureInfo.CurrentCulture)+"/"+f.Date.Year,
        "year"=>"خلال سنة "+f.Date.Year,
        _=>p.Start.ToString("dd/MM/yyyy")+" — "+p.End.ToString("dd/MM/yyyy")
    };
    private static string Text(object? value)=>value is null or DBNull?"":Convert.ToString(value,CultureInfo.InvariantCulture)??"";
    private static decimal Parse(object? value)=>decimal.TryParse(Text(value),NumberStyles.Number,CultureInfo.InvariantCulture,out var n)?n:0m;
    private static string Format(decimal value)=>value.ToString("0.############################",CultureInfo.InvariantCulture);
    internal static async Task<bool> HasAccountBranchAsync(SqlConnection c,CancellationToken ct){await using var cmd=new SqlCommand("SELECT CASE WHEN COL_LENGTH('dbo.tblAccounts','BranchID') IS NULL OR OBJECT_ID('dbo.tblBranches2') IS NULL THEN 0 ELSE 1 END",c);return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct))==1;}
    private static async Task CreateExclusions(SqlConnection c,HashSet<long> ids,CancellationToken ct)
    {
        await using(var cmd=new SqlCommand("CREATE TABLE #ApiExcludedAccounts(ID bigint NOT NULL PRIMARY KEY)",c))await cmd.ExecuteNonQueryAsync(ct);
        foreach(var batch in ids.Chunk(500))
        {await using var cmd=new SqlCommand("",c);var parts=new List<string>();int i=0;foreach(long id in batch){string p="@id"+i++;parts.Add("SELECT "+p);cmd.Parameters.Add(p,SqlDbType.BigInt).Value=id;}cmd.CommandText="INSERT INTO #ApiExcludedAccounts(ID) "+string.Join(" UNION ALL ",parts);await cmd.ExecuteNonQueryAsync(ct);}
    }
}
