using Khyout.Api.Auth;
using Khyout.Api.Contracts;
using Khyout.Application.Common.Cqrs;
using Khyout.Application.Features.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Khyout.Api.Controllers;

[ApiController]
[Route("api/v1/auth")]
public sealed class AuthController(ISender sender) : ControllerBase
{
    [AllowAnonymous]
    [EnableRateLimiting("otp")]
    [HttpPost("otp/request")]
    public async Task<ActionResult<ApiResponse<object?>>> RequestOtp(RequestOtpCommand command, CancellationToken cancellationToken)
    {
        await sender.Send(command, cancellationToken);
        return Ok(ApiResponse.OkEmpty());
    }

    [AllowAnonymous]
    [EnableRateLimiting("otp")]
    [HttpPost("otp/verify")]
    public async Task<ActionResult<ApiResponse<SessionResponse>>> VerifyOtp(VerifyOtpCommand command, CancellationToken cancellationToken)
        => Ok(ApiResponse.Ok(RefreshCookie.Issue(Response, await sender.Send(command, cancellationToken))));

    [AllowAnonymous]
    [EnableRateLimiting("otp")]
    [HttpPost("refresh")]
    public async Task<ActionResult<ApiResponse<SessionResponse>>> Refresh(CancellationToken cancellationToken)
    {
        var refreshToken = RefreshCookie.Read(Request);
        if (refreshToken is null)
        {
            return Unauthorized();
        }

        var pair = await sender.Send(new RefreshTokenCommand(refreshToken), cancellationToken);
        return Ok(ApiResponse.Ok(RefreshCookie.Issue(Response, pair)));
    }

    [AllowAnonymous]
    [HttpPost("logout")]
    public async Task<ActionResult<ApiResponse<object?>>> Logout(CancellationToken cancellationToken)
    {
        var token = RefreshCookie.Read(Request);
        if (token is not null)
        {
            await sender.Send(new LogoutCommand(token), cancellationToken);
        }

        RefreshCookie.Clear(Response);
        return Ok(ApiResponse.OkEmpty());
    }
}
