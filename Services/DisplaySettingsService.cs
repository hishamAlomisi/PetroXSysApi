using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using PetroX.Api.Features.DisplaySettings;
using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;

namespace PetroX.Api.Services;

public sealed class DisplaySettingsService(Db db, IWebHostEnvironment environment, BackendWriteRunner? writes = null, BackendCache? cache = null)
{
    private async Task EnsureSchemaAsync(SqlConnection connection, CancellationToken ct)
    {
        var path = Path.Combine(environment.ContentRootPath, "Database", "003-display-settings.sql");
        var sql = await File.ReadAllTextAsync(path, ct);
        async Task<bool> Initialize(CancellationToken token)
        {
            await using var schemaConnection=await db.OpenAsync(token);
            await using var command = new SqlCommand(sql, schemaConnection) { CommandTimeout = 30 };
            await command.ExecuteNonQueryAsync(token); return true;
        }
        if(cache is not null)await cache.GetAsync(db.CacheScope,"settings","display-schema-v1",Initialize,ct);
        else { await using var command=new SqlCommand(sql,connection){CommandTimeout=30};await command.ExecuteNonQueryAsync(ct); }
    }

    public async Task<DisplaySettingsResult> GetAsync(CancellationToken ct = default)
    {
        await using var connection = await db.OpenAsync(ct);
        await EnsureSchemaAsync(connection, ct);
        return await ReadResultAsync(connection, null, ct);
    }

