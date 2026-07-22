namespace GRC.Application.Common;

/// <summary>Bound from configuration section "Jwt".</summary>
public class JwtSettings
{
    public string Issuer { get; set; } = "GRC";
    public string Audience { get; set; } = "GRC.Client";
    public string Key { get; set; } = string.Empty;        // signing secret (env/user-secrets in prod)
    public int AccessTokenMinutes { get; set; } = 60;
    public int RefreshTokenDays { get; set; } = 7;
    public int MaxSessionsPerUser { get; set; } = 3;       // concurrent live sessions per account (oldest evicted)
}
