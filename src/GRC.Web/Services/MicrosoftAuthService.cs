using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;
using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace GRC.Web.Services;

/// <summary>Verified identity returned by a successful Microsoft sign-in.</summary>
public sealed record MicrosoftUserInfo(string? Email, string? Upn, string? Name, string Subject, string? TenantId);

/// <summary>
/// "Sign in with Microsoft" (Entra ID / Azure AD) using the OIDC authorization-code flow.
/// Config (tenant/client id/secret) lives on <see cref="CompanyProfile"/> and is read live, so the feature
/// is a safe no-op until an admin fills it in and enables it. Only the id_token — obtained server-to-server
/// over TLS AND signature-validated against the tenant's published keys — is trusted; the email in it is then
/// matched to an existing ERP user by the caller.
/// </summary>
public interface IMicrosoftAuthService
{
    Task<bool> IsEnabledAsync(CancellationToken ct = default);
    /// <summary>Build the Microsoft authorize URL to redirect the browser to (null when disabled/misconfigured).</summary>
    Task<string?> BuildAuthorizeUrlAsync(string redirectUri, string state, string nonce, CancellationToken ct = default);
    /// <summary>Exchange the returned code for an id_token, validate it (signature/issuer/audience/nonce/lifetime), and return the identity.</summary>
    Task<MicrosoftUserInfo?> ExchangeAndValidateAsync(string code, string redirectUri, string expectedNonce, CancellationToken ct = default);
}

public sealed class MicrosoftAuthService : IMicrosoftAuthService
{
    private readonly IAppDbContext _db;
    private readonly IHttpClientFactory _httpFactory;
    private readonly ILogger<MicrosoftAuthService> _log;
    private readonly ISecretCipher _cipher;
    // One metadata manager per authority (keys are cached + auto-refreshed by ConfigurationManager).
    private static readonly ConcurrentDictionary<string, ConfigurationManager<OpenIdConnectConfiguration>> _cfgManagers = new();

    public MicrosoftAuthService(IAppDbContext db, IHttpClientFactory httpFactory, ILogger<MicrosoftAuthService> log, ISecretCipher cipher)
    { _db = db; _httpFactory = httpFactory; _log = log; _cipher = cipher; }

    private sealed record MsCfg(string Tenant, string ClientId, string ClientSecret);

    private async Task<MsCfg?> CfgAsync(CancellationToken ct)
    {
        var c = await _db.Set<CompanyProfile>().AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        if (c is null || !c.MicrosoftAuthEnabled) return null;
        var tenant = string.IsNullOrWhiteSpace(c.MicrosoftTenantId) ? "organizations" : c.MicrosoftTenantId!.Trim();
        if (string.IsNullOrWhiteSpace(c.MicrosoftClientId) || string.IsNullOrWhiteSpace(c.MicrosoftClientSecret)) return null;
        return new MsCfg(tenant, c.MicrosoftClientId!.Trim(), _cipher.Decrypt(c.MicrosoftClientSecret!));   // stored encrypted (legacy plaintext passes through)
    }

    public async Task<bool> IsEnabledAsync(CancellationToken ct = default) => await CfgAsync(ct) is not null;

    private static string Authority(string tenant) => $"https://login.microsoftonline.com/{tenant}/v2.0";
    private static string AuthorizeEndpoint(string tenant) => $"https://login.microsoftonline.com/{tenant}/oauth2/v2.0/authorize";
    private static string TokenEndpoint(string tenant) => $"https://login.microsoftonline.com/{tenant}/oauth2/v2.0/token";

