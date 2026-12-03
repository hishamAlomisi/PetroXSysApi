using System.Collections.Concurrent;
using System.Data;
using System.Data.SqlTypes;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using PetroX.Api.Features.Messages;
using PetroX.Api.Infrastructure;

namespace PetroX.Api.Services;

public sealed class MessageService(Db db, AuthService auth, IWebHostEnvironment environment)
{
    public const int LeaseSeconds = 300;
    private static readonly SemaphoreSlim SchemaLock = new(1, 1);
    private static readonly ConcurrentDictionary<string, bool> Initialized = new();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private sealed record Device(string Id, long UserId);
    private sealed record Lease(string DeviceId, string Version, string Token, DateTime ExpiresAt, bool Completed);

    public static void DemandMessaging(UserContext actor)
    {
        actor.Demand("frm_AccountNotifications");
        if (actor.PermissionGroupName == "مدراء النظام" || actor.Permissions.Any(p => p.Allowed &&
            p.ObjectName.Equals("frm_AccountNotifications", StringComparison.OrdinalIgnoreCase))) return;
        throw new ApiException(4030, "تفعيل جهاز الإشعارات يتطلب صلاحية إدارة إشعارات الحسابات.", null, 403);
    }

    public async Task<MessageDeviceDto> EnrollAsync(UserContext actor, string? name, CancellationToken ct = default)
    {
        DemandMessaging(actor);
        if (name?.Length > 100) throw Invalid("اسم الجهاز طويل.", "name");
        await using var c = await OpenAsync(ct);
        var id = Guid.NewGuid().ToString("N");
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        await using var cmd = new SqlCommand("INSERT petrox_api.MessageDevices(DeviceId,UserId,DeviceName,TokenHash) VALUES(@id,@user,@name,@hash);", c);
        cmd.Parameters.Add("@id", SqlDbType.VarChar, 32).Value = id;
        cmd.Parameters.Add("@user", SqlDbType.BigInt).Value = actor.UserId;
        cmd.Parameters.Add("@name", SqlDbType.NVarChar, 100).Value = name?.Trim() ?? "PetroX Android";
        cmd.Parameters.Add("@hash", SqlDbType.Binary, 32).Value = Hash(token);
        await cmd.ExecuteNonQueryAsync(ct);
        return new(id, token);
    }

