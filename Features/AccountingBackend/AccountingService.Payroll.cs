using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;
using PetroX.Api.Services;

namespace PetroX.Api.Features.AccountingBackend;

public sealed partial class AccountingService
{
    private static void ValidatePayroll(PayrollWrite request)
    {
        FinancialDate(request.Date);BackendSql.PositiveId(request.ExpenseAccountId,"expenseAccountId");BackendSql.PositiveId(request.CurrencyId,"currencyId");
        if(request.EmployeeIds is null||request.EmployeeIds.Count is <1 or >200||request.EmployeeIds.Any(id=>id<=0)||request.EmployeeIds.Distinct().Count()!=request.EmployeeIds.Count) throw new ApiException(4000,"أرسل من 1 إلى 200 معرف موظف دون تكرار.","employeeIds");
    }
    public async Task<PayrollPreview> PreviewPayrollAsync(PayrollWrite request,UserContext actor,CancellationToken ct=default)
    {
        actor.Demand("frm_Emploies","btn_check");ValidatePayroll(request);
        await using var connection=await db.OpenAsync(ct);await using var transaction=(SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead,ct);
        var result=await PayrollSnapshotAsync(request,actor,connection,transaction,ct);await transaction.CommitAsync(ct);return result;
    }
    private static async Task<PayrollPreview> PayrollSnapshotAsync(PayrollWrite request,UserContext actor,SqlConnection connection,SqlTransaction transaction,CancellationToken ct)
    {
        var rows=new List<PayrollRow>();var raw=new List<object[]>();
        var denied=await LookupService.LoadForbiddenAccountIdsAsync(connection,transaction,actor,"report",ct);
        if(Convert.ToInt64(await ScalarAsync("SELECT COUNT(*) FROM dbo.tblAccounts a JOIN dbo.tblAccounts p ON p.AccountNumber=a.FatherNumber WHERE a.ID=@id AND a.AccountType=N'فرعي' AND a.AccountReference=N'حساب الأرباح والخسائر';",connection,transaction,ct,("@id",request.ExpenseAccountId)))!=1||denied.Contains(request.ExpenseAccountId)) throw new ApiException(4000,"اختر حساب مصروفات مرتبات وأجور فرعياً مسموحاً.","expenseAccountId");
        decimal rate=BackendSql.Amount(await ScalarAsync("SELECT ExchangePrice FROM dbo.tblCurrencies WHERE ID=@id;",connection,transaction,ct,("@id",request.CurrencyId))??DBNull.Value);
        if(rate<=0||rate>1_000_000_000_000m||request.CurrencyId==1&&rate!=1) throw new ApiException(4000,"سعر عملة الرواتب غير صالح.","currencyId");
        foreach(var id in request.EmployeeIds!.Order())
        {
            await using var command=new SqlCommand("SELECT e.ID,e.AccountID,ISNULL(a.AccountName,''),ISNULL(e.Jop,''),COALESCE(e.Salary,0),ISNULL(e.Notes,''),e.UserID,ISNULL(e.EnterTime,''),COALESCE((SELECT TOP(1) p.EntryId FROM petrox_api.PayrollPostings p WHERE p.AccountId=e.AccountID AND p.PayrollYear=@year AND p.PayrollMonth=@month),(SELECT TOP(1) s.EntryID FROM dbo.tblSimpleTies s WHERE s.ToAccountID=e.AccountID AND (s.Notes LIKE @legacy1 OR s.Notes LIKE @legacy2 OR s.Notes LIKE @legacy3 OR s.Notes LIKE @legacy4) ORDER BY s.ID),0) FROM dbo.tblEmployees e JOIN dbo.tblAccounts a ON a.ID=e.AccountID WHERE e.ID=@id;",connection,transaction);
            command.Parameters.AddWithValue("@id",id);command.Parameters.AddWithValue("@year",request.Date.Year);command.Parameters.AddWithValue("@month",request.Date.Month);
            // Support both separators and zero-padded months used by legacy versions.
            command.Parameters.AddWithValue("@legacy1","%مقابل راتب شهر "+request.Date.ToString("yyyy-M",CultureInfo.InvariantCulture));command.Parameters.AddWithValue("@legacy2","%مقابل راتب شهر "+request.Date.ToString("yyyy/M",CultureInfo.InvariantCulture));command.Parameters.AddWithValue("@legacy3","%مقابل راتب شهر "+request.Date.ToString("yyyy-MM",CultureInfo.InvariantCulture));command.Parameters.AddWithValue("@legacy4","%مقابل راتب شهر "+request.Date.ToString("yyyy/MM",CultureInfo.InvariantCulture));
            await using var reader=await command.ExecuteReaderAsync(ct);if(!await reader.ReadAsync(ct)) throw new ApiException(4000,"يتضمن الاختيار موظفاً غير موجود.","employeeIds");
            var values=new object[reader.FieldCount];reader.GetValues(values);raw.Add(values);var account=reader.GetInt64(1);var salary=BackendSql.Amount(reader[4]);
            if(denied.Contains(account)) throw new ApiException(4030,"يتضمن الاختيار حساب موظف غير مسموح.","employeeIds",403);
            if(salary<=0||salary>1_000_000_000_000m) throw new ApiException(4000,"راتب الموظف غير صالح؛ حدّث بيانات الدليل.","employeeIds");
            rows.Add(new(id,account,reader.GetString(2),reader.GetString(3),salary,reader.GetInt64(8)));
        }
        if(rows.Select(row=>row.AccountId).Distinct().Count()!=rows.Count) throw new ApiException(4099,"يحتوي الدليل على حساب موظف مكرر؛ صحح السجلات قبل الترحيل.","employeeIds",409);
        return new(request.Date,request.ExpenseAccountId,request.CurrencyId,rate,SnapshotVersion(new{request.Date,request.ExpenseAccountId,request.CurrencyId,rate,raw}),rows,rows.Sum(row=>row.Salary),rows.Where(row=>row.ExistingEntryId==0).Sum(row=>row.Salary),rows.Count(row=>row.ExistingEntryId==0));
    }
    public Task<PayrollPosted> PostPayrollAsync(PayrollWrite request,UserContext actor,string requestKey,CancellationToken ct=default)
    {
        actor.Demand("frm_Emploies","btn_sendSalaries");ValidatePayroll(request);
        if(!request.Confirm) throw new ApiException(4090,"راجع فحص الرواتب وأكد الترحيل.","confirm",409);
        if(request.Date!=DateOnly.FromDateTime(DateTime.Now)&&!request.ConfirmDate) throw new ApiException(4092,"أكد تاريخ الترحيل المختلف.","confirmDate",409);
        return writes.ExecuteAsync(actor,"accounting:payroll:"+request.Date.ToString("yyyy-MM",CultureInfo.InvariantCulture),requestKey,request,async(connection,transaction,token)=>
        {
            await OpenFinancialPeriodAsync(connection,transaction,request.Date,token);
            await BackendWriteRunner.LockAsync(connection,transaction,"petrox_api.payroll:"+request.Date.ToString("yyyy-MM",CultureInfo.InvariantCulture),token);
            var snapshot=await PayrollSnapshotAsync(request,actor,connection,transaction,token);BackendSql.DemandVersion(request.Version,snapshot.Version);
            var pending=snapshot.Rows.Where(row=>row.ExistingEntryId==0).ToArray();var prepared=new List<(PayrollRow Row,List<FinancialLine> Lines)>();
            foreach(var row in pending)
            {
                var lines=await PrepareFinancialLinesAsync([new(request.ExpenseAccountId,request.CurrencyId,row.Salary,"debit",Notes:"راتب شهر "+request.Date.ToString("yyyy-M",CultureInfo.InvariantCulture)+" للموظف "+row.AccountName),new(row.AccountId,request.CurrencyId,row.Salary,"credit",Notes:"لكم من حساب مرتبات واجور مقابل راتب شهر "+request.Date.ToString("yyyy-M",CultureInfo.InvariantCulture))],actor,connection,transaction,token);prepared.Add((row,lines));
            }
            await DemandFinancialCeilingsAsync(prepared.SelectMany(row=>row.Lines).ToArray(),0,actor,request.ConfirmCreditLimit,connection,transaction,token);
            var ids=new List<long>();
            foreach(var item in prepared)
            {
                var notes="مقابل راتب شهر "+request.Date.ToString("yyyy-M",CultureInfo.InvariantCulture);var entry=await InsertFinancialEntryAsync("قيد بسيط",request.Date,"ترحيل رواتب شهر "+request.Date.ToString("yyyy-M",CultureInfo.InvariantCulture),true,actor,connection,transaction,token);
                var document=Convert.ToInt64(await ScalarAsync("INSERT dbo.tblSimpleTies(TheNumber,Amount,CurrencyID,FromAccountID,ToAccountID,TheDate,Notes,UserID,Prints,EnterTime,EntryID,TheYear) OUTPUT INSERTED.ID VALUES(@entry,CONVERT(float,@salary),@currency,@expense,@account,@date,@notes,@actor,'0',@time,@entry,@year);",connection,transaction,token,("@entry",entry),("@salary",item.Row.Salary),("@currency",request.CurrencyId),("@expense",request.ExpenseAccountId),("@account",item.Row.AccountId),("@date",request.Date.ToDateTime(TimeOnly.MinValue)),("@notes",notes),("@actor",actor.UserId),("@time",Stamp()),("@year",request.Date.Year.ToString(CultureInfo.InvariantCulture))));
                await ExecuteAsync("UPDATE dbo.tblEntries SET DocID=@document WHERE ID=@entry;INSERT petrox_api.PayrollPostings(AccountId,PayrollYear,PayrollMonth,EmployeeId,EntryId,UserId) VALUES(@account,@year,@month,@employee,@entry,@actor);",connection,transaction,token,("@document",document),("@entry",entry),("@account",item.Row.AccountId),("@year",request.Date.Year),("@month",request.Date.Month),("@employee",item.Row.EmployeeId),("@actor",actor.UserId));
                await InsertFinancialLinesAsync(entry,item.Lines,actor,connection,transaction,token);ids.Add(entry);
            }
            return new PayrollPosted(request.Date,ids,ids.Count,snapshot.Rows.Count-ids.Count,pending.Sum(row=>row.Salary));
        },["reports"],ct);
    }
}
