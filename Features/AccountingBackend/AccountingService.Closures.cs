using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using PetroX.Api.Features.ReportsBackend;
using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;
using PetroX.Api.Services;

namespace PetroX.Api.Features.AccountingBackend;

public sealed partial class AccountingService
{
    // The desktop headquarters filter excludes all account groups and customer/supplier
    // subtrees assigned to any other branch, including accounts hidden from this user.
    private const string HeadquartersBranchAccounts = """
        CREATE TABLE #OtherBranchAccounts(ID bigint NOT NULL PRIMARY KEY);
        DECLARE @customerParent nvarchar(100)=N'1227', @supplierParent nvarchar(100)=N'1238';
        IF OBJECT_ID(N'dbo.tblBasicSystemSettings',N'U') IS NOT NULL
            SELECT @customerParent=COALESCE(NULLIF(CustomerParentAccountNumber,N''),@customerParent),
                   @supplierParent=COALESCE(NULLIF(SupplierParentAccountNumber,N''),@supplierParent)
            FROM dbo.tblBasicSystemSettings WHERE ID=1;
        ;WITH Branches AS (SELECT ID FROM dbo.tblUserGroup WHERE UserGroupName<>N'مدراء النظام'),
        Assigned AS (
            SELECT a.ID,a.AccountNumber,a.AccountType FROM dbo.tbl_Accounts_permessions p
            JOIN Branches b ON b.ID=p.groupID JOIN dbo.tblAccounts a ON a.ID=p.accountID
        )
        INSERT INTO #OtherBranchAccounts(ID)
            SELECT a.ID FROM dbo.tbl_users_accounts u JOIN Branches b ON b.ID=u.usergroupID
            JOIN dbo.tblAccountsGroups g ON g.ID=u.accountgroupID
            CROSS APPLY dbo.fn_split(g.AccountsList,',') s JOIN dbo.tblAccounts a ON CONVERT(varchar(30),a.ID)=LTRIM(RTRIM(s.value))
            UNION SELECT ID FROM Assigned WHERE AccountType<>N'رئيسي'
            UNION SELECT a.ID FROM Assigned p JOIN dbo.tblAccounts a ON a.AccountNumber LIKE p.AccountNumber+'%'
            WHERE a.AccountType<>N'رئيسي' AND a.AccountNumber<>p.AccountNumber AND
                ((p.AccountNumber LIKE @customerParent+'%' AND p.AccountNumber<>@customerParent)
                 OR (p.AccountNumber LIKE @supplierParent+'%' AND p.AccountNumber<>@supplierParent));
        """;

