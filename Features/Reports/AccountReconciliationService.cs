using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;

namespace PetroX.Api.Features.Reports;

public sealed record AccountReconciliationWrite(long EntryId, long AccountId, long CurrencyId, string Version = "", bool Confirm = false, bool ConfirmDuplicate = false);
public sealed record AccountReconciliationSnapshot(long EntryId, long AccountId, long CurrencyId, string Balance, string State, bool IsMatched, string Version);

/// <summary>The statement's match/unmatch command; balances and identity come from the posted ledger.</summary>
public sealed class AccountReconciliationService(Db db, BackendWriteRunner writes)
{
    public async Task<AccountReconciliationSnapshot> DraftAsync(long entryId, long accountId, long currencyId, UserContext actor, CancellationToken ct)
    {
        actor.Demand("frmAccountsReports", "btnEditDoc2"); Validate(entryId,accountId,currencyId);
        await using var c = await db.OpenAsync(ct);
        await using var t = (SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await BackendWriteRunner.LockAsync(c,t,"Station_System.TankDailySales.events",ct);
        var result = await ReadAsync(c,t,entryId,accountId,currencyId,actor,ct);
        await t.CommitAsync(ct); return result.Snapshot;
    }

    public Task<AccountReconciliationSnapshot> SaveAsync(AccountReconciliationWrite r, bool match, UserContext actor, string key, CancellationToken ct)
    {
        actor.Demand("frmAccountsReports","btnEditDoc2"); Validate(r.EntryId,r.AccountId,r.CurrencyId);
        if(!r.Confirm) throw new ApiException(4000,"تأكيد المطابقة أو إلغائها مطلوب.","confirm");
        return writes.ExecuteAsync(actor,match?"account-statement:match:create":"account-statement:match:delete",key,r,async(c,t,token)=>
        {
            await BackendWriteRunner.LockAsync(c,t,"Station_System.TankDailySales.events",token);
            var current = await ReadAsync(c,t,r.EntryId,r.AccountId,r.CurrencyId,actor,token);
            BackendSql.DemandVersion(r.Version,current.Snapshot.Version);
            if(match && current.Snapshot.IsMatched) throw new ApiException(4094,"الحركة مطابقة بالفعل؛ حدّث الكشف.","entryId",409);
            if(!match && !current.Snapshot.IsMatched) throw new ApiException(4090,"لا توجد مطابقة لهذه الحركة؛ حدّث الكشف.","entryId",409);
            using var command = BackendSql.Command(c,t,match
                ? "INSERT dbo.tblConforming(EntryID,AccountID,Balance,CurrencyID,State,TheDate,Notes,UserID,EnterTime) VALUES(@entry,@account,@balance,@currency,@state,@date,N'',@actor,@stamp);"
                : "DELETE dbo.tblConforming WHERE EntryID=@entry AND AccountID=@account AND CurrencyID=@currency;");
            BackendSql.Parameter(command,"@entry",SqlDbType.BigInt,r.EntryId);
            BackendSql.Parameter(command,"@account",SqlDbType.BigInt,r.AccountId);
            BackendSql.Parameter(command,"@currency",SqlDbType.BigInt,r.CurrencyId);
            BackendSql.Parameter(command,"@balance",SqlDbType.Decimal,decimal.Abs(current.SignedBalance));
            BackendSql.Parameter(command,"@state",SqlDbType.NVarChar,current.Snapshot.State,20);
            BackendSql.Parameter(command,"@date",SqlDbType.DateTime,current.Date);
            BackendSql.Parameter(command,"@actor",SqlDbType.BigInt,actor.UserId);
            BackendSql.Parameter(command,"@stamp",SqlDbType.VarChar,DateTime.Now.ToString("s",CultureInfo.InvariantCulture),50);
            await command.ExecuteNonQueryAsync(token);
            return (await ReadAsync(c,t,r.EntryId,r.AccountId,r.CurrencyId,actor,token)).Snapshot;
        },["reports"],ct);
    }

    private static void Validate(long entry,long account,long currency)
    { BackendSql.PositiveId(entry,"entryId");BackendSql.PositiveId(account,"accountId");BackendSql.PositiveId(currency,"currencyId"); }

    private sealed record LedgerState(AccountReconciliationSnapshot Snapshot,decimal SignedBalance,DateTime Date);
    private static async Task<LedgerState> ReadAsync(SqlConnection c,SqlTransaction t,long entry,long account,long currency,UserContext actor,CancellationToken ct)
    {
        if((await PetroX.Api.Services.LookupService.LoadForbiddenAccountIdsAsync(c,t,actor,"report",ct)).Contains(account))
            throw new ApiException(4031,"ليس لديك صلاحية هذا الحساب.","accountId",403);
        using var target=BackendSql.Command(c,t,"SELECT e.TheDate FROM dbo.tblEntries e WITH(HOLDLOCK) WHERE e.ID=@entry AND e.Debited=1 AND EXISTS(SELECT 1 FROM dbo.tblEntriesDetails d WHERE d.ParentID=e.ID AND d.AccountID=@account AND d.CurrencyID=@currency) AND EXISTS(SELECT 1 FROM dbo.tblAccounts a WHERE a.ID=@account AND a.AccountType=N'فرعي') AND EXISTS(SELECT 1 FROM dbo.tblCurrencies WHERE ID=@currency);");
        BackendSql.Parameter(target,"@entry",SqlDbType.BigInt,entry);BackendSql.Parameter(target,"@account",SqlDbType.BigInt,account);BackendSql.Parameter(target,"@currency",SqlDbType.BigInt,currency);
        var rawDate=await target.ExecuteScalarAsync(ct);
        if(rawDate is null or DBNull)throw new ApiException(4040,"الحركة المرحلة للحساب والعملة المحددين غير موجودة.","entryId",404);
        var date=Convert.ToDateTime(rawDate,CultureInfo.InvariantCulture);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(new{entry,account,currency,date}));
        using var ledger=BackendSql.Command(c,t,"SELECT e.ID,e.TheDate,e.DocType,e.DocID,d.ID,CONVERT(decimal(28,4),d.Amount) AS Amount FROM dbo.tblEntries e WITH(HOLDLOCK) JOIN dbo.tblEntriesDetails d WITH(HOLDLOCK) ON d.ParentID=e.ID WHERE d.AccountID=@account AND d.CurrencyID=@currency AND e.Debited=1 AND (e.TheDate<@date OR (e.TheDate=@date AND e.ID<=@entry)) ORDER BY e.TheDate,e.ID,d.ID;");
        BackendSql.Parameter(ledger,"@entry",SqlDbType.BigInt,entry);BackendSql.Parameter(ledger,"@account",SqlDbType.BigInt,account);BackendSql.Parameter(ledger,"@currency",SqlDbType.BigInt,currency);BackendSql.Parameter(ledger,"@date",SqlDbType.DateTime,date);
        decimal balance=0;
        await using(var reader=await ledger.ExecuteReaderAsync(ct))
        while(await reader.ReadAsync(ct))
        {
            if(reader.IsDBNull(5))throw new ApiException(4096,"توجد حركة برصيد غير صالح؛ أصلح بياناتها قبل المطابقة.","entryId",409);
            balance+=reader.GetDecimal(5);
            hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(Enumerable.Range(0,reader.FieldCount).Select(i=>reader.IsDBNull(i)?null:reader.GetValue(i)).ToArray()));
        }
        using var matches=BackendSql.Command(c,t,"SELECT ID,EntryID,AccountID,Balance,CurrencyID,State,TheDate,Notes,UserID,EnterTime FROM dbo.tblConforming WITH(UPDLOCK,HOLDLOCK) WHERE EntryID=@entry AND AccountID=@account AND CurrencyID=@currency ORDER BY ID;");
        BackendSql.Parameter(matches,"@entry",SqlDbType.BigInt,entry);BackendSql.Parameter(matches,"@account",SqlDbType.BigInt,account);BackendSql.Parameter(matches,"@currency",SqlDbType.BigInt,currency);
        bool matched=false;
        await using(var reader=await matches.ExecuteReaderAsync(ct))
        while(await reader.ReadAsync(ct))
        {matched=true;hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(Enumerable.Range(0,reader.FieldCount).Select(i=>reader.IsDBNull(i)?null:reader.GetValue(i)).ToArray()));}
        var snapshot=new AccountReconciliationSnapshot(entry,account,currency,decimal.Abs(balance).ToString(CultureInfo.InvariantCulture),balance>0?"له":balance<0?"عليه":"صفر",matched,Convert.ToHexString(hash.GetHashAndReset()));
        return new(snapshot,balance,date);
    }
}
