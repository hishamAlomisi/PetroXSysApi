using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Extensions.Caching.Memory;
using System.Security.Cryptography;

namespace PetroX.Api.Infrastructure;

public sealed record AuthTokenDto(string AccessToken, string TokenType, DateTimeOffset ExpiresAt, UserContext User);

public sealed class TokenService(IConfiguration configuration, IMemoryCache cache)
{
    public string DatabaseTokenScope(string databaseScope) => Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(configuration["Jwt:Key"]!),Encoding.UTF8.GetBytes(databaseScope)));
    public AuthTokenDto Create(UserContext user,string databaseScope="")
    {
        var expires = DateTimeOffset.UtcNow.AddMinutes(configuration.GetValue("Jwt:AccessTokenMinutes", 30));
        var claims = new[] {
            new Claim(JwtRegisteredClaimNames.Sub, user.UserId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new Claim(ClaimTypes.Name, user.UserName),
            new Claim("petrox_scope",DatabaseTokenScope(databaseScope))
        };
        var token = new JwtSecurityToken(configuration["Jwt:Issuer"], configuration["Jwt:Audience"], claims,
            DateTime.UtcNow, expires.UtcDateTime, new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(configuration["Jwt:Key"]!)), SecurityAlgorithms.HmacSha256));
        return new(new JwtSecurityTokenHandler().WriteToken(token), "Bearer", expires, user);
    }
    public bool IsRevoked(string? id) => id is not null && cache.TryGetValue("revoked:" + id, out _);
    public void Revoke(ClaimsPrincipal user)
    {
        var id = user.FindFirstValue(JwtRegisteredClaimNames.Jti);
        if (id is not null) cache.Set("revoked:" + id, true, TimeSpan.FromMinutes(configuration.GetValue("Jwt:AccessTokenMinutes", 30) + 1));
    }
}
