using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace PetroX.Api.Infrastructure.Backend;

/// <summary>A business mutation and its recoverable response commit in one transaction.</summary>
public sealed class BackendWriteRunner(Db db, BackendCache cache, IHttpContextAccessor? contexts = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString };

    public async Task<T> ExecuteAsync<T>(UserContext actor, string operation, string requestKey, object fingerprint,
        Func<SqlConnection, SqlTransaction, CancellationToken, Task<T>> write, IEnumerable<string>? invalidate = null, CancellationToken ct = default)
    {
        if (actor.UserId <= 0) throw new ApiException(4010, "يرجى تسجيل الدخول أولاً.", null, 401);
        if (string.IsNullOrWhiteSpace(operation) || operation.Length > 100) throw new ArgumentException("A fixed operation identity of up to 100 characters is required.", nameof(operation));
        var key = NormalizeKey(requestKey);
        var hash = Fingerprint(operation, fingerprint);
        var businessHash = BusinessFingerprint(operation, fingerprint);
        var scope = db.CacheScope;
        await using var connection = await db.OpenAsync(ct);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        try
        {
            await LockAsync(connection, transaction, "petrox-api:" + actor.UserId + ":" + key, ct);
            var replay = await FindAsync(connection, transaction, actor.UserId, key, ct);
            if (replay is not null)
            {
                if (replay.Action != operation || !CryptographicOperations.FixedTimeEquals(replay.Hash, hash))
                    throw new ApiException(4091, "استُخدم رقم الطلب لعملية أو بيانات مختلفة. أرسل رقماً جديداً للعملية الجديدة.", "idempotencyKey", 409);
                var previous = JsonSerializer.Deserialize<T>(replay.Json, Json);
                if (previous is null) throw new ApiException(5030, "تعذّر قراءة نتيجة الطلب المحفوظ؛ لا ترسل عملية جديدة قبل التحقق من رقمه.", null, 503);
                await transaction.CommitAsync(CancellationToken.None);
                if (invalidate is not null) cache.Invalidate(scope, invalidate);
                SetReceipt(key, operation);
                return previous;
            }
            // Older PetroX databases have the original request ledger without BusinessHash.
            // Keep its schema intact and store the normalized fingerprint beside the result.
            var hasBusinessHash = await HasBusinessHashAsync(connection, transaction, ct);
            await GuardBusinessDuplicateAsync(connection, transaction, actor, operation, key, businessHash, hash, fingerprint, hasBusinessHash, ct);
            await using (var xact = new SqlCommand("SET XACT_ABORT ON;", connection, transaction)) await xact.ExecuteNonQueryAsync(ct);
            var ceilingState = await AccountCeilingGuard.BeginAsync(connection, transaction, operation, ct);
            var result = await write(connection, transaction, ct);
            if (result is null) throw new InvalidOperationException("A business mutation must return its committed identity/result.");
            await AccountCeilingGuard.ValidateAsync(ceilingState, fingerprint, actor, connection, transaction, ct);
            var response = JsonSerializer.Serialize(result, Json);
            if (!hasBusinessHash) response = LegacyResponsePrefix(businessHash) + "\"$result\":" + response + "}";
            var insert = hasBusinessHash
                ? "INSERT petrox_api.Requests(UserId,RequestKey,RequestHash,BusinessHash,Action,ResponseJson,CreatedAt) VALUES(@actor,@key,@hash,@businessHash,@action,@response,SYSUTCDATETIME());"
                : "INSERT petrox_api.Requests(UserId,RequestKey,RequestHash,Action,ResponseJson,CreatedAt) VALUES(@actor,@key,@hash,@action,@response,SYSUTCDATETIME());";
            await using (var command = new SqlCommand(insert, connection, transaction))
            {
                command.Parameters.Add("@actor", SqlDbType.BigInt).Value = actor.UserId;
                command.Parameters.Add("@key", SqlDbType.VarChar, 64).Value = key;
                command.Parameters.Add("@hash", SqlDbType.Binary, 32).Value = hash;
                if (hasBusinessHash) command.Parameters.Add("@businessHash", SqlDbType.Binary, 32).Value = businessHash;
                command.Parameters.Add("@action", SqlDbType.VarChar, 100).Value = operation;
                command.Parameters.Add("@response", SqlDbType.NVarChar, -1).Value = response;
                await command.ExecuteNonQueryAsync(ct);
            }
            ct.ThrowIfCancellationRequested();
            // Complete an already started commit even when the response socket disappears.
            await transaction.CommitAsync(CancellationToken.None);
            if (invalidate is not null) cache.Invalidate(scope, invalidate);
            SetReceipt(key, operation);
            return result;
        }
        catch
        {
            try { await transaction.RollbackAsync(CancellationToken.None); } catch (InvalidOperationException) { } catch (SqlException) { }
            throw;
        }
    }

    private static async Task GuardBusinessDuplicateAsync(SqlConnection connection, SqlTransaction transaction, UserContext actor,
        string operation, string key, byte[] businessHash, byte[] requestHash, object fingerprint, bool hasBusinessHash, CancellationToken ct)
    {
        var components = operation.Split([':', '.', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (!components.Contains("create", StringComparer.OrdinalIgnoreCase) && !components.Contains("add", StringComparer.OrdinalIgnoreCase)) return;
        using var request = JsonDocument.Parse(JsonSerializer.Serialize(fingerprint, Json));
        var confirmed = request.RootElement.ValueKind == JsonValueKind.Object && request.RootElement.EnumerateObject().Any(p =>
            p.Name.Equals("confirmDuplicate", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.True);
        if (confirmed) return;
        await LockAsync(connection, transaction, "petrox-api:business:" + actor.UserId + ":" + Convert.ToHexString(businessHash), ct);
        // The fingerprint application lock serializes competing business duplicates.
        // Serializable range locks here would deadlock unrelated request-key inserts.
        var legacyMatch = "(RequestHash=@hash OR LEFT(ResponseJson,@prefixLength)=@prefix)";
        var match = hasBusinessHash ? "(BusinessHash=@businessHash OR (BusinessHash IS NULL AND " + legacyMatch + "))" : legacyMatch;
        await using var command = new SqlCommand("SELECT TOP 1 RequestKey,ResponseJson FROM petrox_api.Requests WITH(READCOMMITTEDLOCK) WHERE UserId=@actor AND Action=@action AND " + match + " AND RequestKey<>@key ORDER BY CreatedAt DESC;", connection, transaction);
        command.Parameters.Add("@actor", SqlDbType.BigInt).Value = actor.UserId;
        command.Parameters.Add("@action", SqlDbType.VarChar, 100).Value = operation;
        command.Parameters.Add("@hash", SqlDbType.Binary, 32).Value = requestHash;
        if (hasBusinessHash) command.Parameters.Add("@businessHash", SqlDbType.Binary, 32).Value = businessHash;
        var prefix = LegacyResponsePrefix(businessHash);
        command.Parameters.Add("@prefixLength", SqlDbType.Int).Value = prefix.Length;
        command.Parameters.Add("@prefix", SqlDbType.NVarChar, 200).Value = prefix;
        command.Parameters.Add("@key", SqlDbType.VarChar, 64).Value = key;
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return;
        var existingKey = reader.GetString(0);
        using var previous = JsonDocument.Parse(UnwrapResponse(reader.GetString(1)));
        throw new ApiException(4094, "توجد عملية محفوظة بنفس البيانات. تحقق من نتيجتها قبل إنشاء عملية ثانية؛ أكّد التكرار فقط إذا كانت عملية مستقلة مقصودة.", "confirmDuplicate", 409)
        { Details = new { existingRequestKey = existingKey, operation, result = previous.RootElement.Clone() } };
    }

    private void SetReceipt(string key, string operation)
    {
        var response = contexts?.HttpContext?.Response;
        if (response is null || response.HasStarted) return;
        response.Headers["X-PetroX-Request-Key"] = key;
        response.Headers["X-PetroX-Operation"] = operation;
    }

    public async Task<BackendRequestState> GetStateAsync(UserContext actor, string requestKey, CancellationToken ct = default)
    {
        var key = NormalizeKey(requestKey);
        await using var connection = await db.OpenAsync(ct);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await TryLockAsync(connection, transaction, "petrox-api:" + actor.UserId + ":" + key, 0, ct))
            return new("pending", key);
        var record = await FindAsync(connection, transaction, actor.UserId, key, ct);
        await transaction.CommitAsync(ct);
        if (record is null) return new("not_found", key);
        using var document = JsonDocument.Parse(record.Json);
        return new("completed", key, record.Action, document.RootElement.Clone());
    }

    public static string NormalizeKey(string? key)
    {
        if (!Guid.TryParse(key, out var value) || value == Guid.Empty)
            throw new ApiException(4000, "أرسل معرف UUID صالحاً في ترويسة Idempotency-Key، وأعد استخدامه عند إعادة محاولة العملية نفسها.", "idempotencyKey");
        return value.ToString("D");
    }

    public static byte[] Fingerprint(string operation, object value) => Fingerprint(operation,value,false);
    public static byte[] BusinessFingerprint(string operation, object value) => Fingerprint(operation,value,true);
    private static byte[] Fingerprint(string operation, object value, bool business)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(value, Json));
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream)) Canonical(writer, document.RootElement,business);
        return SHA256.HashData(Encoding.UTF8.GetBytes(operation + "\n").Concat(stream.ToArray()).ToArray());
    }

    private static void Canonical(Utf8JsonWriter writer, JsonElement value, bool business)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            writer.WriteStartObject();
            foreach (var property in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
            {
                if (property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False && property.Name.StartsWith("confirm", StringComparison.OrdinalIgnoreCase)) continue;
                if (business && (property.Name.Equals("version",StringComparison.OrdinalIgnoreCase) || property.Name.EndsWith("Version",StringComparison.OrdinalIgnoreCase) || property.Name.Equals("expectedRevision",StringComparison.OrdinalIgnoreCase))) continue;
                writer.WritePropertyName(property.Name);
                if(business && property.Value.ValueKind==JsonValueKind.Array && UnorderedBusinessArrays.Contains(property.Name))
                {
                    var items=property.Value.EnumerateArray().Select(item=>
                    {
                        using var stream=new MemoryStream();using(var nested=new Utf8JsonWriter(stream))Canonical(nested,item,true);
                        return Encoding.UTF8.GetString(stream.ToArray());
                    }).Order(StringComparer.Ordinal);
                    writer.WriteStartArray();foreach(var item in items)writer.WriteRawValue(item);writer.WriteEndArray();
                }
                else Canonical(writer, property.Value,business);
            }
            writer.WriteEndObject();
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray(); foreach (var item in value.EnumerateArray()) Canonical(writer, item,business); writer.WriteEndArray();
        }
        else value.WriteTo(writer);
    }
    private static readonly HashSet<string> UnorderedBusinessArrays=new(StringComparer.OrdinalIgnoreCase)
    {"tankAllocations","accountIds","employeeIds","enabledItemIds","phoneNumbers","documentTypes"};

    public static async Task LockAsync(SqlConnection connection, SqlTransaction transaction, string resource, CancellationToken ct = default)
    {
        if (!await TryLockAsync(connection, transaction, resource, 15000, ct))
            throw new ApiException(4090, "العملية نفسها قيد التنفيذ. تحقق من رقم الطلب أو أعد المحاولة بنفس الرقم.", "idempotencyKey", 409);
    }

    private static async Task<bool> TryLockAsync(SqlConnection connection, SqlTransaction transaction, string resource, int timeout, CancellationToken ct)
    {
        await using var command = new SqlCommand("DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=@timeout; SELECT @r;", connection, transaction) { CommandTimeout = 20 };
        command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value = resource;
        command.Parameters.Add("@timeout", SqlDbType.Int).Value = timeout;
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct)) >= 0;
    }

    private static async Task<RequestRecord?> FindAsync(SqlConnection connection, SqlTransaction transaction, long actor, string key, CancellationToken ct)
    {
        // The request-key application lock owns this identity through commit.
        await using var command = new SqlCommand("SELECT RequestHash,Action,ResponseJson FROM petrox_api.Requests WITH(READCOMMITTEDLOCK) WHERE UserId=@actor AND RequestKey=@key;", connection, transaction);
        command.Parameters.Add("@actor", SqlDbType.BigInt).Value = actor;
        command.Parameters.Add("@key", SqlDbType.VarChar, 64).Value = key;
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? new((byte[])reader[0], reader.GetString(1), UnwrapResponse(reader.GetString(2))) : null;
    }
    private static async Task<bool> HasBusinessHashAsync(SqlConnection connection, SqlTransaction transaction, CancellationToken ct)
    {
        await using var command = new SqlCommand("SELECT CASE WHEN COL_LENGTH(N'petrox_api.Requests',N'BusinessHash') IS NULL THEN 0 ELSE 1 END;", connection, transaction);
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct)) == 1;
    }
    private static string LegacyResponsePrefix(byte[] businessHash) =>
        "{\"$petroxLedger\":\"business:v1\",\"$businessHash\":\"" + Convert.ToHexString(businessHash) + "\",";
    // New legacy rows use a versioned internal envelope; old bare results still replay.
    // Both replay and receipt recovery return only the original public result contract.
    private static string UnwrapResponse(string response)
    {
        using var document = JsonDocument.Parse(response);
        var root = document.RootElement;
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("$petroxLedger", out var marker)
            && marker.ValueKind == JsonValueKind.String && marker.GetString() == "business:v1"
            && root.TryGetProperty("$result", out var result) ? result.GetRawText() : response;
    }
    private sealed record RequestRecord(byte[] Hash, string Action, string Json);
}

public sealed record BackendRequestState(string State, string RequestKey, string Operation = "", JsonElement? Result = null);
