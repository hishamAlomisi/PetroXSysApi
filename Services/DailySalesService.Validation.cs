using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using PetroX.Api.Features.DailySales;
using PetroX.Api.Features.DailySales.Compatibility;
using PetroX.Api.Infrastructure;

namespace PetroX.Api.Services;

public sealed partial class DailySalesService
{
    private static void ValidateWrite(DailySalesWrite request)
    {
        ValidateDate(request.Date);
        if(request.CurrencyId<=0||request.WorkTimeId<=0)throw new ApiException(4000,"حدد العملة والوردية بشكل صحيح.","currencyId");
        if(request.Notes is null||request.Notes.Length>100000)throw new ApiException(4000,"ملاحظات الفاتورة طويلة جداً.","notes");
        if(request.Rows is null||request.Rows.Count is <1 or >200)throw new ApiException(4000,"أدخل قراءات بيع في صف واحد على الأقل، وبحد أقصى 200 صف.","rows");
        if(request.Payments is null||request.Payments.Count>200)throw new ApiException(4000,"توزيع الدفع غير صالح.","payments");
        var keys=new HashSet<(long,long)>();
        foreach(var row in request.Rows)
        {
            if(row is null||row.PumpId<=0||row.MaterialId<=0||row.WorkerId<=0||!keys.Add((row.PumpId,row.MaterialId)))throw new ApiException(4000,"حدد مضخة ومادة وعاملاً صحيحاً دون تكرار صف المضخة.","rows");
            if(row.PreviousRead<0||row.CurrentRead<0||row.Amanat<0||row.Price<=0||new[]{row.PreviousRead,row.CurrentRead,row.Amanat,row.Price}.Any(v=>v>9999999999999m||Round(v)!=v))throw new ApiException(4000,"القراءات والسعر يجب أن تكون أرقاماً صحيحة غير سالبة، حتى أربع خانات عشرية.","rows");
            if(row.CurrentRead-row.PreviousRead-row.Amanat<=0)throw new ApiException(4000,"يجب أن تتجاوز القراءة الحالية القراءة السابقة والأمانات في كل صف بيع. اترك الصفوف دون بيع خارج الفاتورة.","rows");
        }
        foreach(var payment in request.Payments)
            if(payment is null||payment.AccountId<=0||payment.Amount<=0||payment.Amount>9999999999999999999m||Round(payment.Amount)!=payment.Amount||payment.Notes is null||payment.Notes.Length>4000)throw new ApiException(4000,"كل صف دفع يحتاج حساباً ومبلغاً موجباً حتى أربع خانات عشرية وبياناً صالحاً.","payments");
        if(request.DifferenceAccountId is <=0)throw new ApiException(4000,"حساب الزيادة أو العجز غير صالح.","differenceAccountId");
    }
    public async Task<DailySalesPreview> PreviewAsync(DailySalesWrite request,long? entryId,UserContext user,CancellationToken ct)
    {
        user.Demand(Form);ValidateWrite(request);await using var connection=await db.OpenAsync(ct);
        Snapshot? old=null;if(entryId.HasValue){old=await ReadAsync(connection,null,entryId.Value,ct)??throw Missing();DemandVisible(user,old.Dto);}
        return (await ComputeAsync(connection,null,request,old,user,false,ct)).Preview;
    }
    private static async Task<Computed> ComputeAsync(SqlConnection connection,SqlTransaction? transaction,DailySalesWrite request,Snapshot? old,UserContext user,bool strict,CancellationToken ct)
    {
        var draft=await DraftAsync(connection,transaction,request.Date,ct);var defaults=draft.Rows.ToDictionary(r=>r.PumpId);
        if(old==null && !string.Equals(request.DraftVersion,draft.Version,StringComparison.OrdinalIgnoreCase))throw new ApiException(4094,"تغيرت القراءات أو الأمانات أو بيانات المضخات؛ حدّث مسودة الفاتورة قبل الحفظ.","draftVersion",409);
        var computedRows=new List<DailySalesRow>();
        foreach(var requested in request.Rows)
        {
            if(!defaults.TryGetValue(requested.PumpId,out var master)||master.MaterialId!=requested.MaterialId)throw new ApiException(4000,"المضخة أو المادة غير موجودة أو لا توجد لها تهيئة عامل.","rows");
            var original=old?.Dto.Rows.SingleOrDefault(r=>r.PumpId==requested.PumpId&&r.MaterialId==requested.MaterialId);
            var expected=original??master;
            if(requested.PreviousRead!=expected.PreviousRead||requested.Amanat!=expected.Amanat)throw new ApiException(4094,"تغيرت القراءة السابقة أو الأمانات. لا يمكن تعديلهما من شاشة البيع؛ حدّث بيانات الفاتورة.","rows",409);
            var worker=master.AllowedWorkers.FirstOrDefault(w=>w.Id==requested.WorkerId)??throw new ApiException(4000,"العامل المحدد غير مرتبط بهذه المضخة؛ صحح تهيئة العمال أو اختر العامل المناسب.","workerId");
            var quantity=Round(requested.CurrentRead-requested.PreviousRead-requested.Amanat);var amount=Round(quantity*requested.Price);
            if(amount<=0||amount>9999999999999999999m)throw new ApiException(4000,"قيمة صف البيع خارج الحد المسموح.","rows");
            var available=master.AvailableStock+(old?.Dto.Rows.Where(r=>r.MaterialId==requested.MaterialId).Sum(r=>r.SoldQuantity)??0);
            computedRows.Add(master with{RowId=original?.RowId??0,WorkerId=worker.Id,WorkerName=worker.Name,PreviousRead=requested.PreviousRead,CurrentRead=requested.CurrentRead,Amanat=requested.Amanat,SoldQuantity=quantity,TotalQuantity=Round(requested.CurrentRead-requested.PreviousRead),Price=requested.Price,TotalAmount=amount,CostPrice=original?.CostPrice??master.CostPrice,AvailableStock=available});
        }
        var total=Round(computedRows.Sum(r=>r.TotalAmount));var cost=Round(computedRows.Sum(r=>r.SoldQuantity*r.CostPrice));
        if(total>9999999999999999999m)throw new ApiException(4000,"إجمالي الفاتورة أكبر من الحد المسموح.","rows");
        var accounts=await AccountsAsync(connection,transaction,ct);var deniedDebit=await LookupService.LoadForbiddenAccountIdsAsync(connection,transaction,user,"debit",ct);var deniedCredit=await LookupService.LoadForbiddenAccountIdsAsync(connection,transaction,user,"credit",ct);
        var plan=new DailySalesPaymentPlan(total){DifferenceAccountId=request.DifferenceAccountId};
        foreach(var line in request.Payments)
        {
            if(deniedDebit.Contains(line.AccountId))throw new ApiException(4030,"ليس لديك صلاحية الدفع من هذا الحساب.","payments",403);
            plan.Lines.Add(new DailySalesPaymentLine(line.AccountId,line.Amount,Kind(line.Kind),line.Notes));
        }
        if(plan.Remaining!=0&&plan.DifferenceAccountId.HasValue&&(plan.Remaining>0?deniedDebit:deniedCredit).Contains(plan.DifferenceAccountId.Value))throw new ApiException(4030,"ليس لديك صلاحية استخدام حساب الزيادة أو العجز.","differenceAccountId",403);
        var fundIds=plan.Lines.Select(l=>l.AccountId).Append(plan.DifferenceAccountId??0).ToHashSet();
        if(!string.IsNullOrEmpty(user.PermissionGroupName)&&user.PermissionGroupName!="مدراء النظام"&&accounts.Any(a=>fundIds.Contains(a.Id)&&a.ParentNumber=="1211"&&a.Name!=user.FundName))throw new ApiException(4030,"ليس لديك صلاحية استخدام هذا الصندوق.","payments",403);
        var warnings=new List<string>();var paymentError=plan.Validate(accounts);if(paymentError.Length>0){if(strict)throw new ApiException(4000,paymentError,"payments");warnings.Add(paymentError);}
        decimal rate;
        await using(var command=Command("SELECT ExchangePrice FROM dbo.tblCurrencies WHERE ID=@currency; SELECT ID FROM dbo.tblWorkTimes WHERE ID=@time;",connection,transaction))
        {
            command.Parameters.Add("@currency",SqlDbType.BigInt).Value=request.CurrencyId;command.Parameters.Add("@time",SqlDbType.BigInt).Value=request.WorkTimeId;
            await using var reader=await command.ExecuteReaderAsync(ct);if(!await reader.ReadAsync(ct)||Number(reader[0])<=0)throw new ApiException(4000,"العملة أو سعر الصرف غير صالح.","currencyId");rate=Number(reader[0]);await reader.NextResultAsync(ct);if(!await reader.ReadAsync(ct))throw new ApiException(4000,"الوردية المحددة غير موجودة.","workTimeId");
        }
        if(rate>99999999999999999999m/total)throw new ApiException(4000,"المبلغ بالعملة المحلية أكبر من الحد المسموح.","currencyId");
        var salesAccount=await Infrastructure.Backend.PostingAccountResolver.ResolveAsync(connection,transaction,Infrastructure.Backend.PostingAccountRole.Sales,ct);
        var inventoryAsset=await Infrastructure.Backend.PostingAccountResolver.ResolveAsync(connection,transaction,Infrastructure.Backend.PostingAccountRole.InventoryAsset,ct);
        var costExpense=await Infrastructure.Backend.PostingAccountResolver.ResolveAsync(connection,transaction,Infrastructure.Backend.PostingAccountRole.CostOfSales,ct);
        if(deniedCredit.Contains(salesAccount)||cost!=0&&(deniedCredit.Contains(inventoryAsset)||deniedDebit.Contains(costExpense)))throw new ApiException(4030,"ليس لديك صلاحية الترحيل إلى حسابات المبيعات أو التكلفة أو المخزون.",null,403);
        foreach(var material in computedRows.GroupBy(r=>new{r.MaterialId,r.MaterialName}))
            if(material.Sum(r=>r.SoldQuantity)>material.First().AvailableStock)warnings.Add("ليس لديك في المخزن كمية كافية من "+material.Key.MaterialName+"؛ هل ترغب في المتابعة على أية حال؟");
        if(request.Date!=(old?.Dto.Date??DateOnly.FromDateTime(DateTime.Today)))warnings.Add("تاريخ الفاتورة مختلف؛ هل ترغب في المتابعة بهذا التاريخ؟");
        return new(new(total,plan.AllocatedTotal,plan.Remaining,cost,computedRows,Totals(computedRows),warnings),plan,rate,accounts);
    }
    private static async Task DemandOpenPeriodAsync(SqlConnection connection,SqlTransaction transaction,DateOnly date,CancellationToken ct)
    {
        await using var command=Command("IF OBJECT_ID(N'dbo.tblLockProsesses',N'U') IS NOT NULL SELECT TOP 1 ID FROM dbo.tblLockProsesses WITH(UPDLOCK,HOLDLOCK) WHERE lockdate>=@date;",connection,transaction);command.Parameters.Add("@date",SqlDbType.Date).Value=date.ToDateTime(TimeOnly.MinValue);
        if(await command.ExecuteScalarAsync(ct) is not null and not DBNull)throw new ApiException(4098,"لا يمكن إتمام العملية بهذا التاريخ بسبب إقفال العمليات.","date",409);
    }
    private static void ConfirmDate(DailySalesWrite request,DateOnly? original)
    {if(request.Date!=(original??DateOnly.FromDateTime(DateTime.Today))&&!request.ConfirmDifferentDate)throw new ApiException(4091,"تاريخ الفاتورة مختلف؛ هل ترغب في المتابعة بهذا التاريخ؟","confirmDifferentDate",409);}
    private static void ConfirmStock(DailySalesWrite request,Computed value)
    {
        if(!request.ConfirmInsufficientStock&&value.Preview.Rows.GroupBy(r=>r.MaterialId).Any(g=>g.Sum(r=>r.SoldQuantity)>g.First().AvailableStock))throw new ApiException(4111,string.Join("\n",value.Preview.Warnings.Where(w=>w.StartsWith("ليس لديك"))),"confirmInsufficientStock",409);
    }
    private static async Task ConfirmDuplicateAsync(SqlConnection connection,SqlTransaction transaction,DailySalesWrite request,Computed value,UserContext user,CancellationToken ct)
    {
        if(request.ConfirmDuplicate)return;
        await using var command=Command("SELECT TOP 1 s.ID FROM dbo.tblStation_Entries s WITH(UPDLOCK,HOLDLOCK) INNER JOIN dbo.tblEntries e WITH(UPDLOCK,HOLDLOCK) ON e.ID=s.entryID WHERE e.DocType=@type AND e.TheDate>=@date AND e.TheDate<DATEADD(day,1,@date) AND s.currencyID=@currency AND s.thetimeID=@time AND s.billTotal=CONVERT(float,@total) AND ISNULL(CONVERT(nvarchar(max),s.note),N'')=@notes AND e.UserID=@user;",connection,transaction);
        command.Parameters.Add("@type",SqlDbType.NVarChar,50).Value=DocumentType;command.Parameters.Add("@date",SqlDbType.Date).Value=request.Date.ToDateTime(TimeOnly.MinValue);command.Parameters.Add("@currency",SqlDbType.BigInt).Value=request.CurrencyId;command.Parameters.Add("@time",SqlDbType.BigInt).Value=request.WorkTimeId;Decimal(command,"@total",value.Preview.BillTotal);command.Parameters.Add("@notes",SqlDbType.NVarChar,-1).Value=request.Notes;command.Parameters.Add("@user",SqlDbType.BigInt).Value=user.UserId;
        if(await command.ExecuteScalarAsync(ct) is not null and not DBNull)throw new ApiException(4099,"قد تكون فاتورة بهذه البيانات مضافة مسبقاً؛ هل ترغب في الإضافة على أية حال؟","confirmDuplicate",409);
    }
    private static async Task CheckCeilingsAsync(SqlConnection connection,SqlTransaction transaction,DailySalesWrite request,Computed value,UserContext user,long oldEntry,CancellationToken ct)
    {
        foreach(var posting in value.Plan.GetAccountingPostings().Where(p=>p.Amount<0).GroupBy(p=>p.AccountId))
        {
            await using var command=Command("SELECT TOP 1 (s.Amount+COALESCE((SELECT SUM(d.MCAmount) FROM dbo.tblEntriesDetails d WITH(HOLDLOCK) WHERE d.AccountID=@account AND d.ParentID<>@old),0))/CONVERT(float,@rate) FROM dbo.tblAccountsSlating s WITH(UPDLOCK,HOLDLOCK) WHERE s.AccountID=@account ORDER BY s.ID;",connection,transaction);
            command.Parameters.Add("@account",SqlDbType.BigInt).Value=posting.Key;command.Parameters.Add("@old",SqlDbType.BigInt).Value=oldEntry;command.Parameters.Add("@rate",SqlDbType.Float).Value=(double)value.Rate;
            var available=await command.ExecuteScalarAsync(ct);if(available is null or DBNull||Number(available)>=-posting.Sum(p=>p.Amount))continue;
            if(!AccountCeilingGuard.CanOverride(user))throw new ApiException(4032,"تجاوز هذا الحساب السقف المحدد له وليس لديك صلاحية تجاوزه.","payments",403);
            if(!request.ConfirmCreditLimit)throw new ApiException(4092,"تجاوز هذا الحساب السقف المحدد له؛ هل ترغب في المتابعة؟","confirmCreditLimit",409);
        }
    }
}
