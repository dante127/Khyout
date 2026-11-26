using Khyout.Application.Abstractions;
using Microsoft.Extensions.Configuration;

namespace Khyout.Infrastructure.Messaging.Sms;

public sealed class SmsOptions(IConfiguration configuration) : ISmsOptions
{
    public string Provider => configuration["Sms:Provider"] ?? SmsProviders.Logging;

    public string? Endpoint => configuration["Sms:Endpoint"];

    public string? ApiKey => configuration["Sms:ApiKey"];

    public string? SenderId => configuration["Sms:SenderId"];
}

/// <summary>Provider names accepted in <c>Sms:Provider</c>.</summary>
public static class SmsProviders
{
    public const string Logging = "Logging";
    public const string Http = "Http";
}
