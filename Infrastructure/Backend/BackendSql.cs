using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace PetroX.Api.Infrastructure.Backend;

public static class BackendSql
{
    public static SqlCommand Command(SqlConnection connection, SqlTransaction? transaction, string sql, int timeout = 90) => new(sql, connection, transaction) { CommandTimeout = timeout };

    public static SqlParameter Parameter(SqlCommand command, string name, SqlDbType type, object? value, int size = 0)
    {
        var parameter = size == 0 ? command.Parameters.Add(name, type) : command.Parameters.Add(name, type, size);
        parameter.Value = value ?? DBNull.Value;
        if (type == SqlDbType.Decimal) { parameter.Precision = 28; parameter.Scale = 4; }
        return parameter;
    }

    public static string Text(object? value) => value is null or DBNull ? "" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
    public static long Id(object? value) => value is null or DBNull ? 0 : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    public static decimal Amount(object? value) => value is null or DBNull ? 0 : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
    public static bool Boolean(object? value) => value is not null and not DBNull && Convert.ToBoolean(value, CultureInfo.InvariantCulture);
    public static string Version(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    public static void DemandVersion(string? expected, string actual)
    {
        if (string.IsNullOrWhiteSpace(expected)) throw new ApiException(4000, "نسخة السجل مطلوبة؛ اقرأ السجل قبل تعديله أو إلغائه.", "version");
        if (!string.Equals(expected, actual, StringComparison.Ordinal)) throw new ApiException(4090, "تغير السجل منذ قراءته. حدّثه ثم أعد المحاولة.", "version", 409);
    }

    public static void RequiredText(string? value, string field, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maximum || value.Any(char.IsControl))
            throw new ApiException(4000, "أدخل قيمة صحيحة للحقل لا تزيد على " + maximum + " حرفاً.", field);
    }

    public static void PositiveId(long value, string field)
    {
        if (value <= 0) throw new ApiException(4000, "اختر قيمة صحيحة للحقل.", field);
    }

    public static void PositiveAmount(decimal value, string field, decimal maximum = 999999999999999999.9999m)
    {
        if (value <= 0 || value > maximum || decimal.Round(value, 4) != value) throw new ApiException(4000, "أدخل مبلغاً موجباً ضمن الحدود وبأربع منازل عشرية كحد أقصى.", field);
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object>>> RowsAsync(SqlCommand command, CancellationToken ct = default)
    {
        var rows = new List<IReadOnlyDictionary<string, object>>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var row = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < reader.FieldCount; i++)
            {
                var raw = reader.GetValue(i);
                row[reader.GetName(i)] = raw switch
                {
                    DBNull => "",
                    decimal amount => amount.ToString(CultureInfo.InvariantCulture),
                    byte[] bytes => Convert.ToBase64String(bytes),
                    DateTime date => date.ToString("O", CultureInfo.InvariantCulture),
                    _ => raw
                };
            }
            rows.Add(row);
        }
        return rows;
    }
}
