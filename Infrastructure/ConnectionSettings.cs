using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace PetroX.Api.Infrastructure;

public sealed record ConnectionRequest
{
    public string Mode { get; init; } = "sql";
    public string DatabaseSystem { get; init; } = "SqlServer";
    public string? Server { get; init; }
    public string? Database { get; init; }
    public string Authentication { get; init; } = "windows";
    public string? Username { get; init; }
    public string? Password { get; init; }
    public bool Encrypt { get; init; }
    public string? Url { get; init; }
}

public sealed record ConnectionValue(string Mode, string? ConnectionString, string? Url, string? Username, string? Password);

/// <summary>One atomic runtime value; saved SQL files retain the existing DPAPI format.</summary>
public sealed class ConnectionSettings
{
    private readonly IConfiguration configuration;
    private readonly IWebHostEnvironment environment;
    private ConnectionValue? current;
    private readonly SemaphoreSlim saveLock = new(1, 1);
    public string SetupKey { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    public string InstanceId { get; } = Guid.NewGuid().ToString("N");
    public ConnectionValue? Current => Volatile.Read(ref current);
    public bool Configured => Current != null;
    public string Mode => Current?.Mode ?? "none";

    public ConnectionSettings(IConfiguration configuration, IWebHostEnvironment environment)
    {
        this.configuration = configuration;
        this.environment = environment;
        current = Load();
    }

    private string SqlPath
    {
        get
        {
            var file = configuration["Database:ProtectedConnectionFile"] ?? ".local/current.connection";
            return Path.IsPathRooted(file) ? file : Path.Combine(environment.ContentRootPath, file);
        }
    }
    private string ProviderPath => Path.Combine(environment.ContentRootPath, ".local", "provider.connection");
    private static byte[] SqlEntropy => Encoding.UTF8.GetBytes("PetroX.TankDailySales.v1");
    private static byte[] ProviderEntropy => Encoding.UTF8.GetBytes("PetroX.Api.Provider.v1");

    private ConnectionValue? Load()
    {
        var configured = configuration.GetConnectionString("PetroX");
        if (!string.IsNullOrWhiteSpace(configured)) return new("sql", configured, null, null, null);
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            if (File.Exists(ProviderPath))
                return JsonSerializer.Deserialize<ConnectionValue>(ProtectedData.Unprotect(File.ReadAllBytes(ProviderPath), ProviderEntropy, DataProtectionScope.CurrentUser));
            if (File.Exists(SqlPath))
                return new("sql", Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(SqlPath), SqlEntropy, DataProtectionScope.CurrentUser)), null, null, null);
        }
        catch (CryptographicException) { /* A copied DPAPI file needs setup under the new account. */ }
        catch (JsonException) { }
        return null;
    }

    public static ConnectionValue Validate(ConnectionRequest request)
    {
        if (request.Mode == "remote")
        {
            if (!Uri.TryCreate(request.Url?.Trim(), UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") ||
                !string.IsNullOrEmpty(url.UserInfo) || !string.IsNullOrEmpty(url.Query) || !string.IsNullOrEmpty(url.Fragment))
                throw new ApiException(5032, "أدخل عنوان مزود HTTP أو HTTPS صحيحاً مع المنفذ، دون بيانات دخول داخل العنوان.", "url", 400);
            if (!string.IsNullOrEmpty(request.Username) && string.IsNullOrEmpty(request.Password))
                throw new ApiException(5032, "أدخل كلمة مرور المزود أو اترك حقلي المستخدم وكلمة المرور فارغين.", "password", 400);
            if (string.IsNullOrEmpty(request.Username) && !string.IsNullOrEmpty(request.Password))
                throw new ApiException(5032, "أدخل اسم مستخدم المزود.", "username", 400);
            if ((request.Username?.Length ?? 0) > 256 || (request.Password?.Length ?? 0) > 4096)
                throw new ApiException(5032, "بيانات دخول المزود طويلة جداً.", null, 400);
            return new("remote", null, url.AbsoluteUri.TrimEnd('/') + "/", request.Username, request.Password);
        }
        if (request.Mode != "sql" || request.DatabaseSystem != "SqlServer")
            throw new ApiException(5032, "النظام المدعوم حالياً هو Microsoft SQL Server؛ اختر مزود API للاتصال بنظام آخر.", "databaseSystem", 400);
        if (string.IsNullOrWhiteSpace(request.Server) || request.Server.Length > 256)
            throw new ApiException(5032, "أدخل اسم سيرفر قاعدة البيانات.", "server", 400);
        if (string.IsNullOrWhiteSpace(request.Database) || request.Database.Length > 128 || request.Database.Any(char.IsControl))
            throw new ApiException(5032, "أدخل اسم قاعدة بيانات صحيحاً لا يزيد على 128 حرفاً.", "database", 400);
        if (request.Authentication is not ("windows" or "sql"))
            throw new ApiException(5032, "اختر موثوقية نظام التشغيل أو موثوقية المستخدم.", "authentication", 400);
        if (request.Authentication == "sql" && (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrEmpty(request.Password)))
            throw new ApiException(5032, "اسم المستخدم وكلمة المرور إلزاميان لموثوقية المستخدم.", "username", 400);
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = request.Server.Trim(), InitialCatalog = request.Database.Trim(),
            IntegratedSecurity = request.Authentication == "windows", Encrypt = request.Encrypt ? SqlConnectionEncryptOption.Mandatory : SqlConnectionEncryptOption.Optional,
            ApplicationName = "petroX_api", ConnectTimeout = 15
        };
        if (!builder.IntegratedSecurity) { builder.UserID = request.Username!.Trim(); builder.Password = request.Password; }
        return new("sql", builder.ConnectionString, null, null, null);
    }

    public async Task SaveAsync(ConnectionValue value, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
            throw new ApiException(5032, "الحفظ المشفّر المحلي متاح على Windows. على هذا الخادم اضبط متغير ConnectionStrings__PetroX.", null, 400);
        await saveLock.WaitAsync(ct);
        try
        {
            var path = value.Mode == "sql" ? SqlPath : ProviderPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var bytes = value.Mode == "sql" ? Encoding.UTF8.GetBytes(value.ConnectionString!) : JsonSerializer.SerializeToUtf8Bytes(value);
            var encrypted = ProtectedData.Protect(bytes, value.Mode == "sql" ? SqlEntropy : ProviderEntropy, DataProtectionScope.CurrentUser);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { await File.WriteAllBytesAsync(temporary, encrypted, ct); File.Move(temporary, path, true); }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            if (value.Mode == "sql" && File.Exists(ProviderPath)) File.Delete(ProviderPath);
            Volatile.Write(ref current, value);
            SqlConnection.ClearAllPools();
        }
        finally { saveLock.Release(); }
    }

    public static bool IsLocal(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        return address != null && IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address) &&
               (context.Request.Host.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                IPAddress.TryParse(context.Request.Host.Host, out var host) && IPAddress.IsLoopback(host));
    }
}
