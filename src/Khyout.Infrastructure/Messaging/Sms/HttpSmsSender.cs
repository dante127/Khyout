using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Khyout.Application.Abstractions;
using Microsoft.Extensions.Logging;

namespace Khyout.Infrastructure.Messaging.Sms;

/// <summary>
/// HTTP gateway sender: POSTs <c>{ to, message, senderId }</c> to <c>Sms:Endpoint</c> with the
/// API key in the <c>X-Api-Key</c> header. The exact gateway is deliberately not baked in — any
/// provider exposing this shape works. Failures are logged and rethrown so the caller (and the
/// request log) sees that no code was delivered instead of a silent success.
/// </summary>
public sealed class HttpSmsSender(
    HttpClient httpClient,
    ISmsOptions options,
    ILogger<HttpSmsSender> logger) : ISmsSender
{
    public async Task SendAsync(string phoneNumber, string message, CancellationToken cancellationToken = default)
    {
        var endpoint = options.Endpoint;
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            throw new InvalidOperationException("Sms:Endpoint is required when Sms:Provider is 'Http'.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(new SmsPayload(phoneNumber, message, options.SenderId))
        };

        if (!string.IsNullOrWhiteSpace(options.ApiKey))
        {
            request.Headers.Add("X-Api-Key", options.ApiKey);
        }

        var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            // The code is NOT logged here: a delivery failure must not leak the OTP into logs.
            logger.LogError("SMS gateway rejected a message with {StatusCode}.", response.StatusCode);
            throw new InvalidOperationException(
                $"SMS gateway returned {(int)response.StatusCode}. The verification code was not delivered.");
        }
    }

    private sealed record SmsPayload(
        [property: JsonPropertyName("to")] string To,
        [property: JsonPropertyName("message")] string Message,
        [property: JsonPropertyName("senderId")] string? SenderId);
}
