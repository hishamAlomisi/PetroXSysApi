using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;

namespace PetroX.Api.Infrastructure;

public sealed class Db(IConfiguration configuration, IWebHostEnvironment environment, ConnectionSettings? settings = null)
{
    private readonly ConnectionValue? connectionValue=settings?.Current;
    private readonly string? configuredConnection=configuration.GetConnectionString("PetroX");
    // Never share cached data after switching the configured database/provider.
    // The opaque scope stays on the server and contains no connection credentials.
    public string CacheScope
    {
        get
        {
            var current = connectionValue;
            var identity = current is null
                ? !string.IsNullOrWhiteSpace(configuredConnection) ? configuredConnection : environment.ContentRootPath+"\n"+(configuration["Database:ProtectedConnectionFile"]??".local/current.connection")
                : current.Mode + "\n" + current.ConnectionString + "\n" + current.Url;
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        }
    }

    public async Task<SqlConnection> OpenAsync(CancellationToken ct = default)
    {
        if (connectionValue is { Mode: "remote" })
            throw new ApiException(5031, "هذا الخادم يستخدم مزود API بعيداً؛ لا يوجد اتصال SQL محلي.", null, 503);
        var value = connectionValue?.ConnectionString ?? configuredConnection;
        if (string.IsNullOrWhiteSpace(value))
        {
            var file = configuration["Database:ProtectedConnectionFile"] ?? ".local/current.connection";
            if (!Path.IsPathRooted(file)) file = Path.Combine(environment.ContentRootPath, file);
            if (!File.Exists(file))
                throw new ApiException(5031, "لم يُضبط اتصال قاعدة البيانات على خادم API.", null, 503);
            if (!OperatingSystem.IsWindows())
                throw new ApiException(5031, "اضبط ConnectionStrings__PetroX لاتصال قاعدة البيانات على هذا الخادم.", null, 503);
            value = Encoding.UTF8.GetString(ProtectedData.Unprotect(await File.ReadAllBytesAsync(file, ct),
                Encoding.UTF8.GetBytes("PetroX.TankDailySales.v1"), DataProtectionScope.CurrentUser));
        }
        var builder = new SqlConnectionStringBuilder(value)
        {
            ApplicationName = "petroX_api",
            Pooling = true,
            MaxPoolSize = 50,
            ConnectTimeout = 15
        };
        // Preserve explicitly configured transport settings. Legacy encrypted desktop files
        // omit Encrypt and connect to SQL2008R2; don't silently impose new TDS/TLS requirements.
        if (!builder.ShouldSerialize("Encrypt")) builder.Encrypt = SqlConnectionEncryptOption.Optional;
        var connection = new SqlConnection(builder.ConnectionString);
        try { await connection.OpenAsync(ct); return connection; }
        catch { await connection.DisposeAsync(); throw; }
    }
}
