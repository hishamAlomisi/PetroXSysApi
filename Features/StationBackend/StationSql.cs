using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;

namespace PetroX.Api.Features.StationBackend;

internal static class StationSql
{
    internal const string EventsLock = "Station_System.TankDailySales.events";
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static SqlCommand Command(SqlConnection connection, SqlTransaction? transaction, string sql)
        => BackendSql.Command(connection, transaction, sql);
    internal static void Id(SqlCommand command, string name, long? value) => BackendSql.Parameter(command, name, SqlDbType.BigInt, value);
    internal static void Text(SqlCommand command, string name, string? value, int size = -1, bool unicode = false)
        => BackendSql.Parameter(command, name, unicode ? SqlDbType.NVarChar : SqlDbType.VarChar, value ?? "", size);
    internal static void Number(SqlCommand command, string name, decimal value, byte scale = 4)
    {
        var parameter = BackendSql.Parameter(command, name, SqlDbType.Decimal, value); parameter.Scale = scale;
    }
    internal static void Date(SqlCommand command, string name, DateTime value) => BackendSql.Parameter(command, name, SqlDbType.DateTime2, value);
    internal static long Long(object value) => BackendSql.Id(value);
    internal static decimal Decimal(object value) => BackendSql.Amount(value);
    internal static string String(object value) => BackendSql.Text(value);
    internal static string Version(object value) => BackendSql.Version(value);
    internal static void VersionIs(string? expected, string actual)
    {
        BackendSql.DemandVersion(expected, actual);
    }
    internal static string Required(string? value, string field, int max = 150)
    {
        value = value?.Trim(); BackendSql.RequiredText(value, field, max); return value!;
    }
    internal static string Optional(string? value, string field, int max = 2550)
    {
        value = value?.Trim() ?? "";
        if (value.Length > max) throw new ApiException(4000, $"القيمة أطول من الحد المسموح ({max}).", field);
        return value;
    }
    internal static void Positive(long value, string field) => BackendSql.PositiveId(value, field);
    internal static void Quantity(decimal value, string field, bool zeroAllowed = false, int scale = 3)
    {
        if (value < 0 || (!zeroAllowed && value == 0) || value > 99999999999999.999m || decimal.Round(value, scale) != value)
            throw new ApiException(4000, $"القيمة يجب أن تكون موجبة وبحد أقصى {scale} خانات عشرية.", field);
    }
    internal static void Confirm(bool value) { if (!value) throw new ApiException(4090, "يتطلب الإلغاء أو التعديل تأكيد العملية.", "confirm", 409); }
    internal static void NoNullItems<T>(IEnumerable<T>? values,string field)
    {if(values?.Any(value=>value is null)==true)throw new ApiException(4000,"لا يمكن أن تحتوي القائمة على صف فارغ.",field);}
    internal static async Task LockAsync(SqlConnection connection, SqlTransaction transaction, string resource, CancellationToken ct)
    {
        await using var command = Command(connection, transaction, "SET XACT_ABORT ON; DECLARE @result int; EXEC @result=sys.sp_getapplock @Resource=@resource,@LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=30000; IF @result<0 RAISERROR(N'توجد عملية أخرى؛ أعد المحاولة.',16,1);");
        Text(command, "@resource", resource, 255, true); await command.ExecuteNonQueryAsync(ct);
    }
    internal static async Task ExistsAsync(SqlConnection connection, SqlTransaction transaction, string sql, long id, string field, CancellationToken ct)
    {
        await using var command = Command(connection, transaction, sql); Id(command, "@id", id);
        if (Long(await command.ExecuteScalarAsync(ct) ?? DBNull.Value) == 0) throw new ApiException(4000, "القيمة غير موجودة أو غير متاحة لهذه العملية.", field);
    }
    internal static async Task NoReferencesAsync(SqlConnection connection, SqlTransaction transaction, string sql, long id, CancellationToken ct)
    {
        await using var command = Command(connection, transaction, sql); Id(command, "@id", id);
        if (Long(await command.ExecuteScalarAsync(ct) ?? DBNull.Value) != 0) throw new ApiException(4091, "السجل مستخدم في حركات أخرى؛ لا يمكن تنفيذ هذا التغيير.", null, 409);
    }
    internal static void DifferentDate(DateOnly date, bool confirmed)
    {
        if (date < new DateOnly(1900, 1, 1) || date > new DateOnly(9998, 12, 31)) throw new ApiException(4000, "التاريخ غير صالح.", "date");
        if (date != DateOnly.FromDateTime(DateTime.Now) && !confirmed) throw new ApiException(4090, "تاريخ العملية يختلف عن تاريخ اليوم؛ أكد التاريخ لإكمال الحفظ.", "confirmDifferentDate", 409);
    }
    internal static async Task AccountAsync(SqlConnection connection, SqlTransaction transaction, long accountId, CancellationToken ct, string? father = null)
    {
        await using var command = Command(connection, transaction, "SELECT COUNT_BIG(*) FROM dbo.tblAccounts WITH(UPDLOCK,HOLDLOCK) WHERE id=@id AND AccountType='فرعي' AND (@father='' OR FatherNumber=@father)");
        Id(command, "@id", accountId); Text(command, "@father", father, 50);
        if (Long(await command.ExecuteScalarAsync(ct) ?? DBNull.Value) != 1) throw new ApiException(4000, "اختر حساباً فرعياً مناسباً للعملية.", "accountId");
    }
}
