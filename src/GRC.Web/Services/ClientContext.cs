using GRC.Application.Abstractions;

namespace GRC.Web.Services;

/// <summary>Request-level client metadata (IP + user agent) for the audit trail, read from the current HTTP request.</summary>
public sealed class ClientContext : IClientContext
{
    private readonly IHttpContextAccessor _http;
    public ClientContext(IHttpContextAccessor http) => _http = http;

    public string? IpAddress => _http.HttpContext?.Connection.RemoteIpAddress?.ToString();
    public string? UserAgent
    {
        get
        {
            var ua = _http.HttpContext?.Request.Headers.UserAgent.ToString();
            return string.IsNullOrWhiteSpace(ua) ? null : (ua.Length > 512 ? ua[..512] : ua);
        }
    }
}
