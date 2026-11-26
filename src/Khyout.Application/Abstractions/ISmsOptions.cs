namespace Khyout.Application.Abstractions;

/// <summary>SMS delivery configuration surfaced to the application layer.</summary>
public interface ISmsOptions
{
    /// <summary><c>Logging</c> (development only) or <c>Http</c> (a real gateway).</summary>
    string Provider { get; }

    /// <summary>Gateway endpoint receiving <c>{ to, message, senderId }</c> as JSON.</summary>
    string? Endpoint { get; }

    string? ApiKey { get; }

    string? SenderId { get; }
}
