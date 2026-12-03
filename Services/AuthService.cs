using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;
using PetroX.Api.Features.Auth;
using PetroX.Api.Infrastructure;

namespace PetroX.Api.Services;

/// <summary>Compatibility with cls_encryption.getPWD and clsSettings.loginQuery.</summary>
public sealed class AuthService(Db db)
{
    public static string EncodeLegacyPassword(string password)
    {
        if (password == "0") return "0";
        var bytes = MD5.HashData(Encoding.ASCII.GetBytes(password));
        var formatted = new StringBuilder(64);
        foreach (var value in bytes) formatted.Append('!').Append(value.ToString("x2")).Append('$');
        return formatted.ToString().Substring(3, 32);
    }

    public async Task<UserContext> LoginAsync(LoginRequest request, CancellationToken ct = default)
    {
        ValidateCredentials(request.UserName, request.Password);
        await using var connection = await db.OpenAsync(ct);
        var password = string.IsNullOrEmpty(request.Password) ? "0" : EncodeLegacyPassword(request.Password);
        await using var command = new SqlCommand("""
            SELECT TOP 1 us.ID,us.UserState,us.UserPassword
            FROM dbo.tblUsers us
            INNER JOIN dbo.tbl_PermissionsGroup_users gu ON gu.UserID=us.ID
            INNER JOIN dbo.tbl_PermissionsGroup g ON g.ID=gu.GroupID
            WHERE us.UserPassword=@password AND
              (us.UserName=@name OR (us.ID=@userId AND NOT EXISTS
                (SELECT 1 FROM dbo.tblUsers named WHERE named.UserName=@name)))
            ORDER BY us.ID,gu.GroupID;
            """, connection);
        AddIdentifier(command, request.UserName);
        command.Parameters.Add("@password", SqlDbType.NVarChar, 50).Value = password;
        long userId;
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct)) throw InvalidCredentials();
            userId = Convert.ToInt64(reader["ID"]);
            if (!string.Equals(Convert.ToString(reader["UserState"]), "ممكن", StringComparison.Ordinal))
                throw new ApiException(4011, "هذا الحساب محجوب؛ يرجى مراجعة مدير النظام.", null, 403);
            if (Convert.ToString(reader["UserPassword"]) == "0")
                throw new ApiException(4012, "يجب تعيين كلمة مرور لهذا الحساب قبل تسجيل الدخول.", "password", 409);
        }
        return await LoadUserAsync(connection, userId, ct);
    }

    public async Task<UserContext> GetUserAsync(long userId, CancellationToken ct = default)
    {
        await using var connection = await db.OpenAsync(ct);
        return await LoadUserAsync(connection, userId, ct);
    }

    public async Task<UserContext> SetInitialPasswordAsync(InitialPasswordRequest request, CancellationToken ct = default)
    {
        ValidateCredentials(request.UserName, request.Password);
        if ((!string.IsNullOrEmpty(request.Password) && request.Password != "0") ||
            string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword == "0" || request.NewPassword.Length > 512)
            throw new ApiException(4000, "أدخل كلمة مرور جديدة صالحة ومختلفة عن القيمة الافتراضية.", "newPassword");
        if (!string.Equals(request.NewPassword, request.ConfirmPassword, StringComparison.Ordinal))
            throw new ApiException(4000, "تأكيد كلمة المرور لا يطابق كلمة المرور الجديدة.", "confirmPassword");
        await using var connection = await db.OpenAsync(ct);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(ct);
        long userId;
        await using (var command = new SqlCommand("""
            SELECT TOP 1 us.ID,us.UserState FROM dbo.tblUsers us WITH (UPDLOCK,HOLDLOCK)
            INNER JOIN dbo.tbl_PermissionsGroup_users gu ON gu.UserID=us.ID
            INNER JOIN dbo.tbl_PermissionsGroup g ON g.ID=gu.GroupID
            WHERE us.UserPassword='0' AND
              (us.UserName=@name OR (us.ID=@userId AND NOT EXISTS
                (SELECT 1 FROM dbo.tblUsers named WHERE named.UserName=@name)))
            ORDER BY us.ID,gu.GroupID;
            """, connection, transaction))
        {
            AddIdentifier(command, request.UserName);
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) throw InvalidCredentials();
            userId = Convert.ToInt64(reader["ID"]);
            if (Convert.ToString(reader["UserState"]) != "ممكن")
                throw new ApiException(4011, "هذا الحساب محجوب؛ يرجى مراجعة مدير النظام.", null, 403);
        }
        await using (var command = new SqlCommand("UPDATE dbo.tblUsers SET UserPassword=@password WHERE ID=@id AND UserPassword='0';", connection, transaction))
        {
            command.Parameters.Add("@password", SqlDbType.NVarChar, 50).Value = EncodeLegacyPassword(request.NewPassword);
            command.Parameters.Add("@id", SqlDbType.BigInt).Value = userId;
            if (await command.ExecuteNonQueryAsync(ct) != 1) throw InvalidCredentials();
        }
        await transaction.CommitAsync(ct);
        return await LoadUserAsync(connection, userId, ct);
    }

    private static async Task<UserContext> LoadUserAsync(SqlConnection connection, long userId, CancellationToken ct)
    {
        long groupId;
        string name, groupName;
        await using (var command = new SqlCommand("""
            SELECT TOP 1 us.UserName,us.UserState,us.UserPassword,gu.GroupID,g.GroupName
            FROM dbo.tblUsers us INNER JOIN dbo.tbl_PermissionsGroup_users gu ON gu.UserID=us.ID
            INNER JOIN dbo.tbl_PermissionsGroup g ON g.ID=gu.GroupID
            WHERE us.ID=@id ORDER BY gu.GroupID;
            """, connection))
        {
            command.Parameters.Add("@id", SqlDbType.BigInt).Value = userId;
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) throw new ApiException(4010, "انتهت الجلسة؛ يرجى تسجيل الدخول مجدداً.", null, 401);
            if (Convert.ToString(reader["UserState"]) != "ممكن")
                throw new ApiException(4011, "هذا الحساب محجوب؛ يرجى مراجعة مدير النظام.", null, 403);
            if (Convert.ToString(reader["UserPassword"]) == "0")
                throw new ApiException(4012, "يجب تعيين كلمة مرور لهذا الحساب قبل تسجيل الدخول.", null, 401);
            name = Convert.ToString(reader["UserName"]) ?? "";
            groupName = Convert.ToString(reader["GroupName"]) ?? "";
            groupId = Convert.ToInt64(reader["GroupID"]);
        }
        string fundName = "";
        await using (var command = new SqlCommand("""
            SELECT TOP 1 a.AccountName FROM dbo.tblDocumentsFunds f
            INNER JOIN dbo.tblAccounts a ON a.ID=f.AccountID WHERE f.TheUserID=@id ORDER BY f.ID;
            """, connection))
        {
            command.Parameters.Add("@id", SqlDbType.BigInt).Value = userId;
            fundName = Convert.ToString(await command.ExecuteScalarAsync(ct)) ?? "";
        }
        int places = 3;
        var permissions = new List<UserPermission>();
        await using (var command = new SqlCommand("""
            SELECT p.ObjectName,p.TheValues,r.RolStatu FROM dbo.tblPermissions p
            INNER JOIN dbo.tblRols r ON r.PermissionID=p.ID WHERE r.GroupID=@groupId ORDER BY p.ID,r.ID;
            IF COL_LENGTH('dbo.tblBasicSystemSettings','DisplayDecimalPlaces') IS NULL SELECT 3;
            ELSE EXEC(N'SELECT DisplayDecimalPlaces FROM dbo.tblBasicSystemSettings WHERE id=1');
            """, connection))
        {
            command.Parameters.Add("@groupId", SqlDbType.BigInt).Value = groupId;
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                permissions.Add(new UserPermission(Convert.ToString(reader["ObjectName"]) ?? "",
                    Convert.ToString(reader["TheValues"]) ?? "", Convert.ToString(reader["RolStatu"]) == "1"));
            if (await reader.NextResultAsync(ct) && await reader.ReadAsync(ct)) places = Convert.ToInt32(reader[0]);
        }
        return new UserContext(userId, name, name, groupName, fundName, groupId, permissions, places);
    }

    private static void ValidateCredentials(string? name, string? password)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 50)
            throw new ApiException(4000, "أدخل اسم المستخدم أو رقمه بصورة صحيحة.", "userName");
        if (password is null || password.Length > 512)
            throw new ApiException(4000, "أدخل كلمة المرور بصورة صحيحة.", "password");
    }
    private static void AddIdentifier(SqlCommand command, string identifier)
    {
        var name = identifier.Trim();
        command.Parameters.Add("@name", SqlDbType.NVarChar, 50).Value = name;
        // Preserve exact usernames, but accept the digits produced by Arabic keyboards
        // when interpreting the same field as a user ID.
        var numericName = new string(name.Select(character => character switch
        {
            >= '\u0660' and <= '\u0669' => (char)('0' + character - '\u0660'),
            >= '\u06f0' and <= '\u06f9' => (char)('0' + character - '\u06f0'),
            _ => character
        }).ToArray());
        command.Parameters.Add("@userId", SqlDbType.BigInt).Value =
            long.TryParse(numericName, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
                ? id : DBNull.Value;
    }
    private static ApiException InvalidCredentials() => new(4010, "اسم المستخدم أو رقمه أو كلمة المرور غير صحيحة.", null, 401);
}
