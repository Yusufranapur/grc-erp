namespace GRC.Application.Abstractions;

/// <summary>Request-level client metadata for the audit trail (IP + user agent). Implemented over
/// IHttpContextAccessor in the Web layer; a null-object is fine outside a request (seeders, workers, tests).</summary>
public interface IClientContext
{
    string? IpAddress { get; }
    string? UserAgent { get; }
}
