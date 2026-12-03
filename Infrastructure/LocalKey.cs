using System.Security.Cryptography;
using System.Text;

namespace PetroX.Api.Infrastructure;

public static class LocalKey
{
    public static string LoadOrCreate(IConfiguration configuration, IWebHostEnvironment environment)
    {
        var configured = configuration["Jwt:Key"];
        if (!string.IsNullOrEmpty(configured))
        {
            if (Encoding.UTF8.GetByteCount(configured) < 32) throw new InvalidOperationException("Jwt:Key must contain at least 32 UTF-8 bytes.");
            return configured;
        }
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Configure Jwt__Key with at least 32 random bytes.");
        var folder = Path.Combine(environment.ContentRootPath, ".local");
        Directory.CreateDirectory(folder);
        var fileName = configuration["Jwt:LocalKeyName"] ?? "jwt-key.bin";
        if (fileName != Path.GetFileName(fileName)) throw new InvalidOperationException("Jwt:LocalKeyName must be a file name.");
        var file = Path.Combine(folder, fileName);
        var entropy = Encoding.UTF8.GetBytes("petroX_api.Jwt.v1");
        if (!File.Exists(file))
        {
            var bytes = RandomNumberGenerator.GetBytes(48);
            using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write(ProtectedData.Protect(bytes, entropy, DataProtectionScope.CurrentUser));
        }
        return Convert.ToBase64String(ProtectedData.Unprotect(File.ReadAllBytes(file), entropy, DataProtectionScope.CurrentUser));
    }
}
