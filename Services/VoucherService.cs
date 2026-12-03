using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;
using PetroX.Api.Features.Vouchers;
using PetroX.Api.Infrastructure;

namespace PetroX.Api.Services;

/// <summary>Same posting rules as frmSimpleTies, frmSpending and frmRecivingFound, with atomic writes.</summary>
public sealed class VoucherService(Db db)
{
    private static readonly JsonSerializerOptions Json = CreateJsonOptions();
    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new CanonicalDecimalConverter());
        return options;
    }
    private sealed class CanonicalDecimalConverter : JsonConverter<decimal>
    {
        public override decimal Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.GetDecimal();
        public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
            writer.WriteRawValue(value.ToString("G29", CultureInfo.InvariantCulture));
    }
    private sealed record Kind(string Key, string Table, string DocumentType, string Form, string HistoryType);
    private sealed record Accounts(long DebitId, string DebitName, long CreditId, string CreditName, double Rate);
    private sealed record Snapshot(VoucherDto Voucher, List<object?[]> Raw, List<Detail> Details);
    private sealed record Detail(long Id, decimal Amount, long CurrencyId, decimal McAmount, long AccountId);

    private static Kind Resolve(string kind) => kind switch
    {
        "simple" => new("simple", "tblSimpleTies", "قيد بسيط", "frmSimpleTies", "سند قيد بسيط"),
        "payment" => new("payment", "tblSpending", "صرف عملاء", "frmSpending", "سند صرف عملاء"),
        "receipt" => new("receipt", "tblReceiving", "قبض عملاء", "frmRecivingFound", "سند قبض عملاء"),
        _ => throw new ApiException(4000, "نوع السند غير صحيح.", "kind")
    };

    public static string FormName(string kind) => Resolve(kind).Form;

    public async Task<VoucherRequestState> RequestStateAsync(string key, UserContext actor, CancellationToken ct = default)
    {
        if (!Guid.TryParse(key, out var parsed)) throw new ApiException(4000, "معرّف الطلب غير صحيح.", "idempotencyKey");
        key = parsed.ToString("D");
        await using var connection = await db.OpenAsync(ct);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(ct);
        await using (var command = new SqlCommand("""
            DECLARE @result int;
            EXEC @result=sys.sp_getapplock @Resource=@resource,@LockMode='Shared',@LockOwner='Transaction',@LockTimeout=0;
            SELECT @result;
            """, connection, transaction))
        {
            command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value = $"petrox-api:{actor.UserId}:{key}";
            if (Convert.ToInt32(await command.ExecuteScalarAsync(ct)) < 0)
                return new VoucherRequestState("pending");
        }
        VoucherRequestState result;
        await using (var command = new SqlCommand("SELECT Action,ResponseJson FROM petrox_api.Requests WHERE UserId=@user AND RequestKey=@key;", connection, transaction))
        {
            command.Parameters.Add("@user", SqlDbType.BigInt).Value = actor.UserId;
            command.Parameters.Add("@key", SqlDbType.VarChar, 64).Value = key;
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) result = new VoucherRequestState("not_found");
            else
            {
                var action = Convert.ToString(reader["Action"]) ?? "";
                var parts = action.Split(':');
                if (parts.Length > 1) actor.Demand(Resolve(parts[1]).Form, "btnSearch");
                result = new VoucherRequestState("completed", JsonSerializer.Deserialize<JsonElement>(Convert.ToString(reader["ResponseJson"])!, Json));
            }
        }
        await transaction.CommitAsync(ct);
        return result;
    }

    public async Task<VoucherPage> ListAsync(string kind, UserContext actor, DateOnly? from = null, DateOnly? to = null,
        int page = 1, int pageSize = 30, bool mineOnly = false, CancellationToken ct = default)
    {
        var spec = Resolve(kind);
        actor.Demand(spec.Form, "btnSearch");
        if (page < 1 || pageSize is < 1 or > 100 || page > 1000000)
            throw new ApiException(4000, "رقم الصفحة أو حجمها غير صحيح.", "page");
        ValidateRange(from, to);
        await using var connection = await db.OpenAsync(ct);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var scopeUser = mineOnly || !CanSeeOtherUsers(actor) ? actor.UserId : 0;
        var clause = "e.DocType=@type AND (@user=0 OR d.UserID=@user)" +
                     (from.HasValue ? " AND e.TheDate>=@from" : "") + (to.HasValue && to != DateOnly.MaxValue ? " AND e.TheDate<DATEADD(day,1,@to)" : "");
        // ROW_NUMBER keeps pagination compatible with the existing SQL Server 2008 database.
        var query = $"""
            SELECT COUNT_BIG(*) FROM dbo.{spec.Table} d INNER JOIN dbo.tblEntries e ON e.ID=d.EntryID WHERE {clause};
            ;WITH rows AS (SELECT e.ID,ROW_NUMBER() OVER(ORDER BY CAST(e.TheDate AS date),e.DocNumber,e.ID) rn
             FROM dbo.{spec.Table} d INNER JOIN dbo.tblEntries e ON e.ID=d.EntryID WHERE {clause})
            SELECT ID FROM rows WHERE rn>@skip AND rn<=@skip+@take ORDER BY rn;
            """;
        long count;
        var ids = new List<long>();
        await using (var command = new SqlCommand(query, connection, transaction))
        {
            command.Parameters.Add("@type", SqlDbType.NVarChar, 50).Value = spec.DocumentType;
            command.Parameters.Add("@user", SqlDbType.BigInt).Value = scopeUser;
            if (from.HasValue) command.Parameters.Add("@from", SqlDbType.Date).Value = from.Value.ToDateTime(TimeOnly.MinValue);
            if (to.HasValue) command.Parameters.Add("@to", SqlDbType.Date).Value = to.Value.ToDateTime(TimeOnly.MinValue);
            command.Parameters.Add("@skip", SqlDbType.BigInt).Value = (long)(page - 1) * pageSize;
            command.Parameters.Add("@take", SqlDbType.Int).Value = pageSize;
            await using var reader = await command.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            count = reader.GetInt64(0);
            await reader.NextResultAsync(ct);
            while (await reader.ReadAsync(ct)) ids.Add(reader.GetInt64(0));
        }
        var items = new List<VoucherDto>();
        var referencesSupported = ids.Count > 0 && await HasReferencesAsync(connection, transaction, ct);
        foreach (var id in ids)
        {
            var snapshot = await ReadSnapshotAsync(connection, transaction, spec, id, false, ct, referencesSupported);
            if (snapshot is not null) items.Add(snapshot.Voucher);
        }
        await transaction.CommitAsync(ct);
        return new VoucherPage(items, page, pageSize, count, (long)page * pageSize < count);
    }

    public async Task<VoucherDto> GetAsync(string kind, long entryId, UserContext actor, CancellationToken ct = default)
    {
        var spec = Resolve(kind);
        actor.Demand(spec.Form, "btnSearch");
        await using var connection = await db.OpenAsync(ct);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var snapshot = await ReadSnapshotAsync(connection, transaction, spec, entryId, false, ct) ?? throw NotFound();
        DemandVisible(actor, snapshot.Voucher);
        await transaction.CommitAsync(ct);
        return snapshot.Voucher;
    }

    public async Task<VoucherDto> CreateAsync(string kind, VoucherWriteRequest request, UserContext actor, string key, CancellationToken ct = default)
    {
        var spec = Resolve(kind);
        actor.Demand(spec.Form, "btnAdd");
        ValidateWrite(request, spec);
        return await MutateAsync(key, "create:" + spec.Key, request, actor, async (connection, transaction) =>
        {
            await DemandOpenPeriodAsync(connection, transaction, request.Date, ct);
            DemandDateConfirmation(request, null);
            var accounts = await ValidateAccountsAsync(connection, transaction, request, spec, actor, ct);
            await CheckCeilingAsync(connection, transaction, request, spec, accounts, actor, 0, ct);
            await DemandDuplicateConfirmationAsync(connection, transaction, request, spec, accounts, actor, ct);
            var stamp = DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture);
            long entryId;
            await using (var command = new SqlCommand("""
                INSERT dbo.tblEntries(EntryNumber,DocNumber,DocType,DocID,TheDate,Notes,UserID,Debited,Prints,EnterTime,TheYear)
                VALUES(0,0,@type,0,@date,@notes,@user,1,'0',@stamp,@year);
                SELECT CONVERT(bigint,SCOPE_IDENTITY());
                """, connection, transaction))
            {
                AddCommon(command, request, actor, stamp);
                command.Parameters.Add("@type", SqlDbType.NVarChar, 50).Value = spec.DocumentType;
                entryId = Convert.ToInt64(await command.ExecuteScalarAsync(ct));
            }
            var documentId = await InsertDocumentAsync(connection, transaction, spec, request, actor, entryId, stamp, ct);
            await using (var command = new SqlCommand("UPDATE dbo.tblEntries SET EntryNumber=@doc,DocNumber=@doc,DocID=@doc WHERE ID=@entry;", connection, transaction))
            {
                command.Parameters.Add("@doc", SqlDbType.BigInt).Value = documentId;
                command.Parameters.Add("@entry", SqlDbType.BigInt).Value = entryId;
                await command.ExecuteNonQueryAsync(ct);
            }
            await WriteDetailsAsync(connection, transaction, request, actor, spec, accounts, entryId, stamp, false, ct);
            await WriteReferenceAsync(connection, transaction, spec, request, entryId, ct);
            var result = (await ReadSnapshotAsync(connection, transaction, spec, entryId, true, ct))!.Voucher;
            await WriteHistoryAsync(connection, transaction, spec, actor, "إضافة", null, result, ct);
            return result;
        }, ct);
    }

    public async Task<VoucherDto> EditAsync(string kind, long entryId, VoucherEditRequest request, UserContext actor, string key, CancellationToken ct = default)
    {
        var spec = Resolve(kind);
        actor.Demand(spec.Form, "btnEdit");
        ValidateWrite(request, spec);
        ValidateVersion(request.Version);
        return await MutateAsync(key, $"edit:{spec.Key}:{entryId}", request, actor, async (connection, transaction) =>
        {
            var previous = await ReadSnapshotAsync(connection, transaction, spec, entryId, true, ct) ?? throw NotFound();
            DemandVisible(actor, previous.Voucher);
            DemandVersion(request.Version, previous.Voucher.Version);
            await DemandOpenPeriodAsync(connection, transaction, previous.Voucher.Date, ct);
            if (request.Date != previous.Voucher.Date)
                await DemandOpenPeriodAsync(connection, transaction, request.Date, ct);
            if (!previous.Voucher.CanEdit)
                throw new ApiException(4095, "هذا السند يحتوي على تفاصيل تختلف عن السند البسيط؛ عدّله من البرنامج الرئيسي.", null, 409);
            DemandDateConfirmation(request, previous.Voucher.Date);
            var accounts = await ValidateAccountsAsync(connection, transaction, request, spec, actor, ct);
            await CheckCeilingAsync(connection, transaction, request, spec, accounts, actor, entryId, ct);
            var stamp = DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture);
            await using (var command = new SqlCommand("""
                UPDATE dbo.tblEntries SET TheDate=@date,Notes=@notes,UserID=@user,EnterTime=@stamp,TheYear=@year WHERE ID=@entry;
                """, connection, transaction))
            {
                AddCommon(command, request, actor, stamp);
                command.Parameters.Add("@entry", SqlDbType.BigInt).Value = entryId;
                await command.ExecuteNonQueryAsync(ct);
            }
            await UpdateDocumentAsync(connection, transaction, spec, request, actor, entryId, stamp, ct);
            await WriteDetailsAsync(connection, transaction, request, actor, spec, accounts, entryId, stamp, true, ct);
            await WriteReferenceAsync(connection, transaction, spec, request, entryId, ct);
            var result = (await ReadSnapshotAsync(connection, transaction, spec, entryId, true, ct))!.Voucher;
            await WriteHistoryAsync(connection, transaction, spec, actor, "تعديل", previous.Voucher, result, ct);
            return result;
        }, ct);
    }

    public async Task<VoucherDeleted> DeleteAsync(string kind, long entryId, VoucherDeleteRequest request, UserContext actor, string key, CancellationToken ct = default)
    {
        var spec = Resolve(kind);
        actor.Demand(spec.Form, "btnDelete");
        ValidateVersion(request.Version);
        if (!request.Confirmed) throw new ApiException(4090, "يجب تأكيد حذف السند أولاً.", "confirmed", 409);
        return await MutateAsync(key, $"delete:{spec.Key}:{entryId}", request, actor, async (connection, transaction) =>
        {
            var previous = await ReadSnapshotAsync(connection, transaction, spec, entryId, true, ct) ?? throw NotFound();
            DemandVisible(actor, previous.Voucher);
            DemandVersion(request.Version, previous.Voucher.Version);
            await DemandOpenPeriodAsync(connection, transaction, previous.Voucher.Date, ct);
            await WriteHistoryAsync(connection, transaction, spec, actor, "حذف", previous.Voucher, null, ct);
            var deleteReference = await HasReferencesAsync(connection, transaction, ct) ? "DELETE petrox_api.VoucherReferences WHERE EntryId=@entry; " : "";
            await using var command = new SqlCommand($"{deleteReference}DELETE dbo.{spec.Table} WHERE EntryID=@entry; DELETE dbo.tblEntriesDetails WHERE ParentID=@entry; DELETE dbo.tblEntries WHERE ID=@entry AND DocType=@type;", connection, transaction);
            command.Parameters.Add("@entry", SqlDbType.BigInt).Value = entryId;
            command.Parameters.Add("@type", SqlDbType.NVarChar, 50).Value = spec.DocumentType;
            await command.ExecuteNonQueryAsync(ct);
            return new VoucherDeleted(entryId);
        }, ct);
    }

    private async Task<T> MutateAsync<T>(string key, string action, object request, UserContext actor,
        Func<SqlConnection, SqlTransaction, Task<T>> execute, CancellationToken ct)
    {
        if (!Guid.TryParse(key, out var parsedKey)) throw new ApiException(4000, "معرّف الطلب مطلوب لمنع تكرار العملية.", "idempotencyKey");
        key = parsedKey.ToString("D");
        var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request, request.GetType(), Json));
        await using var connection = await db.OpenAsync(ct);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await using (var command = new SqlCommand("""
            DECLARE @result int;
            EXEC @result=sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
            SELECT @result;
            """, connection, transaction))
        {
            command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value = $"petrox-api:{actor.UserId}:{key}";
            if (Convert.ToInt32(await command.ExecuteScalarAsync(ct)) < 0)
                throw new ApiException(4096, "الطلب نفسه قيد التنفيذ؛ انتظر قليلاً ثم أعد المحاولة بالمعرّف نفسه.", null, 409);
        }
        await using (var command = new SqlCommand("SELECT RequestHash,Action,ResponseJson FROM petrox_api.Requests WITH (UPDLOCK,HOLDLOCK) WHERE UserId=@user AND RequestKey=@key;", connection, transaction))
        {
            command.Parameters.Add("@user", SqlDbType.BigInt).Value = actor.UserId;
            command.Parameters.Add("@key", SqlDbType.VarChar, 64).Value = key;
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                if (!CryptographicOperations.FixedTimeEquals((byte[])reader["RequestHash"], hash) || Convert.ToString(reader["Action"]) != action)
                    throw new ApiException(4093, "استُخدم معرّف الطلب لبيانات مختلفة؛ ابدأ طلباً جديداً.", "idempotencyKey", 409);
                var result = JsonSerializer.Deserialize<T>(Convert.ToString(reader["ResponseJson"])!, Json)!;
                await reader.DisposeAsync();
                await transaction.CommitAsync(CancellationToken.None);
                return result;
            }
        }
        var ceilingState = await AccountCeilingGuard.BeginAsync(connection, transaction, "voucher:" + action, ct);
        var outcome = await execute(connection, transaction);
        await AccountCeilingGuard.ValidateAsync(ceilingState, request, actor, connection, transaction, ct);
        await using (var command = new SqlCommand("""
            INSERT petrox_api.Requests(UserId,RequestKey,RequestHash,Action,ResponseJson,CreatedAt)
            VALUES(@user,@key,@hash,@action,@json,SYSUTCDATETIME());
            """, connection, transaction))
        {
            command.Parameters.Add("@user", SqlDbType.BigInt).Value = actor.UserId;
            command.Parameters.Add("@key", SqlDbType.VarChar, 64).Value = key;
            command.Parameters.Add("@hash", SqlDbType.Binary, 32).Value = hash;
            command.Parameters.Add("@action", SqlDbType.VarChar, 100).Value = action;
            command.Parameters.Add("@json", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(outcome, Json);
            await command.ExecuteNonQueryAsync(ct);
        }
        // Persist the request outcome atomically even if the HTTP connection disappears just before commit.
        await transaction.CommitAsync(CancellationToken.None);
        return outcome;
    }

    private static async Task<Accounts> ValidateAccountsAsync(SqlConnection connection, SqlTransaction transaction,
        VoucherWriteRequest request, Kind spec, UserContext actor, CancellationToken ct)
    {
        var debitId = spec.Key switch { "simple" => request.FromAccountId!.Value, "payment" => request.AccountId!.Value, _ => request.FundAccountId!.Value };
        var creditId = spec.Key switch { "simple" => request.ToAccountId!.Value, "payment" => request.FundAccountId!.Value, _ => request.AccountId!.Value };
        var debitDenied = await LookupService.LoadForbiddenAccountIdsAsync(connection, transaction, actor, "debit", ct);
        var creditDenied = await LookupService.LoadForbiddenAccountIdsAsync(connection, transaction, actor, "credit", ct);
        if ((spec.Key != "receipt" && debitDenied.Contains(debitId)) || (spec.Key != "payment" && creditDenied.Contains(creditId)))
            throw new ApiException(4030, "ليس لديك صلاحية استخدام هذا الحساب في هذا الحقل.", "accountId", 403);
        var names = new Dictionary<long, string>();
        await using (var command = new SqlCommand("""
            SELECT a.ID,a.AccountName,a.AccountNumber,a.AccountType,
              CASE WHEN EXISTS(SELECT 1 FROM dbo.tblAccounts parent WHERE parent.AccountNumber=a.FatherNumber) THEN 1 ELSE 0 END HasParent
            FROM dbo.tblAccounts a WITH (UPDLOCK,HOLDLOCK) WHERE a.ID IN (@debit,@credit) ORDER BY a.ID;
            """, connection, transaction))
        {
            command.Parameters.Add("@debit", SqlDbType.BigInt).Value = debitId;
            command.Parameters.Add("@credit", SqlDbType.BigInt).Value = creditId;
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var id = Convert.ToInt64(reader["ID"]);
                if (Convert.ToString(reader["AccountType"]) != "فرعي")
                    throw new ApiException(4000, "يجب اختيار حساب فرعي.", "accountId");
                if (Convert.ToInt32(reader["HasParent"]) != 1)
                    throw new ApiException(4000, "هذا الحساب غير مرتبط بحساب أب صحيح؛ صحح تهيئته من البرنامج الرئيسي أولاً.", "accountId");
                var name = Convert.ToString(reader["AccountName"]) ?? "";
                names[id] = name;
                if (request.FundAccountId == id && spec.Key != "simple")
                {
                    if (!(Convert.ToString(reader["AccountNumber"]) ?? "").StartsWith("1211", StringComparison.Ordinal))
                        throw new ApiException(4000, "الحساب المختار ليس من حسابات الصناديق.", "fundAccountId");
                    if (!string.IsNullOrEmpty(actor.PermissionGroupName) && actor.PermissionGroupName != "مدراء النظام" && name != actor.FundName)
                        throw new ApiException(4030, "ليس لديك صلاحية استخدام هذا الصندوق.", "fundAccountId", 403);
                }
            }
        }
        if (!names.ContainsKey(debitId) || !names.ContainsKey(creditId)) throw new ApiException(4000, "الحساب المحدد غير موجود.", "accountId");
        double rate;
        await using (var command = new SqlCommand("SELECT ExchangePrice FROM dbo.tblCurrencies WITH (HOLDLOCK) WHERE ID=@currency;", connection, transaction))
        {
            command.Parameters.Add("@currency", SqlDbType.BigInt).Value = request.CurrencyId;
            var value = await command.ExecuteScalarAsync(ct);
            if (value is null or DBNull) throw new ApiException(4000, "العملة المحددة غير موجودة.", "currencyId");
            rate = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            if (!double.IsFinite(rate) || rate <= 0) throw new ApiException(4000, "سعر صرف العملة غير صالح؛ راجع إعدادات العملات.", "currencyId");
            if (!double.IsFinite(rate * (double)request.Amount))
                throw new ApiException(4000, "المبلغ أو سعر الصرف أكبر من الحد المسموح.", "amount");
        }
        return new Accounts(debitId, names[debitId], creditId, names[creditId], rate);
    }

    private static async Task DemandOpenPeriodAsync(SqlConnection connection, SqlTransaction transaction, DateOnly date, CancellationToken ct)
    {
        // PetroX locks every operation on or before the recorded closing date.
        // Hold the range until commit so a concurrent closing cannot pass this check.
        await using var command = new SqlCommand("""
            IF OBJECT_ID(N'dbo.tblLockProsesses',N'U') IS NOT NULL
                SELECT TOP 1 ID FROM dbo.tblLockProsesses WITH (UPDLOCK,HOLDLOCK) WHERE lockdate>=@date;
            """, connection, transaction);
        command.Parameters.Add("@date", SqlDbType.Date).Value = date.ToDateTime(TimeOnly.MinValue);
        if (await command.ExecuteScalarAsync(ct) is not null and not DBNull)
            throw new ApiException(4098, "لا يمكن إتمام العملية بهذا التاريخ بسبب قيود إقفال العمليات.", "date", 409);
    }

    private static async Task DemandDuplicateConfirmationAsync(SqlConnection connection, SqlTransaction transaction,
        VoucherWriteRequest request, Kind spec, Accounts accounts, UserContext actor, CancellationToken ct)
    {
        if (request.ConfirmDuplicate) return;
        bool duplicate = request.SourceEntryId is > 0;
        if (!duplicate)
        {
            var amount = spec.Key == "simple" ? "d.Amount" : "d.PayAmount";
            var currency = spec.Key == "simple" ? "d.CurrencyID" : "d.PayCurrencyID";
            var handed = spec.Key == "simple" ? "" : " AND ISNULL(CONVERT(nvarchar(max),d.Monawalat),N'')=@handed";
            await using var command = new SqlCommand($"""
                SELECT TOP 1 e.ID
                FROM dbo.tblEntries e WITH (UPDLOCK,HOLDLOCK)
                INNER JOIN dbo.{spec.Table} d WITH (UPDLOCK,HOLDLOCK) ON d.EntryID=e.ID
                WHERE e.DocType=@type AND e.TheDate>=@date AND CONVERT(date,e.TheDate)=@date
                  AND {amount}=CONVERT(float,@amount) AND {currency}=@currency
                  AND d.FromAccountID=@from AND d.ToAccountID=@to
                  AND ISNULL(CONVERT(nvarchar(max),d.Notes),N'')=@notes{handed}
                  AND (@user=0 OR d.UserID=@user);
                """, connection, transaction);
            command.Parameters.Add("@type", SqlDbType.NVarChar, 50).Value = spec.DocumentType;
            command.Parameters.Add("@date", SqlDbType.Date).Value = request.Date.ToDateTime(TimeOnly.MinValue);
            AddDecimal(command, "@amount", request.Amount);
            command.Parameters.Add("@currency", SqlDbType.BigInt).Value = request.CurrencyId;
            command.Parameters.Add("@from", SqlDbType.BigInt).Value = accounts.DebitId;
            command.Parameters.Add("@to", SqlDbType.BigInt).Value = accounts.CreditId;
            command.Parameters.Add("@notes", SqlDbType.NVarChar, -1).Value = request.Notes;
            if (spec.Key != "simple") command.Parameters.Add("@handed", SqlDbType.NVarChar, 1500).Value = request.HandedBy;
            command.Parameters.Add("@user", SqlDbType.BigInt).Value = CanSeeOtherUsers(actor) ? 0 : actor.UserId;
            duplicate = await command.ExecuteScalarAsync(ct) is not null and not DBNull;
        }
        if (duplicate)
            throw new ApiException(4099, "قد يكون هذا السند مضافاً مسبقاً؛ هل ترغب بالإضافة على أية حال؟", "confirmDuplicate", 409);
    }

    private static async Task CheckCeilingAsync(SqlConnection connection, SqlTransaction transaction, VoucherWriteRequest request,
        Kind spec, Accounts accounts, UserContext actor, long editEntry, CancellationToken ct)
    {
        if (spec.Key != "payment") return;
        double? available = null;
        await using (var command = new SqlCommand("""
            SELECT TOP 1 (s.Amount+COALESCE(
              (SELECT SUM(d.MCAmount) FROM dbo.tblEntriesDetails d WITH (HOLDLOCK)
               WHERE d.AccountID=@account AND d.ParentID<>@edit),0))/@rate
            FROM dbo.tblAccountsSlating s WITH (UPDLOCK,HOLDLOCK) WHERE s.AccountID=@account ORDER BY s.ID;
            """, connection, transaction))
        {
            command.Parameters.Add("@account", SqlDbType.BigInt).Value = accounts.DebitId;
            command.Parameters.Add("@edit", SqlDbType.BigInt).Value = editEntry;
            command.Parameters.Add("@rate", SqlDbType.Float).Value = accounts.Rate;
            var value = await command.ExecuteScalarAsync(ct);
            if (value is not null and not DBNull) available = Convert.ToDouble(value, CultureInfo.InvariantCulture);
        }
        if (!available.HasValue || available.Value >= (double)request.Amount) return;
        var mayOverride = AccountCeilingGuard.CanOverride(actor);
        if (!mayOverride) throw new ApiException(4032, "تجاوز هذا الحساب السقف المحدد له، وليس لديك صلاحية تجاوزه.", "accountId", 403);
        if (!request.ConfirmCreditLimit)
            throw new ApiException(4092, "تجاوز هذا الحساب السقف المحدد له؛ هل ترغب في إضافة العملية على أي حال؟", "confirmCreditLimit", 409);
    }

    private static async Task<long> InsertDocumentAsync(SqlConnection connection, SqlTransaction transaction, Kind spec,
        VoucherWriteRequest request, UserContext actor, long entryId, string stamp, CancellationToken ct)
    {
        var sql = spec.Key == "simple" ? """
            INSERT dbo.tblSimpleTies(TheNumber,Amount,CurrencyID,FromAccountID,ToAccountID,TheDate,Notes,UserID,Prints,EnterTime,EntryID,TheYear)
            VALUES(@entry,CONVERT(float,@amount),@currency,@from,@to,@date,@notes,@user,'0',@stamp,@entry,@year);
            SELECT CONVERT(bigint,SCOPE_IDENTITY());
            """ : $"""
            INSERT dbo.{spec.Table}(TheNumber,ThePay,PayAmount,PayCurrencyID,AccountAmount,AccountCurrencyID,
              {(spec.Key == "payment" ? "FromAccountID" : "ToAccountID")},TheDate,Notes,Monawalat,
              {(spec.Key == "payment" ? "ToAccountID" : "FromAccountID")},ChequeNumber,ChequeDate,ChequeBank,UserID,Prints,EnterTime,EntryID,TheYear)
            VALUES(@entry,N'نقداً',CONVERT(float,@amount),@currency,CONVERT(float,@amount),@currency,@account,
              CONVERT(varchar(10),@date,23),@notes,@handed,@fund,'','','',@user,0,@stamp,@entry,@year);
            SELECT CONVERT(bigint,SCOPE_IDENTITY());
            """;
        await using var command = new SqlCommand(sql, connection, transaction);
        AddCommon(command, request, actor, stamp);
        AddDocumentParameters(command, request, spec, entryId);
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct));
    }

    private static async Task UpdateDocumentAsync(SqlConnection connection, SqlTransaction transaction, Kind spec,
        VoucherWriteRequest request, UserContext actor, long entryId, string stamp, CancellationToken ct)
    {
        var sql = spec.Key == "simple" ? """
            UPDATE dbo.tblSimpleTies SET Amount=CONVERT(float,@amount),CurrencyID=@currency,FromAccountID=@from,ToAccountID=@to,
              TheDate=@date,Notes=@notes,UserID=@user,EnterTime=@stamp,TheYear=@year WHERE EntryID=@entry;
            """ : $"""
            UPDATE dbo.{spec.Table} SET PayAmount=CONVERT(float,@amount),PayCurrencyID=@currency,
              AccountAmount=CONVERT(float,@amount),AccountCurrencyID=@currency,
              {(spec.Key == "payment" ? "FromAccountID" : "ToAccountID")}=@account,
              {(spec.Key == "payment" ? "ToAccountID" : "FromAccountID")}=@fund,
              TheDate=CONVERT(varchar(10),@date,23),Notes=@notes,Monawalat=@handed,UserID=@user,EnterTime=@stamp,TheYear=@year WHERE EntryID=@entry;
            """;
        await using var command = new SqlCommand(sql, connection, transaction);
        AddCommon(command, request, actor, stamp);
        AddDocumentParameters(command, request, spec, entryId);
        if (await command.ExecuteNonQueryAsync(ct) != 1) throw new ApiException(4095, "لا يمكن تعديل سند يحتوي على أكثر من سجل مستند واحد.", null, 409);
    }

    private static async Task WriteDetailsAsync(SqlConnection connection, SqlTransaction transaction, VoucherWriteRequest request,
        UserContext actor, Kind spec, Accounts accounts, long entryId, string stamp, bool edit, CancellationToken ct)
    {
        var handed = string.IsNullOrWhiteSpace(request.HandedBy) ? "" : " مناولة " + request.HandedBy;
        var debitNotes = spec.Key switch
        {
            "simple" => "عليكم الى حساب " + accounts.CreditName + " " + request.Notes,
            "receipt" => "قبض الى حساب " + accounts.CreditName + handed + " " + request.Notes,
            _ => "صرف من حسابكم " + handed + " " + request.Notes
        };
        var creditNotes = spec.Key switch
        {
            "simple" => "لكم من حساب " + accounts.DebitName + " " + request.Notes,
            "receipt" => "قبض الى حسابكم توريد في " + accounts.DebitName + handed + " " + request.Notes,
            _ => "صرف من حساب " + accounts.DebitName + handed + " " + request.Notes
        };
        foreach (var debit in new[] { true, false })
        {
            var sql = edit ? $"""
                UPDATE dbo.tblEntriesDetails SET Amount={(debit ? "-" : "")}CONVERT(float,@amount),CurrencyID=@currency,
                  MCAmount={(debit ? "-" : "")}(CONVERT(float,@amount)*CONVERT(float,@rate)),AccountID=@account,Notes=@detailNotes,
                  UserID=@user,EnterTime=@stamp WHERE ParentID=@entry AND Amount{(debit ? "<" : ">")}0;
                """ : $"""
                INSERT dbo.tblEntriesDetails(ParentID,Amount,CurrencyID,MCAmount,AccountID,Notes,CostCenterID,UserID,EnterTime)
                VALUES(@entry,{(debit ? "-" : "")}CONVERT(float,@amount),@currency,
                  {(debit ? "-" : "")}(CONVERT(float,@amount)*CONVERT(float,@rate)),@account,@detailNotes,0,@user,@stamp);
                """;
            await using var command = new SqlCommand(sql, connection, transaction);
            AddCommon(command, request, actor, stamp);
            command.Parameters.Add("@rate", SqlDbType.Float).Value = accounts.Rate;
            command.Parameters.Add("@entry", SqlDbType.BigInt).Value = entryId;
            command.Parameters.Add("@account", SqlDbType.BigInt).Value = debit ? accounts.DebitId : accounts.CreditId;
            command.Parameters.Add("@detailNotes", SqlDbType.NVarChar, -1).Value = debit ? debitNotes : creditNotes;
            if (await command.ExecuteNonQueryAsync(ct) != 1) throw new ApiException(4095, "تفاصيل القيد غير متوافقة مع السند؛ لم تُحفظ أي تغييرات.", null, 409);
        }
    }

    private static async Task<bool> HasReferencesAsync(SqlConnection connection, SqlTransaction? transaction, CancellationToken ct)
    {
        await using var command = new SqlCommand("SELECT CASE WHEN OBJECT_ID(N'petrox_api.VoucherReferences',N'U') IS NULL THEN 0 ELSE 1 END;", connection, transaction);
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture) == 1;
    }

    private static async Task<Snapshot?> ReadSnapshotAsync(SqlConnection connection, SqlTransaction? transaction,
        Kind spec, long entryId, bool locked, CancellationToken ct, bool? referencesSupported = null)
    {
        if (entryId <= 0) throw NotFound();
        var hint = locked ? " WITH (UPDLOCK,HOLDLOCK)" : "";
        var amount = spec.Key == "simple" ? "d.Amount" : "d.PayAmount";
        var currency = spec.Key == "simple" ? "d.CurrencyID" : "d.PayCurrencyID";
        var handed = spec.Key == "simple" ? "CAST('' AS varchar(1))" : "d.Monawalat";
        var paymentMethod = spec.Key == "simple" ? "CAST('' AS nvarchar(1))" : "d.ThePay";
        var extras = spec.Key == "simple" ? "NULL AccountAmount,NULL AccountCurrencyId" : "d.AccountAmount,d.AccountCurrencyID AccountCurrencyId";
        var hasReferences = referencesSupported ?? await HasReferencesAsync(connection, transaction, ct);
        var reference = hasReferences ? "COALESCE(vr.ReferenceNumber,N'')" : "CAST(N'' AS nvarchar(100))";
        var referenceJoin = hasReferences ? "LEFT JOIN petrox_api.VoucherReferences vr ON vr.EntryId=e.ID" : "";
        var sql = $"""
            SELECT e.ID EntryId,d.ID DocumentId,e.DocNumber DocumentNumber,d.TheNumber LegacyNumber,e.DocType DocumentType,
              e.TheDate DocumentDate,{amount} DocumentAmount,{currency} CurrencyId,c.CurrencyName,
              d.FromAccountID,fa.AccountName FromName,d.ToAccountID,ta.AccountName ToName,d.Notes DocumentNotes,
              {handed} HandedBy,{paymentMethod} PaymentMethod,d.UserID DocumentUserId,u.UserName,d.Prints DocumentPrints,d.EnterTime DocumentEnterTime,e.Debited,
              {extras},{reference} ReferenceNumber,e.*,d.*
            FROM dbo.tblEntries e{hint} INNER JOIN dbo.{spec.Table} d{hint} ON d.EntryID=e.ID
            INNER JOIN dbo.tblCurrencies c ON c.ID={currency}
            INNER JOIN dbo.tblAccounts fa ON fa.ID=d.FromAccountID
            INNER JOIN dbo.tblAccounts ta ON ta.ID=d.ToAccountID
            INNER JOIN dbo.tblUsers u ON u.ID=d.UserID
            {referenceJoin}
            WHERE e.ID=@entry AND e.DocType=@type;
            SELECT * FROM dbo.tblEntriesDetails{hint} WHERE ParentID=@entry ORDER BY ID;
            """;
        var raw = new List<object?[]>();
        var details = new List<Detail>();
        VoucherDto voucher;
        await using var command = new SqlCommand(sql, connection, transaction);
        command.Parameters.Add("@entry", SqlDbType.BigInt).Value = entryId;
        command.Parameters.Add("@type", SqlDbType.NVarChar, 50).Value = spec.DocumentType;
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        raw.Add(ReadRaw(reader));
        var from = Long(reader["FromAccountID"]);
        var to = Long(reader["ToAccountID"]);
        var fromName = Text(reader["FromName"]);
        var toName = Text(reader["ToName"]);
        voucher = new VoucherDto
        {
            Kind = spec.Key, EntryId = entryId, DocumentId = Long(reader["DocumentId"]), DocumentNumber = Long(reader["DocumentNumber"]),
            LegacyNumber = Long(reader["LegacyNumber"]), DocumentType = Text(reader["DocumentType"]),
            ReferenceNumber = Text(reader["ReferenceNumber"]),
            PaymentMethod = Text(reader["PaymentMethod"]),
            Date = DateOnly.FromDateTime(Convert.ToDateTime(reader["DocumentDate"], CultureInfo.InvariantCulture)),
            Amount = Number(reader["DocumentAmount"]), CurrencyId = Long(reader["CurrencyId"]), CurrencyName = Text(reader["CurrencyName"]),
            FromAccountId = from, ToAccountId = to, FromAccountName = fromName, ToAccountName = toName,
            AccountId = spec.Key == "simple" ? null : spec.Key == "payment" ? from : to,
            AccountName = spec.Key == "simple" ? null : spec.Key == "payment" ? fromName : toName,
            FundAccountId = spec.Key == "simple" ? null : spec.Key == "payment" ? to : from,
            FundAccountName = spec.Key == "simple" ? null : spec.Key == "payment" ? toName : fromName,
            AccountAmount = reader["AccountAmount"] is DBNull ? null : Number(reader["AccountAmount"]),
            AccountCurrencyId = reader["AccountCurrencyId"] is DBNull ? null : Long(reader["AccountCurrencyId"]),
            Notes = Text(reader["DocumentNotes"]), HandedBy = Text(reader["HandedBy"]), UserId = Long(reader["DocumentUserId"]),
            UserName = Text(reader["UserName"]), Prints = Long(reader["DocumentPrints"]), EnterTime = Text(reader["DocumentEnterTime"]),
            Posted = Long(reader["Debited"]) == 1
        };
        var documentRows = 1;
        while (await reader.ReadAsync(ct)) { documentRows++; raw.Add(ReadRaw(reader)); }
        var singleDocument = documentRows == 1;
        await reader.NextResultAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            raw.Add(ReadRaw(reader));
            details.Add(new Detail(Long(reader["ID"]), Number(reader["Amount"]), Long(reader["CurrencyID"]), Number(reader["MCAmount"]), Long(reader["AccountID"])));
        }
        var debit = details.Where(x => x.Amount < 0).ToList();
        var credit = details.Where(x => x.Amount > 0).ToList();
        var canEdit = singleDocument && voucher.Amount > 0 && details.Count == 2 && debit.Count == 1 && credit.Count == 1 &&
                      debit[0].AccountId == from && credit[0].AccountId == to && debit[0].Amount == -voucher.Amount && credit[0].Amount == voucher.Amount &&
                      details.All(x => x.CurrencyId == voucher.CurrencyId) &&
                      (voucher.AccountCurrencyId is null || voucher.AccountCurrencyId == voucher.CurrencyId) &&
                      (voucher.AccountAmount is null || voucher.AccountAmount == voucher.Amount);
        var version = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(raw, Json)));
        voucher = voucher with { Version = version, CanEdit = canEdit };
        return new Snapshot(voucher, raw, details);
    }

    private static async Task WriteHistoryAsync(SqlConnection connection, SqlTransaction transaction, Kind spec,
        UserContext actor, string action, VoucherDto? previous, VoucherDto? next, CancellationToken ct)
    {
        var voucher = next ?? previous!;
        const string columns = "الرقم$نوع المستند$التاريخ$المبلغ$العملة$من حساب$الى حساب$ملاحظات$مناولة$المستخدم$رقم العملية";
        string Describe(VoucherDto? v) => v is null ? "" : TrimHistory(string.Join("$", v.DocumentId, v.DocumentType,
            v.Date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture), v.Amount.ToString(CultureInfo.InvariantCulture),
            v.CurrencyName, v.FromAccountName, v.ToAccountName, v.Notes, v.HandedBy, v.UserName, v.EntryId));
        await using var command = new SqlCommand("""
            INSERT dbo.tblHistory(DocID,OpType,DocType,columnsname,Description,DescriptionNew,TheDate,UserID,EnterTime)
            VALUES(@doc,@operation,@type,@columns,@old,@new,@date,@user,@stamp);
            """, connection, transaction);
        command.Parameters.Add("@doc", SqlDbType.BigInt).Value = voucher.DocumentId;
        command.Parameters.Add("@operation", SqlDbType.NVarChar, 50).Value = action;
        command.Parameters.Add("@type", SqlDbType.NVarChar, 50).Value = spec.HistoryType;
        command.Parameters.Add("@columns", SqlDbType.NVarChar, 3000).Value = columns;
        command.Parameters.Add("@old", SqlDbType.NVarChar, 3000).Value = Describe(previous ?? next);
        command.Parameters.Add("@new", SqlDbType.NVarChar, 3000).Value = action == "تعديل" ? Describe(next) : "";
        command.Parameters.Add("@date", SqlDbType.Date).Value = voucher.Date.ToDateTime(TimeOnly.MinValue);
        command.Parameters.Add("@user", SqlDbType.BigInt).Value = actor.UserId;
        command.Parameters.Add("@stamp", SqlDbType.VarChar, 30).Value = DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static string TrimHistory(string value) => value.Length <= 3000 ? value : value[..2997] + "...";
    private static object?[] ReadRaw(SqlDataReader reader)
    {
        var values = new object[reader.FieldCount];
        reader.GetValues(values);
        return values.Select(v => v is DBNull ? null : v).ToArray();
    }
    private static long Long(object value) => value is DBNull || !long.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? 0 : number;
    private static decimal Number(object value) => value is DBNull ? 0 : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
    private static string Text(object value) => value is DBNull ? "" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
    private static void AddDecimal(SqlCommand command, string name, decimal value)
    {
        var parameter = command.Parameters.Add(name, SqlDbType.Decimal);
        parameter.Precision = 28;
        parameter.Scale = 8;
        parameter.Value = value;
    }
    private static void AddCommon(SqlCommand command, VoucherWriteRequest request, UserContext actor, string stamp)
    {
        command.Parameters.Add("@date", SqlDbType.Date).Value = request.Date.ToDateTime(TimeOnly.MinValue);
        command.Parameters.Add("@notes", SqlDbType.NVarChar, -1).Value = request.Notes;
        command.Parameters.Add("@user", SqlDbType.BigInt).Value = actor.UserId;
        command.Parameters.Add("@stamp", SqlDbType.VarChar, 25).Value = stamp;
        command.Parameters.Add("@year", SqlDbType.Int).Value = request.Date.Year;
        command.Parameters.Add("@currency", SqlDbType.BigInt).Value = request.CurrencyId;
        AddDecimal(command, "@amount", request.Amount);
    }
    private static void AddDocumentParameters(SqlCommand command, VoucherWriteRequest request, Kind spec, long entryId)
    {
        command.Parameters.Add("@entry", SqlDbType.BigInt).Value = entryId;
        if (spec.Key == "simple")
        {
            command.Parameters.Add("@from", SqlDbType.BigInt).Value = request.FromAccountId!.Value;
            command.Parameters.Add("@to", SqlDbType.BigInt).Value = request.ToAccountId!.Value;
        }
        else
        {
            command.Parameters.Add("@account", SqlDbType.BigInt).Value = request.AccountId!.Value;
            command.Parameters.Add("@fund", SqlDbType.BigInt).Value = request.FundAccountId!.Value;
            command.Parameters.Add("@handed", SqlDbType.NVarChar, 1500).Value = request.HandedBy;
        }
    }
    private static async Task WriteReferenceAsync(SqlConnection connection, SqlTransaction transaction,
        Kind spec, VoucherWriteRequest request, long entryId, CancellationToken ct)
    {
        // Omitted by older clients: retain an existing reference on edit.
        if (spec.Key != "simple" || request.ReferenceNumber is null) return;
        if (!await HasReferencesAsync(connection, transaction, ct))
        {
            if (request.ReferenceNumber.Length == 0) return;
            throw new ApiException(5030, "حفظ رقم المرجع يتطلب تهيئة جدول مراجع السندات بواسطة مسؤول قاعدة البيانات. لم يُحفظ القيد.", "referenceNumber", 503);
        }
        await using var command = new SqlCommand("""
            IF @reference=N'' DELETE petrox_api.VoucherReferences WHERE EntryId=@entry;
            ELSE BEGIN
                UPDATE petrox_api.VoucherReferences SET ReferenceNumber=@reference WHERE EntryId=@entry;
                IF @@ROWCOUNT=0 INSERT petrox_api.VoucherReferences(EntryId,ReferenceNumber) VALUES(@entry,@reference);
            END;
            """, connection, transaction);
        command.Parameters.Add("@entry", SqlDbType.BigInt).Value = entryId;
        command.Parameters.Add("@reference", SqlDbType.NVarChar, 50).Value = request.ReferenceNumber;
        await command.ExecuteNonQueryAsync(ct);
    }
    private static void ValidateWrite(VoucherWriteRequest request, Kind spec)
    {
        if (request.Date.Year < 1753) throw new ApiException(4000, "تاريخ السند غير صحيح.", "date");
        if (request.Amount <= 0 || request.Amount > 9999999999999999999m || decimal.Round(request.Amount, 8) != request.Amount)
            throw new ApiException(4000, "أدخل مبلغاً موجباً لا يتجاوز ثماني خانات عشرية.", "amount");
        if (request.CurrencyId <= 0) throw new ApiException(4000, "يجب اختيار العملة.", "currencyId");
        if (request.ReferenceNumber is { } reference && (reference.Length > 50 || reference.Any(c => c < '0' || c > '9')))
            throw new ApiException(4000, "رقم المرجع يجب أن يحتوي أرقاماً فقط ولا يتجاوز 50 خانة.", "referenceNumber");
        if (request.SourceEntryId is <= 0) throw new ApiException(4000, "رقم السند المصدر غير صحيح.", "sourceEntryId");
        if (request.Notes is null || request.Notes.Length > 100000 || request.HandedBy is null || request.HandedBy.Length > 1500)
            throw new ApiException(4000, "الملاحظات أو نص المناولة أكبر من الحد المسموح.", "notes");
        var first = spec.Key == "simple" ? request.FromAccountId : request.AccountId;
        var second = spec.Key == "simple" ? request.ToAccountId : request.FundAccountId;
        if (first is null or <= 0 || second is null or <= 0)
            throw new ApiException(4000, "يجب اختيار الحسابات المطلوبة للسند.", "accountId");
        if (first == second) throw new ApiException(4000, "يجب أن يختلف حساب الطرف الأول عن حساب الطرف الثاني.", "accountId");
    }
    private static void ValidateRange(DateOnly? from, DateOnly? to)
    {
        if (from?.Year < 1753 || to?.Year < 1753 || (from.HasValue && to.HasValue && from > to))
            throw new ApiException(4000, "الفترة المحددة غير صحيحة.", "from");
    }
    private static void ValidateVersion(string? version)
    {
        if (version is null || version.Length != 64 || !version.All(Uri.IsHexDigit))
            throw new ApiException(4000, "يجب جلب أحدث نسخة من السند قبل تعديله أو حذفه.", "version");
    }
    private static void DemandVersion(string version, string current)
    {
        if (!string.Equals(version, current, StringComparison.OrdinalIgnoreCase))
            throw new ApiException(4094, "تغير هذا السند في تطبيق آخر؛ حدّث بياناته قبل المتابعة.", "version", 409);
    }
    private static void DemandDateConfirmation(VoucherWriteRequest request, DateOnly? previous)
    {
        if (request.Date != (previous ?? DateOnly.FromDateTime(DateTime.Today)) && !request.ConfirmDifferentDate)
            throw new ApiException(4091, "تاريخ السند مختلف؛ هل ترغب في المتابعة بهذا التاريخ؟", "confirmDifferentDate", 409);
    }
    private static bool CanSeeOtherUsers(UserContext actor) => actor.UserId == 3 || actor.Permissions.Any(x => x.ControlName == "tS_chkUser" && x.Allowed);
    private static void DemandVisible(UserContext actor, VoucherDto voucher)
    {
        if (!CanSeeOtherUsers(actor) && voucher.UserId != actor.UserId)
            throw new ApiException(4030, "ليس لديك صلاحية الاطلاع على سندات مستخدم آخر.", null, 403);
    }
    private static ApiException NotFound() => new(4040, "السند المحدد غير موجود أو تم حذفه.", "entryId", 404);
}