    public async Task<string?> BuildAuthorizeUrlAsync(string redirectUri, string state, string nonce, CancellationToken ct = default)
    {
        var cfg = await CfgAsync(ct);
        if (cfg is null) return null;
        var q = new Dictionary<string, string?>
        {
            ["client_id"] = cfg.ClientId,
            ["response_type"] = "code",
            ["redirect_uri"] = redirectUri,
            ["response_mode"] = "query",
            ["scope"] = "openid profile email",
            ["state"] = state,
            ["nonce"] = nonce,
            ["prompt"] = "select_account",
        };
        var qs = string.Join("&", q.Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value ?? "")}"));
        return AuthorizeEndpoint(cfg.Tenant) + "?" + qs;
    }

    public async Task<MicrosoftUserInfo?> ExchangeAndValidateAsync(string code, string redirectUri, string expectedNonce, CancellationToken ct = default)
    {
        var cfg = await CfgAsync(ct);
        if (cfg is null) return null;
        try
        {
            var http = _httpFactory.CreateClient();
            var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = cfg.ClientId,
                ["client_secret"] = cfg.ClientSecret,
                ["code"] = code,
                ["redirect_uri"] = redirectUri,
                ["grant_type"] = "authorization_code",
                ["scope"] = "openid profile email",
            });
            using var resp = await http.PostAsync(TokenEndpoint(cfg.Tenant), form, ct);
            var json = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                _log.LogWarning("Microsoft token exchange failed ({Status}): {Body}", (int)resp.StatusCode, json);
                return null;
            }
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("id_token", out var idTokenEl)) return null;
            var idToken = idTokenEl.GetString();
            if (string.IsNullOrEmpty(idToken)) return null;

            var oidc = await MetadataAsync(cfg.Tenant, ct);
            var tenantIsGuid = Guid.TryParse(cfg.Tenant, out _);
            var validation = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                IssuerSigningKeys = oidc.SigningKeys,
                ValidateAudience = true,
                ValidAudience = cfg.ClientId,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromMinutes(5),
                ValidateIssuer = true,
                // Single-tenant → pin the issuer to that tenant. Multi-tenant → accept any Microsoft-issued tenant
                // (the real gate is that the email must match an existing ERP user).
                IssuerValidator = (issuer, _, _) =>
                {
                    if (tenantIsGuid)
                    {
                        var expected = $"https://login.microsoftonline.com/{cfg.Tenant}/v2.0";
                        if (!string.Equals(issuer, expected, StringComparison.OrdinalIgnoreCase))
                            throw new SecurityTokenInvalidIssuerException($"Unexpected issuer {issuer}");
                        return issuer;
                    }
                    if ((issuer.StartsWith("https://login.microsoftonline.com/", StringComparison.OrdinalIgnoreCase)
                         || issuer.StartsWith("https://sts.windows.net/", StringComparison.OrdinalIgnoreCase))
                        && issuer.EndsWith("/v2.0", StringComparison.OrdinalIgnoreCase))
                        return issuer;
                    throw new SecurityTokenInvalidIssuerException($"Unexpected issuer {issuer}");
                },
            };
            var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
            var principal = handler.ValidateToken(idToken, validation, out var validated);
            var jwt = (JwtSecurityToken)validated;

            var nonce = jwt.Claims.FirstOrDefault(c => c.Type == "nonce")?.Value;
            if (!string.Equals(nonce, expectedNonce, StringComparison.Ordinal))
            {
                _log.LogWarning("Microsoft id_token nonce mismatch");
                return null;
            }
            string? Claim(params string[] types) => types.Select(t => jwt.Claims.FirstOrDefault(c => c.Type == t)?.Value).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
            return new MicrosoftUserInfo(
                Email: Claim("email"),
                Upn: Claim("preferred_username", "upn"),
                Name: Claim("name"),
                Subject: Claim("sub", "oid") ?? "",
                TenantId: Claim("tid"));
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Microsoft sign-in validation failed");
            return null;
        }
    }

    private static Task<OpenIdConnectConfiguration> MetadataAsync(string tenant, CancellationToken ct)
    {
        var metadataAddress = $"{Authority(tenant)}/.well-known/openid-configuration";
        var mgr = _cfgManagers.GetOrAdd(metadataAddress,
            addr => new ConfigurationManager<OpenIdConnectConfiguration>(addr, new OpenIdConnectConfigurationRetriever(), new HttpDocumentRetriever { RequireHttps = true }));
        return mgr.GetConfigurationAsync(ct);
    }
}