    public async Task RevokeAsync(UserContext actor, string deviceId, CancellationToken ct = default)
    {
        DemandMessaging(actor);
        if (!Guid.TryParseExact(deviceId, "N", out _)) throw Invalid("معرف الجهاز غير صالح.", "deviceId");
        await using var c = await OpenAsync(ct);
        await using var cmd = new SqlCommand("UPDATE petrox_api.MessageDevices SET Revoked=1 WHERE DeviceId=@id AND (UserId=@user OR @admin=1); DELETE l FROM petrox_api.MessageLeases l INNER JOIN petrox_api.MessageDevices d ON d.DeviceId=l.DeviceId WHERE d.DeviceId=@id AND d.Revoked=1 AND l.Completed=0;", c);
        cmd.Parameters.Add("@id", SqlDbType.VarChar, 32).Value = deviceId;
        cmd.Parameters.Add("@user", SqlDbType.BigInt).Value = actor.UserId;
        cmd.Parameters.Add("@admin", SqlDbType.Bit).Value = actor.PermissionGroupName == "مدراء النظام";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<PendingMessageDto>> PendingAsync(string token, int limit = 50, CancellationToken ct = default)
    {
        if (limit < 1 || limit > 100) throw Invalid("حجم الدفعة يجب أن يكون بين 1 و100.", "limit");
        await using var c = await OpenAsync(ct);
        var device = await AuthorizeAsync(c, token, ct);
        var rows = await ReadRowsAsync(c, null, device.Id, null, limit, ct);
        var result = new List<PendingMessageDto>();
        foreach (var row in rows) result.Add(await WithReceiptsAsync(c, null, row, ct));
        return result;
    }

    public async Task<MessageClaimDto> ClaimAsync(string token, long id, string version, CancellationToken ct = default)
    {
        ValidateLeaseRequest(id, version, null, false);
        await using var c = await OpenAsync(ct);
        var device = await AuthorizeAsync(c, token, ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var lease = await ReadLeaseAsync(c, tx, id, ct);
        var row = (await ReadRowsAsync(c, tx, device.Id, id, 1, ct)).SingleOrDefault();
        if (row is null) throw Conflict("الرسالة غير معلقة أو محجوزة لجهاز آخر.");
        if (row.Version != version) throw Conflict("تغيرت بيانات الرسالة؛ حدّث قائمة الرسائل.");
        if (row.RequiredDeliveryKeys.Count == 0) throw Conflict("لم تُفعّل قناة إرسال لهذه الرسالة.");
        if (lease is not null && !lease.Completed && lease.ExpiresAt > DateTime.UtcNow && lease.DeviceId != device.Id)
            throw Conflict("الرسالة قيد الإرسال من جهاز آخر.");
        var leaseToken = lease is not null && lease.DeviceId == device.Id && lease.Version == version && !lease.Completed
            ? lease.Token : Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        await using (var cmd = new SqlCommand("DELETE petrox_api.MessageLeases WHERE MessageId=@id; INSERT petrox_api.MessageLeases(MessageId,DeviceId,PayloadVersion,LeaseToken,ExpiresAt) VALUES(@id,@device,@version,@token,DATEADD(second,@seconds,GETUTCDATE()));", c, tx))
        {
            AddLease(cmd, id, device.Id, version, leaseToken);
            cmd.Parameters.Add("@seconds", SqlDbType.Int).Value = LeaseSeconds;
            await cmd.ExecuteNonQueryAsync(ct);
        }
        row = await WithReceiptsAsync(c, tx, row, ct);
        await tx.CommitAsync(ct);
        return new(leaseToken, LeaseSeconds, row);
    }

    public async Task RenewAsync(string token, long id, MessageLeaseRequest request, CancellationToken ct = default)
    {
        ValidateLeaseRequest(id, request.Version, request.LeaseToken);
        await using var c = await OpenAsync(ct);
        var device = await AuthorizeAsync(c, token, ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await ValidateOwnedRowAsync(c, tx, device, id, request, ct);
        await ExtendLeaseAsync(c, tx, id, ct);
        await tx.CommitAsync(ct);
    }

    public async Task ReleaseAsync(string token, long id, MessageLeaseRequest request, CancellationToken ct = default)
    {
        ValidateLeaseRequest(id, request.Version, request.LeaseToken);
        await using var c = await OpenAsync(ct);
        var device = await AuthorizeAsync(c, token, ct);
        await using var cmd = new SqlCommand("DELETE petrox_api.MessageLeases WHERE MessageId=@id AND DeviceId=@device AND PayloadVersion=@version AND LeaseToken=@token AND Completed=0;", c);
        AddLease(cmd, id, device.Id, request.Version, request.LeaseToken!);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeliveryAsync(string token, long id, MessageDeliveryRequest request, CancellationToken ct = default)
    {
        ValidateLeaseRequest(id, request.Version, request.LeaseToken);
        if (request.DeliveryKey?.Length > 80) throw Invalid("وجهة الإرسال غير صالحة.", "deliveryKey");
        await using var c = await OpenAsync(ct);
        var device = await AuthorizeAsync(c, token, ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var row = await ValidateOwnedRowAsync(c, tx, device, id, new(request.Version, request.LeaseToken), ct);
        if (!row.RequiredDeliveryKeys.Contains(request.DeliveryKey, StringComparer.Ordinal))
            throw Invalid("وجهة الإرسال لا تطابق إعدادات هذه الرسالة.", "deliveryKey");
        await using (var cmd = new SqlCommand("IF NOT EXISTS(SELECT 1 FROM petrox_api.MessageReceipts WITH(UPDLOCK,HOLDLOCK) WHERE MessageId=@id AND PayloadVersion=@version AND DeliveryKey=@key) INSERT petrox_api.MessageReceipts(MessageId,PayloadVersion,DeliveryKey,DeviceId) VALUES(@id,@version,@key,@device);", c, tx))
        {
            AddLease(cmd, id, device.Id, request.Version, request.LeaseToken);
            cmd.Parameters.Add("@key", SqlDbType.VarChar, 80).Value = request.DeliveryKey;
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await using (var resolve = new SqlCommand("DELETE petrox_api.MessageAttempts WHERE MessageId=@id AND DeliveryKey=@key AND PayloadVersion=@version AND DeviceId=@device;", c, tx))
        {
            AddLease(resolve, id, device.Id, request.Version, request.LeaseToken);
            resolve.Parameters.Add("@key", SqlDbType.VarChar, 80).Value = request.DeliveryKey;
            await resolve.ExecuteNonQueryAsync(ct);
        }
        await ExtendLeaseAsync(c, tx, id, ct);
        await tx.CommitAsync(ct);
    }

    // A physical send is reserved durably before crossing the provider boundary.
    // Uncertain sends cannot migrate to another phone after a lease expires.
    public async Task BeginAttemptAsync(string token, long id, MessageAttemptRequest request, CancellationToken ct = default)
    {
        ValidateAttempt(id, request);
        await using var c = await OpenAsync(ct);
        var device = await AuthorizeAsync(c, token, ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var row = await ValidateOwnedRowAsync(c, tx, device, id, new(request.Version, request.LeaseToken), ct);
        await using (var unresolved = new SqlCommand("SELECT COUNT(*) FROM petrox_api.MessageAttempts WITH(UPDLOCK,HOLDLOCK) WHERE MessageId=@id AND PayloadVersion<>@version;", c, tx))
        {
            unresolved.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            unresolved.Parameters.Add("@version", SqlDbType.VarChar, 64).Value = request.Version;
            if (Convert.ToInt32(await unresolved.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture) > 0)
                throw Conflict("تغيرت الرسالة بعد بدء إرسال نسخة سابقة غير مؤكدة؛ يلزم مراجعة نتيجتها قبل إرسال النسخة الجديدة.");
        }
        foreach (var key in request.DeliveryKeys.Distinct(StringComparer.Ordinal))
        {
            if (!row.RequiredDeliveryKeys.Contains(key, StringComparer.Ordinal))
                throw Invalid("وجهة الإرسال لا تطابق إعدادات هذه الرسالة.", "deliveryKeys");
            await using var cmd = new SqlCommand("""
                IF EXISTS(SELECT 1 FROM petrox_api.MessageAttempts WITH(UPDLOCK,HOLDLOCK)
                  WHERE MessageId=@id AND DeliveryKey=@key AND (DeviceId<>@device OR PayloadVersion<>@version OR RequestId<>@request))
                  SELECT CONVERT(bit,0);
                ELSE BEGIN
                  IF NOT EXISTS(SELECT 1 FROM petrox_api.MessageAttempts WHERE MessageId=@id AND DeliveryKey=@key)
                   AND NOT EXISTS(SELECT 1 FROM petrox_api.MessageReceipts WHERE MessageId=@id AND PayloadVersion=@version AND DeliveryKey=@key)
                    INSERT petrox_api.MessageAttempts(MessageId,DeliveryKey,PayloadVersion,DeviceId,RequestId) VALUES(@id,@key,@version,@device,@request);
                  SELECT CONVERT(bit,1);
                END;
                """, c, tx);
            AddLease(cmd, id, device.Id, request.Version, request.LeaseToken);
            cmd.Parameters.Add("@key", SqlDbType.VarChar, 80).Value = key;
            cmd.Parameters.Add("@request", SqlDbType.VarChar, 36).Value = request.RequestId;
            if (!(bool)(await cmd.ExecuteScalarAsync(ct))!)
                throw Conflict("بدأ إرسال هذه الوجهة ولم تتأكد نتيجته؛ استعد الجهاز والطلب السابق قبل إعادة الإرسال.");
        }
        await ExtendLeaseAsync(c, tx, id, ct);
        await tx.CommitAsync(ct);
    }

    public async Task FailAttemptAsync(string token, long id, MessageAttemptRequest request, CancellationToken ct = default)
    {
        ValidateAttempt(id, request);
        await using var c = await OpenAsync(ct);
        var device = await AuthorizeAsync(c, token, ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var lease = await ReadLeaseAsync(c, tx, id, ct);
        if (lease is null || lease.Completed || lease.DeviceId != device.Id || lease.Token != request.LeaseToken || lease.ExpiresAt <= DateTime.UtcNow)
            throw Conflict("انتهى حجز الرسالة؛ استعد الحجز قبل حل نتيجة الإرسال.");
        // Only a confirmed transport failure permits this release. Timeouts retain it.
        // Matching the saved version/request allows safe resolution after payload edits.
        foreach (var key in request.DeliveryKeys.Distinct(StringComparer.Ordinal))
        {
            await using var cmd = new SqlCommand("DELETE petrox_api.MessageAttempts WHERE MessageId=@id AND DeliveryKey=@key AND PayloadVersion=@version AND DeviceId=@device AND RequestId=@request;", c, tx);
            AddLease(cmd, id, device.Id, request.Version, request.LeaseToken);
            cmd.Parameters.Add("@key", SqlDbType.VarChar, 80).Value = key;
            cmd.Parameters.Add("@request", SqlDbType.VarChar, 36).Value = request.RequestId;
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    public async Task<MessageCompletionDto> CompleteAsync(string token, long id, MessageLeaseRequest request, CancellationToken ct = default)
    {
        ValidateLeaseRequest(id, request.Version, request.LeaseToken);
        await using var c = await OpenAsync(ct);
        var device = await AuthorizeAsync(c, token, ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var lease = await ReadLeaseAsync(c, tx, id, ct);
        if (lease is not null && lease.Completed && lease.DeviceId == device.Id && lease.Version == request.Version && lease.Token == request.LeaseToken)
        {
            await using var status = new SqlCommand("SELECT messageStatus FROM dbo.tblMessages WITH(UPDLOCK,HOLDLOCK) WHERE id=@id;", c, tx);
            status.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            if (Convert.ToInt32(await status.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture) == 1)
            { await tx.CommitAsync(ct); return new(id, 1); }
        }
        var row = await ValidateOwnedRowAsync(c, tx, device, id, request, ct);
        row = await WithReceiptsAsync(c, tx, row, ct);
        if (row.RequiredDeliveryKeys.Count == 0 || row.RequiredDeliveryKeys.Any(k => !row.DeliveredKeys.Contains(k, StringComparer.Ordinal)))
            throw Conflict("لم يكتمل إرسال جميع القنوات والوجهات المطلوبة.");
        await using (var unresolved = new SqlCommand("SELECT COUNT(*) FROM petrox_api.MessageAttempts WHERE MessageId=@id AND PayloadVersion<>@version;", c, tx))
        {
            unresolved.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            unresolved.Parameters.Add("@version", SqlDbType.VarChar, 64).Value = request.Version;
            if (Convert.ToInt32(await unresolved.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture) > 0)
                throw Conflict("لم تُراجع نتيجة إرسال النسخة السابقة من الرسالة.");
        }
        await using (var cmd = new SqlCommand("UPDATE dbo.tblMessages SET messageStatus=1 WHERE id=@id AND messageStatus=0; UPDATE petrox_api.MessageLeases SET Completed=1 WHERE MessageId=@id; DELETE petrox_api.MessageAttempts WHERE MessageId=@id AND DeviceId=@device AND PayloadVersion=@version;", c, tx))
        { AddLease(cmd, id, device.Id, request.Version, request.LeaseToken!); await cmd.ExecuteNonQueryAsync(ct); }
        await tx.CommitAsync(ct);
        return new(id, 1);
    }

    private async Task<SqlConnection> OpenAsync(CancellationToken ct)
    {
        var c = await db.OpenAsync(ct);
        try
        {
            var key = c.DataSource + "|" + c.Database;
            if (!Initialized.ContainsKey(key))
            {
                await SchemaLock.WaitAsync(ct);
                try
                {
                    if (!Initialized.ContainsKey(key))
                    {
                        await using var cmd = new SqlCommand(await File.ReadAllTextAsync(Path.Combine(environment.ContentRootPath, "Database/002-message-delivery.sql"), ct), c) { CommandTimeout = 30 };
                        await cmd.ExecuteNonQueryAsync(ct);
                        Initialized[key] = true;
                    }
                }
                finally { SchemaLock.Release(); }
            }
            return c;
        }
        catch { await c.DisposeAsync(); throw; }
    }

    private async Task<Device> AuthorizeAsync(SqlConnection c, string token, CancellationToken ct)
    {
        if (token.Length != 64 || token.Any(ch => !Uri.IsHexDigit(ch)))
            throw new ApiException(4013, "جهاز الإشعارات غير مفعل؛ فعّله بعد تسجيل الدخول.", null, 401);
        await using var cmd = new SqlCommand("SELECT DeviceId,UserId FROM petrox_api.MessageDevices WHERE TokenHash=@hash AND Revoked=0;", c);
        cmd.Parameters.Add("@hash", SqlDbType.Binary, 32).Value = Hash(token);
        Device device;
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) throw new ApiException(4013, "انتهى تفعيل جهاز الإشعارات أو تم إلغاؤه.", null, 401);
            device = new(r.GetString(0), r.GetInt64(1));
        }
        DemandMessaging(await auth.GetUserAsync(device.UserId, ct));
        return device;
    }

    private static async Task<Lease?> ReadLeaseAsync(SqlConnection c, SqlTransaction tx, long id, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("SELECT DeviceId,PayloadVersion,LeaseToken,ExpiresAt,Completed FROM petrox_api.MessageLeases WITH(UPDLOCK,HOLDLOCK) WHERE MessageId=@id;", c, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new(r.GetString(0), r.GetString(1), r.GetString(2), DateTime.SpecifyKind(r.GetDateTime(3), DateTimeKind.Utc), r.GetBoolean(4)) : null;
    }

    private async Task<PendingMessageDto> ValidateOwnedRowAsync(SqlConnection c, SqlTransaction tx, Device device, long id, MessageLeaseRequest request, CancellationToken ct)
    {
        var lease = await ReadLeaseAsync(c, tx, id, ct);
        if (lease is null || lease.Completed || lease.DeviceId != device.Id || lease.Version != request.Version || lease.Token != request.LeaseToken || lease.ExpiresAt <= DateTime.UtcNow)
            throw Conflict("انتهى حجز الرسالة أو انتقل إلى جهاز آخر؛ تحقق من الحالة قبل إعادة الإرسال.");
        var row = (await ReadRowsAsync(c, tx, device.Id, id, 1, ct)).SingleOrDefault();
        if (row is null || row.Version != request.Version)
            throw Conflict("تغيرت بيانات الرسالة؛ لا يمكن اعتماد إرسال النسخة السابقة.");
        return row;
    }

    private static async Task ExtendLeaseAsync(SqlConnection c, SqlTransaction tx, long id, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("UPDATE petrox_api.MessageLeases SET ExpiresAt=DATEADD(second,@seconds,GETUTCDATE()) WHERE MessageId=@id;", c, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        cmd.Parameters.Add("@seconds", SqlDbType.Int).Value = LeaseSeconds;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task<List<PendingMessageDto>> ReadRowsAsync(SqlConnection c, SqlTransaction? tx, string deviceId, long? id, int limit, CancellationToken ct)
    {
        var messageColumns = await ColumnsAsync(c, tx, "dbo.tblMessages", ct);
        var notificationColumns = await ColumnsAsync(c, tx, "dbo.tblAccountNotifications", ct);
        if (messageColumns.Count == 0 || notificationColumns.Count == 0)
            throw new ApiException(5033, "لم تُثبت جداول إشعارات الحسابات على قاعدة API.", null, 503);
        var select = string.Join(",", messageColumns.Select(n => "m." + Quote(n) + " AS " + Quote("m_" + n))
            .Concat(notificationColumns.Select(n => "n." + Quote(n) + " AS " + Quote("n_" + n))));
        var lockHint = tx is null ? "" : " WITH(UPDLOCK,HOLDLOCK)";
        await using var cmd = new SqlCommand($"""
            SELECT TOP(@limit) {select},a.AccountName AS extra_accountName,
             CONVERT(varchar(70),CONVERT(decimal(38,9),ISNULL(d.Amount,0))) AS extra_signedAmount,
             CONVERT(varchar(70),ISNULL(b.signedBalance,0)) AS extra_signedBalance,
             CONVERT(bit,CASE WHEN ISNULL(d.Amount,0)<0 THEN 1 ELSE 0 END) AS extra_isDebit
            FROM dbo.tblMessages m{lockHint}
            INNER JOIN dbo.tblAccountNotifications n ON n.id=m.notificationID
            INNER JOIN dbo.tblAccounts a ON a.ID=n.accountID
            INNER JOIN dbo.tblEntriesDetails d ON d.id=m.EntryID
            INNER JOIN dbo.tblEntries e ON e.ID=d.ParentID
            LEFT JOIN petrox_api.MessageLeases l ON l.MessageId=m.id
            OUTER APPLY(
             SELECT SUM(CONVERT(decimal(38,9),ISNULL(p.Amount,0))) signedBalance
             FROM dbo.tblEntriesDetails p INNER JOIN dbo.tblEntries h ON h.id=p.ParentID
             WHERE p.AccountID=d.AccountID AND (p.CurrencyID=d.CurrencyID OR (p.CurrencyID IS NULL AND d.CurrencyID IS NULL))
              AND (ISNULL(h.TheDate,CONVERT(datetime,'19000101',112))<ISNULL(e.TheDate,CONVERT(datetime,'19000101',112))
               OR (ISNULL(h.TheDate,CONVERT(datetime,'19000101',112))=ISNULL(e.TheDate,CONVERT(datetime,'19000101',112)) AND p.id<=d.id))
            ) b
            WHERE m.messageStatus=0 AND (@id IS NULL OR m.id=@id)
             AND (l.MessageId IS NULL OR l.DeviceId=@device OR l.ExpiresAt<=GETUTCDATE())
             AND NOT EXISTS(SELECT 1 FROM petrox_api.MessageAttempts z WHERE z.MessageId=m.id AND z.DeviceId<>@device)
             AND (n.smsEnabled=1 OR n.whatsAppEnabled=1)
            ORDER BY m.enteredAt,m.id;
            """, c, tx);
        cmd.Parameters.Add("@limit", SqlDbType.Int).Value = limit;
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id is null ? DBNull.Value : id.Value;
        cmd.Parameters.Add("@device", SqlDbType.VarChar, 32).Value = deviceId;
        var raw = new List<(Dictionary<string, object?> M, Dictionary<string, object?> N, string Name, string Amount, string Balance, bool Debit)>();
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
            {
                var m = new Dictionary<string, object?>(); var n = new Dictionary<string, object?>();
                for (var i = 0; i < messageColumns.Count; i++) m[messageColumns[i]] = DbValue(r, i);
                for (var i = 0; i < notificationColumns.Count; i++) n[notificationColumns[i]] = DbValue(r, i + messageColumns.Count);
                var at = messageColumns.Count + notificationColumns.Count;
                raw.Add((m, n, r.IsDBNull(at) ? "" : r.GetString(at), r.GetString(at + 1), r.GetString(at + 2), r.GetBoolean(at + 3)));
            }
        }
        var rows = new List<PendingMessageDto>();
        foreach (var x in raw)
        {
            var phones = new List<string>();
            await using var phone = new SqlCommand("SELECT phoneNumber FROM dbo.tblAccountNotificationPhones WHERE notificationID=@id ORDER BY phoneNumber;", c, tx);
            phone.Parameters.Add("@id", SqlDbType.BigInt).Value = x.M["notificationID"]!;
            await using (var r = await phone.ExecuteReaderAsync(ct)) while (await r.ReadAsync(ct))
                phones.AddRange(SplitPhones(r.GetString(0)));
            var groupName = GroupName(x.M, x.N);
            var required = RequiredKeys(x.N, phones, groupName);
            // Receipts are excluded from the version; every database payload field and recipient is included.
            var version = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { message = x.M, notification = x.N, accountName = x.Name, phones, signedAmount = x.Amount, signedBalance = x.Balance, isDebit = x.Debit, groupName }, JsonOptions))).ToLowerInvariant();
            rows.Add(new(x.M, x.N, x.Name, phones, version, [], required, x.Amount, x.Balance, x.Debit, groupName));
        }
        return rows;
    }

    private static async Task<PendingMessageDto> WithReceiptsAsync(SqlConnection c, SqlTransaction? tx, PendingMessageDto row, CancellationToken ct)
    {
        var keys = new List<string>();
        await using var cmd = new SqlCommand("SELECT DeliveryKey FROM petrox_api.MessageReceipts WHERE MessageId=@id AND PayloadVersion=@version ORDER BY DeliveryKey;", c, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = row.Message["id"]!;
        cmd.Parameters.Add("@version", SqlDbType.VarChar, 64).Value = row.Version;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) keys.Add(r.GetString(0));
        return row with { DeliveredKeys = keys };
    }

    private static async Task<List<string>> ColumnsAsync(SqlConnection c, SqlTransaction? tx, string table, CancellationToken ct)
    {
        var result = new List<string>();
        await using var cmd = new SqlCommand("SELECT name FROM sys.columns WHERE object_id=OBJECT_ID(@table) ORDER BY column_id;", c, tx);
        cmd.Parameters.Add("@table", SqlDbType.NVarChar, 128).Value = table;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) result.Add(r.GetString(0));
        return result;
    }

    public static string GroupName(IReadOnlyDictionary<string, object?> message, IReadOnlyDictionary<string, object?> notification)
    {
        var column = message.Keys.FirstOrDefault(k => k.Equals("groupName", StringComparison.OrdinalIgnoreCase));
        if (column is not null) return Convert.ToString(message[column], CultureInfo.InvariantCulture)?.Trim() ?? "";
        column = notification.Keys.FirstOrDefault(k => k.Equals("groupName", StringComparison.OrdinalIgnoreCase));
        return column is null ? "" : Convert.ToString(notification[column], CultureInfo.InvariantCulture)?.Trim() ?? "";
    }

    public static IReadOnlyList<string> RequiredKeys(IReadOnlyDictionary<string, object?> n, IReadOnlyList<string> phones, string? groupName = null)
    {
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        // Keep original-number keys stable across retries. The Android sender validates
        // raw candidates and maps local/international aliases to one physical recipient.
        // An invalid/empty candidate must still require a delivery, never disappear and
        // let an unsent message be marked complete.
        var normalized = phones.Select(PhoneKey).DefaultIfEmpty(PhoneKey("")).Distinct();
        if (Convert.ToBoolean(n["smsEnabled"], CultureInfo.InvariantCulture)) foreach (var p in normalized) keys.Add("sms:" + p);
        if (Convert.ToBoolean(n["whatsAppEnabled"], CultureInfo.InvariantCulture))
        {
            var hasGroup = !string.IsNullOrWhiteSpace(groupName ?? GroupName(new Dictionary<string, object?>(), n));
            if (hasGroup) keys.Add("whatsapp:group");
            if (!hasGroup || !Convert.ToBoolean(n["groupOnly"], CultureInfo.InvariantCulture))
                foreach (var p in normalized) keys.Add("whatsapp:" + p);
        }
        return keys.ToList();
    }

    public static IReadOnlyList<string> SplitPhones(string value) =>
        Regex.Split(value, "[,;،|/\\r\\n]+").Select(p => p.Trim()).Where(p => p.Length > 0).ToArray();

    public static string PhoneKey(string value)
    {
        var digits = new StringBuilder();
        foreach (var ch in value)
        {
            if (ch is >= '0' and <= '9') digits.Append(ch);
            else if (ch is >= '\u0660' and <= '\u0669') digits.Append((char)('0' + ch - '\u0660'));
            else if (ch is >= '\u06f0' and <= '\u06f9') digits.Append((char)('0' + ch - '\u06f0'));
        }
        return digits.Length > 0 ? digits.ToString() : "invalid-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant()[..16];
    }

    private static object? DbValue(SqlDataReader r, int i)
    {
        if (r.IsDBNull(i)) return null;
        if (r.GetDataTypeName(i) is "decimal" or "numeric" or "money" or "smallmoney")
            return r.GetSqlDecimal(i).ToString();
        return r.GetValue(i);
    }
    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
    private static string Quote(string name) => "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";
    private static void AddLease(SqlCommand cmd, long id, string deviceId, string version, string token)
    {
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        cmd.Parameters.Add("@device", SqlDbType.VarChar, 32).Value = deviceId;
        cmd.Parameters.Add("@version", SqlDbType.VarChar, 64).Value = version;
        cmd.Parameters.Add("@token", SqlDbType.VarChar, 64).Value = token;
    }
    private static void ValidateLeaseRequest(long id, string? version, string? token, bool requireToken = true)
    {
        if (id <= 0) throw Invalid("رقم الرسالة غير صالح.", "id");
        if (version?.Length != 64 || version.Any(ch => !Uri.IsHexDigit(ch))) throw Invalid("نسخة الرسالة غير صالحة.", "version");
        if (requireToken && (token?.Length != 64 || token.Any(ch => !Uri.IsHexDigit(ch)))) throw Invalid("حجز الرسالة غير صالح.", "leaseToken");
    }
    private static void ValidateAttempt(long id, MessageAttemptRequest request)
    {
        ValidateLeaseRequest(id, request.Version, request.LeaseToken);
        if (!Guid.TryParse(request.RequestId, out _) || request.RequestId.Length > 36)
            throw Invalid("معرف محاولة الإرسال غير صالح.", "requestId");
        if (request.DeliveryKeys is null || request.DeliveryKeys.Count is < 1 or > 100 || request.DeliveryKeys.Any(k => string.IsNullOrWhiteSpace(k) || k.Length > 80))
            throw Invalid("وجهات محاولة الإرسال غير صالحة.", "deliveryKeys");
    }
    private static ApiException Invalid(string message, string? field = null) => new(4000, message, field);
    private static ApiException Conflict(string message) => new(4097, message, null, 409);
}
