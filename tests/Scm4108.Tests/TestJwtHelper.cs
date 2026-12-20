using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.IdentityModel.Tokens;

namespace Scm4108.Tests;

/// <summary>
/// Generates ephemeral HS256 signing keys and test JWTs for automated integration and security tests.
/// No static secrets are committed to source control.
/// </summary>
public static class TestJwtHelper
{
    public const string Issuer = "scm-4108-auth";
    public const string Audience = "scm-4108-api";

    // Generated randomly once per test process.
    public static string SecretKey { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    public static string WrongSecretKey { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    public static void ConfigureTestJwt(IWebHostBuilder builder)
    {
        builder.UseSetting("Jwt:SecretKey", SecretKey);
        builder.UseSetting("Jwt:Issuer", Issuer);
        builder.UseSetting("Jwt:Audience", Audience);
    }

    public static string CreateToken(
        string role = "Admin",
        string subject = "test-user",
        string? secretKey = null,
        string? issuer = null,
        string? audience = null,
        TimeSpan? lifetime = null,
        DateTime? expiresUtc = null,
        bool includeExpiration = true)
    {
        var keyBytes = Encoding.UTF8.GetBytes(secretKey ?? SecretKey);
        var credentials = new SigningCredentials(new SymmetricSecurityKey(keyBytes), SecurityAlgorithms.HmacSha256);

        var now = DateTime.UtcNow;
        var exp = expiresUtc ?? now.Add(lifetime ?? TimeSpan.FromMinutes(30));
        var nbf = exp <= now ? exp.AddMinutes(-5) : now.AddSeconds(-5);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, subject),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new(ClaimTypes.Role, role),
            new("role", role)
        };

        var token = new JwtSecurityToken(
            issuer: issuer ?? Issuer,
            audience: audience ?? Audience,
            claims: claims,
            notBefore: includeExpiration ? nbf : null,
            expires: includeExpiration ? exp : null,
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public static string CreateAdminToken(string subject = "test-admin") =>
        CreateToken(role: "Admin", subject: subject);

    public static string CreateUserToken(string subject = "test-user") =>
        CreateToken(role: "User", subject: subject);

    public static void SetBearerToken(HttpClient client, string token) =>
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
}
