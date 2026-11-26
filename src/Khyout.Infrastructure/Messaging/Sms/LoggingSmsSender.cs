using Khyout.Application.Abstractions;
using Microsoft.Extensions.Logging;

namespace Khyout.Infrastructure.Messaging.Sms;

/// <summary>
/// Development stand-in: logs the SMS (OTP codes appear here during local runs).
/// Registered only when <c>Sms:Provider</c> is <c>Logging</c>; <c>AddInfrastructure</c> refuses to
/// start with this sender outside Development, so a production host cannot silently discard codes.
/// </summary>
public sealed class LoggingSmsSender(ILogger<LoggingSmsSender> logger) : ISmsSender
{
    public Task SendAsync(string phoneNumber, string message, CancellationToken cancellationToken = default)
    {
        logger.LogInformation("SMS to {PhoneNumber}: {Message}", phoneNumber, message);
        return Task.CompletedTask;
    }
}