    public async Task<object> PeriodEndOptionsAsync(string kind, UserContext actor, CancellationToken ct)
    {
        var form = kind switch { "closure" => "frm_ConstLocks", "exchange" => "frm_ExchangeDefrent", _ => throw new ApiException(4040,"الشاشة غير موجودة.","kind",404) };
        actor.Demand(form);
        await using var connection = await db.OpenAsync(ct);
        var excluded = await LookupService.LoadForbiddenAccountIdsAsync(connection,null,actor,"report",ct);
        await ReportsBackendService.FillIdsAsync(connection,"#BackendReportExcludedAccounts",excluded,ct);
        await ReportsBackendService.FillBranchDirectIdsAsync(connection,ct);
        await using (var prepare = new SqlCommand(BranchReportsBackendSql.Membership,connection)) await prepare.ExecuteNonQueryAsync(ct);
        if (kind=="closure")
        {
            await using var headquarters = new SqlCommand(HeadquartersBranchAccounts,connection);
            await headquarters.ExecuteNonQueryAsync(ct);
        }
        const string sql = """
            SELECT g.ID,g.UserGroupName,CASE WHEN g.ID=u.UserGroupID THEN 1 ELSE 0 END AS currentBranch,
                (SELECT MIN(p.accountId) FROM dbo.tbl_Accounts_permessions p WHERE p.groupId=g.ID AND p.fatherNumber='4126'
                  AND NOT EXISTS (SELECT 1 FROM #BackendReportExcludedAccounts x WHERE x.ID=p.accountId)) AS differenceAccountId
            FROM dbo.tblUsers u JOIN dbo.tblUserGroup ownGroup ON ownGroup.ID=u.UserGroupID
            JOIN dbo.tblUserGroup g ON g.ID=u.UserGroupID OR ownGroup.UserGroupName LIKE N'%مدراء النظام%'
            WHERE u.ID=@actor ORDER BY g.ID;
            """;
        string membershipsSql = kind=="closure" ? """
            SELECT b.ID,b.BranchId FROM #BackendBranchAccounts b JOIN dbo.tblUserGroup g ON g.ID=b.BranchId WHERE g.UserGroupName<>N'مدراء النظام'
            UNION ALL SELECT a.ID,g.ID FROM dbo.tblAccounts a CROSS JOIN dbo.tblUserGroup g
            WHERE g.UserGroupName=N'مدراء النظام' AND a.AccountType<>N'رئيسي'
            AND NOT EXISTS(SELECT 1 FROM #OtherBranchAccounts o WHERE o.ID=a.ID)
            AND NOT EXISTS(SELECT 1 FROM #BackendReportExcludedAccounts e WHERE e.ID=a.ID)
            ORDER BY BranchId,ID
            """ : "SELECT ID,BranchId FROM #BackendBranchAccounts ORDER BY BranchId,ID";
        await using var command = new SqlCommand(sql+"\n"+membershipsSql,connection);
        command.Parameters.Add("@actor",SqlDbType.BigInt).Value=actor.UserId;
        var branches = new List<object>();
        var allowed = new HashSet<long>();
        var memberships = new Dictionary<long,List<long>>();
        await using var r = await command.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var id=Convert.ToInt64(r[0]); var name=Convert.ToString(r[1]); var head=name=="مدراء النظام";
            allowed.Add(id);
            branches.Add(new { id, name=head?"المركز الرئيسي":name, head, current=Convert.ToInt32(r[2])==1,
                differenceAccountId=r.IsDBNull(3)?(long?)null:Convert.ToInt64(r[3]) });
        }
        await r.NextResultAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var id=Convert.ToInt64(r[1]);
            if (!allowed.Contains(id)) continue;
            if (!memberships.TryGetValue(id,out var accounts)) memberships[id]=accounts=[];
            accounts.Add(Convert.ToInt64(r[0]));
        }
        return new { branches, memberships };
    }

    private static string FinancialIdsXml(IEnumerable<long> ids)=>"<ids>"+string.Concat(ids.Order().Select(id=>"<id>"+id.ToString(CultureInfo.InvariantCulture)+"</id>"))+"</ids>";
    private static void ValidateClosure(DateOnly asOf,DateOnly postingDate,IReadOnlyList<long>? accounts,long target,string notes,bool previewWithoutTarget=false,bool branchScope=false)
    {
        FinancialDate(asOf);FinancialDate(postingDate);FinancialNotes(notes);if(!previewWithoutTarget || target != 0) BackendSql.PositiveId(target,"closingAccountId");
        if(postingDate<asOf||!branchScope&&(accounts is null||accounts.Count is <1 or >2000||accounts.Any(id=>id<=0)||accounts.Distinct().Count()!=accounts.Count)) throw new ApiException(4000,"حدد حسابات صحيحة دون تكرار وتاريخ ترحيل في تاريخ الأرصدة أو بعده.","accountIds");
    }
    private static async Task<HashSet<long>> ExpandFinancialAccountsAsync(IReadOnlyList<long> requested,long target,UserContext actor,SqlConnection connection,SqlTransaction transaction,CancellationToken ct)
    {
        var ids=new HashSet<long>();var selected=FinancialIdsXml(requested);
        await using(var command=new SqlCommand("SELECT DISTINCT a.ID FROM dbo.tblAccounts a JOIN dbo.tblAccounts p ON a.ID=p.ID OR a.AccountNumber LIKE p.AccountNumber+'%' WHERE p.ID IN(SELECT n.id.value('.','bigint') FROM @ids.nodes('/ids/id') n(id)) AND a.AccountType=N'فرعي'; SELECT COUNT(*) FROM dbo.tblAccounts WHERE ID IN(SELECT n.id.value('.','bigint') FROM @ids.nodes('/ids/id') n(id));",connection,transaction))
        {
            command.Parameters.Add("@ids",SqlDbType.Xml).Value=selected;await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct)) ids.Add(reader.GetInt64(0));await reader.NextResultAsync(ct);await reader.ReadAsync(ct);if(reader.GetInt32(0)!=requested.Count) throw new ApiException(4000,"يتضمن الاختيار حساباً غير موجود.","accountIds");
        }
        if(ids.Contains(target)) throw new ApiException(4000,"حساب المقابل لا يمكن أن يكون ضمن الحسابات المحددة أو فروعها.","closingAccountId");
        if(ids.Count==0||ids.Count>20000) throw new ApiException(4000,"لا توجد حسابات فرعية أو الاختيار أكبر من الحد المسموح.","accountIds");
        var forbidden=await LookupService.LoadForbiddenAccountIdsAsync(connection,transaction,actor,"report",ct);if(ids.Overlaps(forbidden)) throw new ApiException(4030,"الاختيار يتضمن حسابات لا يحق لك استخدامها.","accountIds",403);
        return ids;
    }
    private static async Task ValidateInternalFinancialAccountsAsync(IEnumerable<FinancialLine> lines,UserContext actor,SqlConnection connection,SqlTransaction transaction,CancellationToken ct)
    {
        var debit=await LookupService.LoadForbiddenAccountIdsAsync(connection,transaction,actor,"debit",ct);var credit=await LookupService.LoadForbiddenAccountIdsAsync(connection,transaction,actor,"credit",ct);
        foreach(var line in lines)
        {
            if(line.Amount!=0&&line.McAmount!=0&&Math.Sign(line.Amount)!=Math.Sign(line.McAmount)||Math.Abs(line.McAmount)>1_000_000_000_000_000_000m) throw new ApiException(4000,"مبالغ القيد أو إشارة المقابل غير صحيحة.","lines");
            if((line.McAmount<0?debit:credit).Contains(line.AccountId)) throw new ApiException(4030,"ليس لديك صلاحية استخدام بعض الحسابات في طرف القيد.","accountIds",403);
            if(Convert.ToInt64(await ScalarAsync("SELECT COUNT(*) FROM dbo.tblAccounts WHERE ID=@id AND AccountType=N'فرعي';",connection,transaction,ct,("@id",line.AccountId)))!=1) throw new ApiException(4000,"اختر حساباً فرعياً للمقابل.","closingAccountId");
            if(Convert.ToInt64(await ScalarAsync("SELECT COUNT(*) FROM dbo.tblCurrencies WHERE ID=@id AND ExchangePrice>0;",connection,transaction,ct,("@id",line.CurrencyId)))!=1) throw new ApiException(4000,"العملة المرتبطة بالقيد غير صالحة.","currencyId");
        }
    }
    private static async Task<(AccountingClosurePreview Preview,List<FinancialLine> Lines)> BuildClosureAsync(AccountingClosureWrite request,UserContext actor,SqlConnection connection,SqlTransaction transaction,CancellationToken ct)
    {
        var ids=await ExpandFinancialAccountsAsync(request.AccountIds!,request.ClosingAccountId,actor,connection,transaction,ct);var rows=new List<AccountingClosureRow>();
        await using(var command=new SqlCommand("SELECT d.AccountID,ISNULL(a.AccountName,''),d.CurrencyID,ROUND(SUM(d.Amount),4),ROUND(SUM(d.MCAmount),4) FROM dbo.tblEntriesDetails d WITH(HOLDLOCK) JOIN dbo.tblEntries e WITH(HOLDLOCK) ON e.ID=d.ParentID JOIN dbo.tblAccounts a ON a.ID=d.AccountID WHERE e.Debited=1 AND e.TheDate<DATEADD(day,1,@date) AND d.AccountID IN(SELECT n.id.value('.','bigint') FROM @ids.nodes('/ids/id') n(id)) GROUP BY d.AccountID,a.AccountName,d.CurrencyID HAVING ABS(SUM(d.MCAmount))>=0.00005 OR ABS(SUM(d.Amount))>=0.00005 ORDER BY d.AccountID,d.CurrencyID;",connection,transaction))
        {
            command.Parameters.Add("@date",SqlDbType.Date).Value=request.AsOf.ToDateTime(TimeOnly.MinValue);command.Parameters.Add("@ids",SqlDbType.Xml).Value=FinancialIdsXml(ids);await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct)) rows.Add(new(reader.GetInt64(0),reader.GetString(1),reader.GetInt64(2),BackendSql.Amount(reader[3]),BackendSql.Amount(reader[4])));
        }
        var lines=rows.Select(row=>new FinancialLine(row.AccountId,row.CurrencyId,-row.Amount,-row.McAmount,request.Notes)).ToList();var balancing=-lines.Sum(line=>line.McAmount);if(balancing!=0) lines.Add(new(request.ClosingAccountId,1,balancing,balancing,request.Notes));
        await ValidateInternalFinancialAccountsAsync(lines,actor,connection,transaction,ct);
        return (new(request.AsOf,request.PostingDate,request.ClosingAccountId,request.LockPeriod,SnapshotVersion(new {request.AsOf,request.PostingDate,request.ClosingAccountId,request.LockPeriod,ids=ids.Order(),rows}),rows,balancing),lines);
    }
    public async Task<AccountingClosurePreview> PreviewClosureAsync(AccountingClosureWrite request,UserContext actor,CancellationToken ct=default)
    {
        actor.Demand("frm_ConstLocks","btn_showR");ValidateClosure(request.AsOf,request.PostingDate,request.AccountIds,request.ClosingAccountId,request.Notes);await using var connection=await db.OpenAsync(ct);await using var transaction=(SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable,ct);var result=await BuildClosureAsync(request,actor,connection,transaction,ct);await transaction.RollbackAsync(ct);return result.Preview;
    }
    internal async Task<(AccountingClosurePreview Preview,IReadOnlyDictionary<long,string> CurrencyNames)> ClosurePrintSnapshotAsync(AccountingClosureWrite request,UserContext actor,string printControl,CancellationToken ct=default)
    {
        if(printControl is not ("button6" or "button2"))throw new ApiException(4000,"زر طباعة الإقفال غير صالح.","printControl");
        actor.Demand("frm_ConstLocks",printControl);ValidateClosure(request.AsOf,request.PostingDate,request.AccountIds,request.ClosingAccountId,request.Notes);
        await using var connection=await db.OpenAsync(ct);await using var transaction=(SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var result=await BuildClosureAsync(request,actor,connection,transaction,ct);var names=new Dictionary<long,string>();
        await using(var command=new SqlCommand("SELECT ID,ISNULL(CurrencyName,'') FROM dbo.tblCurrencies WHERE ID IN(SELECT n.id.value('.','bigint') FROM @ids.nodes('/ids/id') n(id));",connection,transaction))
        {
            command.Parameters.Add("@ids",SqlDbType.Xml).Value=FinancialIdsXml(result.Preview.Rows.Select(row=>row.CurrencyId).Distinct());
            await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct))names.Add(reader.GetInt64(0),reader.GetString(1));
        }
        await transaction.RollbackAsync(ct);return(result.Preview,names);
    }
    public Task<AccountingClosureResult> CreateClosureAsync(AccountingClosureWrite request,UserContext actor,string requestKey,CancellationToken ct=default)
    {
        actor.Demand("frm_ConstLocks","btn_lock");ValidateClosure(request.AsOf,request.PostingDate,request.AccountIds,request.ClosingAccountId,request.Notes);if(!request.Confirm) throw new ApiException(4090,"يجب تأكيد ترحيل الإقفال.","confirm",409);if(request.PostingDate!=DateOnly.FromDateTime(DateTime.Now)&&!request.ConfirmDate) throw new ApiException(4092,"أكد تاريخ ترحيل الإقفال.","confirmDate",409);
        return writes.ExecuteAsync(actor,"accounting:closure:create",requestKey,request,async(connection,transaction,token)=>
        {
            await DemandAdministratorAsync(actor,connection,transaction,token);await OpenFinancialPeriodAsync(connection,transaction,request.PostingDate,token);var prepared=await BuildClosureAsync(request,actor,connection,transaction,token);BackendSql.DemandVersion(request.Version,prepared.Preview.Version);
            if(prepared.Lines.Count<2||prepared.Lines.Sum(line=>line.McAmount)!=0) throw new ApiException(4000,"لا توجد أرصدة قابلة للإقفال أو القيد غير متوازن.","accountIds");await DemandFinancialCeilingsAsync(prepared.Lines,0,actor,request.ConfirmCreditLimit,connection,transaction,token);
            var notes="قيد إقفال الحسابات "+request.Notes;var id=await InsertFinancialEntryAsync("قيد مزدوج",request.PostingDate,notes,true,actor,connection,transaction,token);await InsertFinancialLinesAsync(id,prepared.Lines,actor,connection,transaction,token);long lockId=0;
            if(request.LockPeriod)
            {
                if(await ScalarAsync("SELECT TOP(1) ID FROM dbo.tblLockProsesses WITH(UPDLOCK,HOLDLOCK) WHERE LockDate>=@date;",connection,transaction,token,("@date",request.AsOf.ToDateTime(TimeOnly.MinValue))) is not null and not DBNull) throw new ApiException(4098,"الفترة مقفلة مسبقاً.","lockPeriod",409);
                lockId=Convert.ToInt64(await ScalarAsync("INSERT dbo.tblLockProsesses(LockDate,Notes,UserID,EnterTime) OUTPUT INSERTED.ID VALUES(@date,@notes,@actor,@time);",connection,transaction,token,("@date",request.AsOf.ToDateTime(TimeOnly.MinValue)),("@notes",notes),("@actor",actor.UserId),("@time",Stamp())));
            }
            return new AccountingClosureResult(id,lockId,await ReadJournalAsync("mixed","قيد مزدوج",id,connection,transaction,token));
        },["reports","settings"],ct);
    }
    private static async Task<(ExchangeRevaluationPreview Preview,List<FinancialLine> Lines)> BuildRevaluationAsync(ExchangeRevaluationWrite request,UserContext actor,SqlConnection connection,SqlTransaction transaction,CancellationToken ct)
    {
        if (request.BranchId.HasValue)
            return await BuildBranchRevaluationAsync(request,actor,connection,transaction,ct);
        var ids=await ExpandFinancialAccountsAsync(request.AccountIds!,request.DifferenceAccountId,actor,connection,transaction,ct);var rows=new List<ExchangeRevaluationRow>();var rates=new List<(long CurrencyId,decimal Rate)>();
        await using(var command=new SqlCommand("SELECT d.AccountID,ISNULL(a.AccountName,''),d.CurrencyID,ROUND(SUM(d.Amount),4),ROUND(SUM(d.MCAmount),4),c.ExchangePrice FROM dbo.tblEntriesDetails d WITH(HOLDLOCK) JOIN dbo.tblEntries e WITH(HOLDLOCK) ON e.ID=d.ParentID JOIN dbo.tblAccounts a ON a.ID=d.AccountID LEFT JOIN dbo.tblCurrencies c WITH(HOLDLOCK) ON c.ID=d.CurrencyID WHERE e.Debited=1 AND e.TheDate<DATEADD(day,1,@date) AND d.CurrencyID<>1 AND d.AccountID IN(SELECT n.id.value('.','bigint') FROM @ids.nodes('/ids/id') n(id)) GROUP BY d.AccountID,a.AccountName,d.CurrencyID,c.ExchangePrice ORDER BY d.AccountID,d.CurrencyID;",connection,transaction))
        {
            command.Parameters.Add("@date",SqlDbType.Date).Value=request.AsOf.ToDateTime(TimeOnly.MinValue);command.Parameters.Add("@ids",SqlDbType.Xml).Value=FinancialIdsXml(ids);await using var reader=await command.ExecuteReaderAsync(ct);
            while(await reader.ReadAsync(ct))
            {
                var foreign=BackendSql.Amount(reader[3]);var historical=BackendSql.Amount(reader[4]);var rate=BackendSql.Amount(reader[5]);if(rate<=0) throw new ApiException(4000,"سعر عملة غير صالح.","currencyId");decimal current;try {current=RoundMoney(foreign*rate);}catch(OverflowException){throw new ApiException(4000,"قيمة صرف خارج حدود النظام.","currencyId");}var difference=RoundMoney(current-historical);rates.Add((reader.GetInt64(2),rate));if(difference!=0) rows.Add(new(reader.GetInt64(0),reader.GetString(1),reader.GetInt64(2),foreign,historical,current,difference));
            }
        }
        var lines=rows.Select(row=>new FinancialLine(row.AccountId,row.CurrencyId,0,row.Difference,request.Notes)).ToList();var balancing=-lines.Sum(line=>line.McAmount);if(balancing!=0 && request.DifferenceAccountId>0) lines.Add(new(request.DifferenceAccountId,1,balancing,balancing,request.Notes));await ValidateInternalFinancialAccountsAsync(lines,actor,connection,transaction,ct);
        return (new(SnapshotVersion(new{request.AsOf,request.PostingDate,request.DifferenceAccountId,ids=ids.Order(),rows,rates}),rows,balancing),lines);
    }
    private static async Task<(ExchangeRevaluationPreview Preview,List<FinancialLine> Lines)> BuildBranchRevaluationAsync(
        ExchangeRevaluationWrite request,UserContext actor,SqlConnection connection,SqlTransaction transaction,CancellationToken ct)
    {
        var denied=await LookupService.LoadForbiddenAccountIdsAsync(connection,transaction,actor,"report",ct);
        await ReportsBackendService.FillIdsAsync(connection,"#BackendReportExcludedAccounts",denied,ct,transaction);
        const string branchSql="""
            SELECT g.UserGroupName,
              (SELECT MIN(p.accountId) FROM dbo.tbl_Accounts_permessions p WHERE p.groupId=g.ID AND p.fatherNumber='4126'
               AND NOT EXISTS(SELECT 1 FROM #BackendReportExcludedAccounts x WHERE x.ID=p.accountId))
            FROM dbo.tblUsers u JOIN dbo.tblUserGroup ownGroup ON ownGroup.ID=u.UserGroupID
            JOIN dbo.tblUserGroup g ON g.ID=@branch AND (g.ID=u.UserGroupID OR ownGroup.UserGroupName LIKE N'%مدراء النظام%')
            WHERE u.ID=@actor
            """;
        bool headquarters; long target;
        await using(var branch=new SqlCommand(branchSql,connection,transaction))
        {
            branch.Parameters.Add("@actor",SqlDbType.BigInt).Value=actor.UserId;
            branch.Parameters.Add("@branch",SqlDbType.BigInt).Value=request.BranchId!.Value;
            await using var r=await branch.ExecuteReaderAsync(ct);
            if(!await r.ReadAsync(ct))throw new ApiException(4030,"ليس لديك صلاحية هذا الفرع.","branchId",403);
            headquarters=Convert.ToString(r[0])=="مدراء النظام";
            target=r.IsDBNull(1)?0:Convert.ToInt64(r[1]);
        }
        if(target!=request.DifferenceAccountId)throw new ApiException(4093,"تغير حساب الفوارق للفرع. حدّث الشاشة.","differenceAccountId",409);
        if(!headquarters)await ReportsBackendService.FillBranchDirectIdsAsync(connection,ct,transaction);
        await using(var prepare=new SqlCommand(headquarters?HeadquartersBranchAccounts:BranchReportsBackendSql.Membership,connection,transaction))
            await prepare.ExecuteNonQueryAsync(ct);
        // Headquarters includes entries with a counterpart outside the other branches, as on the desktop.
        string scope=headquarters?"""
            EXISTS(SELECT 1 FROM dbo.vewMain v WHERE v.parentID=d.parentID AND NOT EXISTS(
                SELECT 1 FROM #OtherBranchAccounts b WHERE b.ID=v.accountID))
            """:"EXISTS(SELECT 1 FROM #BackendBranchAccounts b WHERE b.ID=d.accountID AND b.BranchId=@branch)";
        string sql="""
            SELECT d.accountID,a.AccountName,d.currencyID,ROUND(SUM(d.amount),2),ROUND(SUM(d.mcamount),2),
              ROUND(SUM(d.exchangeamount),2),ROUND(SUM(d.defferent),2)
            FROM dbo.vewEx_Deff d JOIN dbo.tblAccounts a ON a.ID=d.accountID JOIN dbo.tblCurrencies c ON c.ID=d.currencyID
            WHERE d.thedate<DATEADD(day,1,@date) AND d.mcamount<>d.amount
              AND NOT EXISTS(SELECT 1 FROM #BackendReportExcludedAccounts x WHERE x.ID=d.accountID)
              AND
            """+" "+scope+"""
             GROUP BY d.accountID,a.AccountName,d.currencyID HAVING ROUND(SUM(d.defferent),2)<>0 ORDER BY d.accountID,d.currencyID
            """;
        var rows=new List<ExchangeRevaluationRow>();
        await using(var command=new SqlCommand(sql,connection,transaction))
        {
            command.Parameters.Add("@date",SqlDbType.Date).Value=request.AsOf.ToDateTime(TimeOnly.MinValue);
            command.Parameters.Add("@branch",SqlDbType.BigInt).Value=request.BranchId.Value;
            await using var r=await command.ExecuteReaderAsync(ct);
            while(await r.ReadAsync(ct))rows.Add(new(Convert.ToInt64(r[0]),Convert.ToString(r[1])??"",Convert.ToInt64(r[2]),
                BackendSql.Amount(r[3]),BackendSql.Amount(r[4]),BackendSql.Amount(r[5]),BackendSql.Amount(r[6])));
        }
        var lines=rows.Select(r=>new FinancialLine(r.AccountId,r.CurrencyId,0,r.Difference,request.Notes)).ToList();
        var balancing=-lines.Sum(l=>l.McAmount);
        if(target>0 && balancing!=0)lines.Add(new(target,1,balancing,balancing,request.Notes));
        if(request.Confirm)await ValidateInternalFinancialAccountsAsync(lines,actor,connection,transaction,ct);
        return (new(SnapshotVersion(new{request.AsOf,request.PostingDate,request.BranchId,target,rows}),rows,balancing),lines);
    }

    public async Task<ExchangeRevaluationPreview> PreviewRevaluationAsync(ExchangeRevaluationWrite request,UserContext actor,CancellationToken ct=default)
    {
        actor.Demand("frm_ExchangeDefrent","btn_show");ValidateClosure(request.AsOf,request.PostingDate,request.AccountIds,request.DifferenceAccountId,request.Notes,previewWithoutTarget:true,branchScope:request.BranchId.HasValue);await using var connection=await db.OpenAsync(ct);await using var transaction=(SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable,ct);var result=await BuildRevaluationAsync(request,actor,connection,transaction,ct);await transaction.RollbackAsync(ct);return result.Preview;
    }
    public Task<JournalRecord> CreateRevaluationAsync(ExchangeRevaluationWrite request,UserContext actor,string requestKey,CancellationToken ct=default)
    {
        actor.Demand("frm_ExchangeDefrent","btn_sendDef");ValidateClosure(request.AsOf,request.PostingDate,request.AccountIds,request.DifferenceAccountId,request.Notes,branchScope:request.BranchId.HasValue);if(!request.Confirm) throw new ApiException(4090,"يجب تأكيد ترحيل الفوارق.","confirm",409);if(request.PostingDate!=DateOnly.FromDateTime(DateTime.Now)&&!request.ConfirmDate) throw new ApiException(4092,"أكد تاريخ ترحيل الفوارق.","confirmDate",409);
        return writes.ExecuteAsync(actor,"accounting:revaluation:create",requestKey,request,async(connection,transaction,token)=>
        {
            await OpenFinancialPeriodAsync(connection,transaction,request.PostingDate,token);var prepared=await BuildRevaluationAsync(request,actor,connection,transaction,token);BackendSql.DemandVersion(request.Version,prepared.Preview.Version);if(prepared.Lines.Count<2||prepared.Lines.Sum(line=>line.McAmount)!=0) throw new ApiException(4000,"لا توجد فروق صرف قابلة للترحيل.","accountIds");await DemandFinancialCeilingsAsync(prepared.Lines,0,actor,request.ConfirmCreditLimit,connection,transaction,token);
            var id=await InsertFinancialEntryAsync("قيد مزدوج",request.PostingDate,"قيد فوارق صرف العملات "+request.Notes,true,actor,connection,transaction,token);await InsertFinancialLinesAsync(id,prepared.Lines,actor,connection,transaction,token);return await ReadJournalAsync("mixed","قيد مزدوج",id,connection,transaction,token);
        },["reports"],ct);
    }
}
