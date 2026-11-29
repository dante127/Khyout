using System.Security.Cryptography;
using System.Text;
using Khyout.Application.Abstractions;
using Khyout.Application.Common;
using Khyout.Domain.Common;
using Khyout.Domain.Entities;
using Khyout.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Khyout.Infrastructure.Identity;

/// <summary>
/// Issues JWT access tokens (15 min) and rotating refresh tokens (30 days, stored hashed).
/// JWT claims: sub (user id), name, role, companyId.
/// </summary>
public sealed class JwtTokenService(
    IAppDbContext db,
    ITransactionalExecutor transactions,
    IDateTimeProvider clock,
    IConfiguration configuration,
    ILogger<JwtTokenService> logger)
    : ITokenService
{
    private const int AccessTokenMinutes = 15;
    private const int RefreshTokenDays = 30;

    private enum RotationOutcome { Rotated, Expired, Reused }

    public async Task<TokenPair> IssueAsync(
        Guid userId,
        string fullName,
        UserRole role,
        Guid? companyId,
        CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var accessToken = CreateAccessToken(userId, fullName, role, companyId, now);
        var refreshRaw = GenerateRefreshToken();
        var refreshToken = RefreshToken.Create(userId, HashToken(refreshRaw), now, TimeSpan.FromDays(RefreshTokenDays));

        db.RefreshTokens.Add(refreshToken);
        await db.SaveChangesAsync(cancellationToken);

        return new TokenPair(accessToken, refreshRaw, now.AddMinutes(AccessTokenMinutes), refreshToken.ExpiresAt);
    }

    public async Task RevokeAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        var tokenHash = HashToken(refreshToken);
        var now = clock.UtcNow;
        await db.RefreshTokens
            .Where(t => t.TokenHash == tokenHash && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), cancellationToken);
    }

    public async Task<TokenPair> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var tokenHash = HashToken(refreshToken);

        // Read without tracking: the conditional UPDATE below must be the only writer, otherwise
        // EF would emit an unconditional UPDATE and two concurrent callers would both "win".
        var existing = await db.RefreshTokens
            .AsNoTracking()
            .Include(t => t.User)
            .FirstOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken)
            ?? throw new DomainRuleException("refresh_invalid", "Refresh token is not recognized.");

        var user = existing.User;
        if (!user.IsActive)
        {
            throw new ForbiddenException("This account is disabled.");
        }

        var newRaw = GenerateRefreshToken();
        var newToken = RefreshToken.Create(user.Id, HashToken(newRaw), now, TimeSpan.FromDays(RefreshTokenDays));

        // Claim and replacement share one transaction: a failed claim must not leave the old token
        // revoked with no successor, and a successful claim must not be observable without one.
        // Rejections are returned rather than thrown: a throw would roll back the family revocation.
        var outcome = await transactions.ExecuteSerializedAsync(
            $"refresh-rotate:{existing.Id}",
            async ct =>
            {
                // Single atomic claim. Only one caller can move this row from "active" to
                // "revoked"; everyone else affects zero rows and is rejected.
                var claimed = await db.RefreshTokens
                    .Where(t => t.Id == existing.Id && t.RevokedAt == null && t.ExpiresAt > now)
                    .ExecuteUpdateAsync(
                        setters => setters
                            .SetProperty(t => t.RevokedAt, now)
                            .SetProperty(t => t.ReplacedByTokenId, newToken.Id),
                        ct);

                if (claimed == 1)
                {
                    db.RefreshTokens.Add(newToken);
                    await db.SaveChangesAsync(ct);
                    return RotationOutcome.Rotated;
                }

                // An expired token is routine. A token still within its lifetime that is already
                // revoked was presented a second time: treat it as a theft signal and revoke every
                // live session for this user, so the attacker and the victim both must sign in again.
                if (existing.ExpiresAt <= now)
                {
                    return RotationOutcome.Expired;
                }

                await db.RefreshTokens
                    .Where(t => t.UserId == user.Id && t.RevokedAt == null)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.RevokedAt, now), ct);

                return RotationOutcome.Reused;
            },
            cancellationToken);

        switch (outcome)
        {
            case RotationOutcome.Expired:
                throw new DomainRuleException(
                    "refresh_expired",
                    "Refresh token has expired or was revoked. Sign in again.");
            case RotationOutcome.Reused:
                logger.LogWarning("Refresh token reuse detected for user {UserId}; all sessions revoked.", user.Id);
                throw new DomainRuleException(
                    "refresh_reused",
                    "This refresh token has already been used. Sign in again.");
        }

        var accessToken = CreateAccessToken(user.Id, user.FullName, user.Role, user.CompanyId, now);
        return new TokenPair(accessToken, newRaw, now.AddMinutes(AccessTokenMinutes), newToken.ExpiresAt);
    }

    private string CreateAccessToken(Guid userId, string fullName, UserRole role, Guid? companyId, DateTimeOffset now)
    {
        var jwt = JwtOptions.From(configuration);

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = jwt.Issuer,
            Audience = jwt.Audience,
            // Both bounds come from the injected clock. Leaving NotBefore unset lets the handler
            // default it to DateTime.UtcNow, which produces an inverted lifetime (nbf after exp)
            // on any host whose clock is not system time — the integration suite's frozen clock.
            NotBefore = now.UtcDateTime,
            IssuedAt = now.UtcDateTime,
            Expires = now.AddMinutes(AccessTokenMinutes).UtcDateTime,
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)),
                SecurityAlgorithms.HmacSha256),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = userId.ToString(),
                ["name"] = fullName,
                ["role"] = role.ToString(),
                ["companyId"] = companyId?.ToString() ?? string.Empty
            }
        };

        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    private static string GenerateRefreshToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));

    private static string HashToken(string rawToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));
}
