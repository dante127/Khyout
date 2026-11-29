using System.Net;
using Microsoft.EntityFrameworkCore;
using FluentAssertions;
using Xunit;

namespace Khyout.Api.IntegrationTests;

/// <summary>
/// Rotation must be replay-safe: a refresh token is single-use, and presenting one twice (the
/// classic stolen-token scenario) must fail rather than mint a second valid session.
/// </summary>
public class RefreshRotationTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public RefreshRotationTests(TestAppFactory factory)
    {
        _factory = factory;
        _factory.InitializeDatabase();
    }

    [Fact]
    public async Task Refresh_token_is_single_use()
    {
        var tokens = await TestApi.OnboardAsync(
            _factory, "+963900600001", "Rotation Buyer", "Rotation Co", "Buyer", "damascus");

        var anon = _factory.CreateClient();

        var (firstStatus, firstData, firstError) = await TestApi.SendAsync(
            anon, HttpMethod.Post, "/api/v1/auth/refresh", new { refreshToken = tokens.RefreshToken });

        firstStatus.Should().Be(HttpStatusCode.OK, "the first rotation should succeed ({0})", firstError?.ToString());
        var rotated = firstData!.Value.GetProperty("refreshToken").GetString()!;
        rotated.Should().NotBe(tokens.RefreshToken, "rotation must issue a new token");

        // Replaying the original token must fail — it was already exchanged.
        var (replayStatus, _, replayError) = await TestApi.SendAsync(
            anon, HttpMethod.Post, "/api/v1/auth/refresh", new { refreshToken = tokens.RefreshToken });

        replayStatus.Should().Be(HttpStatusCode.Conflict, "a used refresh token must be rejected");
        replayError!.Value.GetProperty("code").GetString().Should().Be("refresh_reused");

        // Reuse is a theft signal: the whole family is revoked, so the successor dies too and both
        // the attacker and the legitimate client must sign in again.
        var (successorStatus, _, successorError) = await TestApi.SendAsync(
            anon, HttpMethod.Post, "/api/v1/auth/refresh", new { refreshToken = rotated });

        successorStatus.Should().Be(HttpStatusCode.Conflict, "reuse must revoke the session family ({0})", successorError?.ToString());
    }

    [Fact]
    public async Task Refresh_is_refused_for_a_deactivated_user()
    {
        var tokens = await TestApi.OnboardAsync(
            _factory, "+963900600003", "Disabled Buyer", "Disabled Co", "Buyer", "damascus");

        await _factory.WithDbAsync(async db =>
        {
            var user = await db.Users.FirstAsync(u => u.PhoneNumber == "+963900600003");
            user.Deactivate(_factory.Clock.UtcNow);
            await db.SaveChangesAsync();
            return true;
        });

        var (status, _, error) = await TestApi.SendAsync(
            _factory.CreateClient(), HttpMethod.Post, "/api/v1/auth/refresh", new { refreshToken = tokens.RefreshToken });

        status.Should().Be(HttpStatusCode.Forbidden, "a disabled account must not get a new session ({0})", error?.ToString());
    }

    [Fact]
    public async Task Concurrent_refreshes_with_one_token_yield_exactly_one_pair()
    {
        var tokens = await TestApi.OnboardAsync(
            _factory, "+963900600002", "Concurrent Buyer", "Concurrent Rotation Co", "Buyer", "damascus");

        var anon = _factory.CreateClient();

        var attempts = Enumerable.Range(0, 4)
            .Select(_ => TestApi.SendAsync(
                anon, HttpMethod.Post, "/api/v1/auth/refresh", new { refreshToken = tokens.RefreshToken }))
            .ToArray();

        var results = await Task.WhenAll(attempts);

        results.Count(r => r.Status == HttpStatusCode.OK)
            .Should().Be(1, "only one concurrent refresh may rotate the token");
        results.Count(r => r.Status == HttpStatusCode.Conflict)
            .Should().Be(3, "the losers must be rejected rather than issued a second session");
    }
}