    private static async Task<bool> HasWebStorageAsync(SqlConnection connection, SqlTransaction? transaction, CancellationToken ct)
    {
        await using var command = new SqlCommand("SELECT CASE WHEN OBJECT_ID(N'dbo.tblWebDisplaySettings',N'U') IS NULL THEN 0 ELSE 1 END;", connection, transaction);
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct)) == 1;
    }

    private static async Task<DisplaySettingsResult> ReadResultAsync(SqlConnection connection, SqlTransaction? transaction, CancellationToken ct)
    {
        var preferences = DisplaySettingsContract.Defaults();
        long revision = 0;
        DateTime? updatedUtc = null;
        await using (var command = new SqlCommand("SELECT SettingsJson,Revision,UpdatedUtc FROM dbo.tblDisplaySettings WHERE ID=1;", connection, transaction))
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            if (await reader.ReadAsync(ct))
            {
                using var document = JsonDocument.Parse(reader.GetString(0));
                DisplaySettingsContract.ValidateAndSerialize(document.RootElement);
                preferences = document.RootElement.Clone();
                revision = reader.GetInt64(1);
                updatedUtc = DateTime.SpecifyKind(reader.GetDateTime(2), DateTimeKind.Utc);
            }
        }
        var appearance = WebDisplaySettingsContract.Defaults();
        long webRevision = 0;
        DateTime? webUpdatedUtc = null;
        // An ordinary GET never installs the new web table on an existing database.
        if (await HasWebStorageAsync(connection, transaction, ct))
        {
            await using var command = new SqlCommand("SELECT SettingsJson,Revision,UpdatedUtc FROM dbo.tblWebDisplaySettings WHERE ID=1;", connection, transaction);
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                using var document = JsonDocument.Parse(reader.GetString(0));
                WebDisplaySettingsContract.ValidateAndSerialize(document.RootElement);
                appearance = document.RootElement.Clone();
                webRevision = reader.GetInt64(1);
                webUpdatedUtc = DateTime.SpecifyKind(reader.GetDateTime(2), DateTimeKind.Utc);
            }
        }
        return new(preferences, revision, updatedUtc, appearance, webRevision, webUpdatedUtc);
    }

    public Task<DisplaySettingsResult> SaveAsync(SaveDisplaySettingsRequest request, UserContext actor, CancellationToken ct = default) =>
        SaveAsync(request,actor,Guid.NewGuid().ToString("D"),ct);

    public async Task<DisplaySettingsResult> SaveAsync(SaveDisplaySettingsRequest request, UserContext actor, string requestKey, CancellationToken ct = default)
    {
        actor.Demand("frm_DisplaySettings","saveDisplay");
        var hasDesktop = request.Preferences.ValueKind != JsonValueKind.Undefined;
        var hasWeb = request.WebAppearance.HasValue;
        if (!hasDesktop && !hasWeb) throw new ApiException(4000, "أدخل إعدادات العرض المطلوبة.", "webAppearance");
        var json = hasDesktop ? DisplaySettingsContract.ValidateAndSerialize(request.Preferences) : null;
        var webJson = hasWeb ? WebDisplaySettingsContract.ValidateAndSerialize(request.WebAppearance!.Value) : null;
        if (request.ExpectedRevision is < 0) throw new ApiException(4000, "رقم مراجعة إعدادات العرض غير صالح.", "expectedRevision");
        if (hasWeb && (!request.ExpectedWebRevision.HasValue || request.ExpectedWebRevision.Value < 0))
            throw new ApiException(4000, "حمّل إعدادات عرض الويب قبل حفظها.", "expectedWebRevision");
        await using var connection = await db.OpenAsync(ct);
        await EnsureSchemaAsync(connection, ct);
        if (hasWeb && !await HasWebStorageAsync(connection, null, ct))
            throw new ApiException(5030, "جدول إعدادات عرض الويب غير مهيأ؛ نفّذ الملف Database/007-web-display-settings.sql على قاعدة البيانات المتصلة ثم أعد الحفظ.", "webAppearance", 503);
        using var ownCache=cache is null ? new BackendCache(new ConfigurationBuilder().Build()) : null;
        var runner=writes??new BackendWriteRunner(db,cache??ownCache!);
        object payload = hasDesktop ? request : new { request.WebAppearance, request.ExpectedWebRevision };
        return await runner.ExecuteAsync<DisplaySettingsResult>(actor,hasDesktop ? "system:display-settings:save" : "system:web-display-settings:save",requestKey,payload,async(connection,transaction,ct)=>
        {
        // Both formats read the combined result: use one lock order even when
        // a Desktop-only request and a web-only request arrive together.
        await BackendWriteRunner.LockAsync(connection, transaction, "petrox-api:display-settings:shared", ct);
        if (hasDesktop)
        {
        long revision;
        await using (var read = new SqlCommand("SELECT Revision FROM dbo.tblDisplaySettings WITH (UPDLOCK,HOLDLOCK) WHERE ID=1;", connection, transaction))
            revision = Convert.ToInt64(await read.ExecuteScalarAsync(ct) ?? 0L);
        if (request.ExpectedRevision.HasValue && revision != request.ExpectedRevision.Value)
            throw new ApiException(4094, "عُدّلت إعدادات العرض من جهاز آخر؛ حدّث الإعدادات ثم أعد حفظها.", "expectedRevision", 409);
        await using var command = new SqlCommand(revision == 0
            ? "INSERT dbo.tblDisplaySettings(ID,SettingsJson,Revision,UpdatedUtc,UpdatedByUserID) VALUES(1,@json,1,GETUTCDATE(),@actor);"
            : "UPDATE dbo.tblDisplaySettings SET SettingsJson=@json,Revision=Revision+1,UpdatedUtc=GETUTCDATE(),UpdatedByUserID=@actor WHERE ID=1;", connection, transaction);
        command.Parameters.Add("@json", SqlDbType.NVarChar, -1).Value = json;
        command.Parameters.Add("@actor", SqlDbType.BigInt).Value = actor.UserId;
        await command.ExecuteNonQueryAsync(ct);
        }
        if (hasWeb)
        {
            long revision;
            await using (var read = new SqlCommand("SELECT Revision FROM dbo.tblWebDisplaySettings WITH(UPDLOCK,HOLDLOCK) WHERE ID=1;", connection, transaction))
                revision = Convert.ToInt64(await read.ExecuteScalarAsync(ct) ?? 0L);
            if (revision != request.ExpectedWebRevision!.Value)
                throw new ApiException(4094, "عُدّلت إعدادات عرض الويب من جهاز آخر؛ حدّث الإعدادات ثم أعد حفظها.", "expectedWebRevision", 409);
            await using var command = new SqlCommand(revision == 0
                ? "INSERT dbo.tblWebDisplaySettings(ID,SettingsJson,Revision,UpdatedUtc,UpdatedByUserID) VALUES(1,@json,1,GETUTCDATE(),@actor);"
                : "UPDATE dbo.tblWebDisplaySettings SET SettingsJson=@json,Revision=Revision+1,UpdatedUtc=GETUTCDATE(),UpdatedByUserID=@actor WHERE ID=1;", connection, transaction);
            command.Parameters.Add("@json", SqlDbType.NVarChar, -1).Value = webJson!;
            command.Parameters.Add("@actor", SqlDbType.BigInt).Value = actor.UserId;
            await command.ExecuteNonQueryAsync(ct);
        }
        return await ReadResultAsync(connection, transaction, ct);
        },["settings"],ct);
    }
}
