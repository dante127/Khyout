using Khyout.Application.Features.Auth;

namespace Khyout.Api.Auth;

/// <summary>
/// Session response body. The refresh token never appears here; it lives only in the
/// httpOnly cookie, so page scripts (and any XSS payload) cannot read it.
/// </summary>
public sealed record SessionResponse(
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    DateTimeOffset RefreshTokenExpiresAt);

/// <summary>Issues, reads, and clears the refresh-token cookie.</summary>
public static class RefreshCookie
{
    public const string Name = "khyout_rt";

    // Scoped to the auth endpoints, so the token is not sent with ordinary API calls.
    private const string CookiePath = "/api/v1/auth";

    public static SessionResponse Issue(HttpResponse response, TokenPairDto pair)
    {
        response.Cookies.Append(Name, pair.RefreshToken, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Path = CookiePath,
            Expires = pair.RefreshTokenExpiresAt,
        });

        return new SessionResponse(pair.AccessToken, pair.AccessTokenExpiresAt, pair.RefreshTokenExpiresAt);
    }

    public static string? Read(HttpRequest request) =>
        request.Cookies.TryGetValue(Name, out var value) && !string.IsNullOrEmpty(value) ? value : null;

    public static void Clear(HttpResponse response) =>
        response.Cookies.Delete(Name, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Path = CookiePath,
        });
}
