using Microsoft.Extensions.Configuration;

namespace Khyout.Infrastructure.Identity;

/// <summary>
/// The single reader for the <c>Auth:Jwt</c> configuration section. Token issuing and bearer
/// validation both use this, so their issuer, audience, and key cannot drift apart.
/// </summary>
public sealed record JwtOptions(string Issuer, string Audience, string SigningKey)
{
    public const string SectionPath = "Auth:Jwt";

    public static JwtOptions From(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionPath);
        var signingKey = section["SigningKey"]
            ?? throw new InvalidOperationException("Auth:Jwt:SigningKey is not configured.");

        return new JwtOptions(
            Issuer: section["Issuer"] ?? "khyout",
            Audience: section["Audience"] ?? "khyout",
            SigningKey: signingKey);
    }
}
