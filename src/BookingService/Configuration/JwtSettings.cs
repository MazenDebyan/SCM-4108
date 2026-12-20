using System.Text;

namespace Scm4108.BookingService.Configuration;

/// <summary>
/// Runtime JWT validation configuration loaded from environment variables or configuration keys.
/// Secrets must never be committed to Git.
/// </summary>
public sealed class JwtSettings
{
    public const int MinimumSecretLength = 32;

    public required string SecretKey { get; init; }
    public required string Issuer { get; init; }
    public required string Audience { get; init; }

    public byte[] GetSigningKeyBytes() => Encoding.UTF8.GetBytes(SecretKey);

    public static JwtSettings Load(IConfiguration configuration)
    {
        var secretKey = FirstNonEmpty(
            Environment.GetEnvironmentVariable("JWT_SECRET_KEY"),
            configuration["Jwt:SecretKey"]);

        var issuer = FirstNonEmpty(
            Environment.GetEnvironmentVariable("JWT_ISSUER"),
            configuration["Jwt:Issuer"],
            "scm-4108-auth");

        var audience = FirstNonEmpty(
            Environment.GetEnvironmentVariable("JWT_AUDIENCE"),
            configuration["Jwt:Audience"],
            "scm-4108-api");

        if (string.IsNullOrWhiteSpace(secretKey) || Encoding.UTF8.GetByteCount(secretKey) < MinimumSecretLength)
        {
            throw new InvalidOperationException(
                $"JWT_SECRET_KEY (or Jwt:SecretKey) must be supplied at runtime and be at least {MinimumSecretLength} bytes for HS256.");
        }

        return new JwtSettings
        {
            SecretKey = secretKey,
            Issuer = issuer,
            Audience = audience
        };
    }

    private static string FirstNonEmpty(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate.Trim();
            }
        }

        return string.Empty;
    }
}
