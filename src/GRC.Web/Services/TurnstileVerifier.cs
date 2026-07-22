using System.Text.Json;
using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Services;

/// <summary>
/// Cloudflare Turnstile server-side verification — the reusable bot-protection component of the Security Framework.
/// Any authentication or public form can call <see cref="VerifyAsync"/> to validate a client token against
/// Cloudflare's siteverify API. Config (site key, secret, enable flag, risk threshold) lives on CompanyProfile
/// and is admin-editable with no code change. Safe by construction: if Turnstile is disabled/unconfigured the
/// verifier reports "not required"; a missing/invalid/expired token is rejected with a clear reason.
/// </summary>
public sealed record TurnstileSettings(bool Enabled, string? SiteKey, int FailThreshold, bool HasSecret);
public sealed record CaptchaResult(bool Ok, string? Error);

public interface ITurnstileVerifier
{
    Task<TurnstileSettings> SettingsAsync(CancellationToken ct = default);
    /// <summary>Verify a Turnstile token server-side. Returns Ok=false with a reason for missing/invalid/expired
    /// tokens or a verification error. Only call when a CAPTCHA is required for the request.</summary>
    Task<CaptchaResult> VerifyAsync(string? token, string? remoteIp, CancellationToken ct = default);
}

public sealed class TurnstileVerifier : ITurnstileVerifier
{
    private const string SiteVerifyUrl = "https://challenges.cloudflare.com/turnstile/v0/siteverify";
    private readonly IAppDbContext _db;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<TurnstileVerifier> _log;
    private readonly ISecretCipher _cipher;
    public TurnstileVerifier(IAppDbContext db, IHttpClientFactory http, ILogger<TurnstileVerifier> log, ISecretCipher cipher)
    { _db = db; _http = http; _log = log; _cipher = cipher; }

    private Task<CompanyProfile?> CfgAsync(CancellationToken ct) =>
        _db.Set<CompanyProfile>().AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);

    public async Task<TurnstileSettings> SettingsAsync(CancellationToken ct = default)
    {
        var c = await CfgAsync(ct);
        var enabled = c is { TurnstileEnabled: true } && !string.IsNullOrWhiteSpace(c.TurnstileSiteKey) && !string.IsNullOrWhiteSpace(c.TurnstileSecretKey);
        return new TurnstileSettings(enabled, c?.TurnstileSiteKey, Math.Max(0, c?.CaptchaFailThreshold ?? 0), !string.IsNullOrEmpty(c?.TurnstileSecretKey));
    }

    public async Task<CaptchaResult> VerifyAsync(string? token, string? remoteIp, CancellationToken ct = default)
    {
        var c = await CfgAsync(ct);
        if (c is null || string.IsNullOrWhiteSpace(c.TurnstileSecretKey))
            return new CaptchaResult(false, "Security check is not configured.");
        if (string.IsNullOrWhiteSpace(token))
            return new CaptchaResult(false, "Please complete the security check.");

        try
        {
            var form = new List<KeyValuePair<string, string>>
            {
                new("secret", _cipher.Decrypt(c.TurnstileSecretKey!)),   // stored encrypted (legacy plaintext passes through)
                new("response", token!),
            };
            if (!string.IsNullOrWhiteSpace(remoteIp)) form.Add(new("remoteip", remoteIp!));

            using var client = _http.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(8);
            using var resp = await client.PostAsync(SiteVerifyUrl, new FormUrlEncodedContent(form), ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            var ok = doc.RootElement.TryGetProperty("success", out var s) && s.GetBoolean();
            if (ok) return new CaptchaResult(true, null);
            var codes = doc.RootElement.TryGetProperty("error-codes", out var e) && e.ValueKind == JsonValueKind.Array
                ? string.Join(",", e.EnumerateArray().Select(x => x.GetString())) : "";
            _log.LogWarning("Turnstile verification failed: {Codes}", codes);
            var friendly = codes.Contains("timeout-or-duplicate") || codes.Contains("invalid-input-response")
                ? "The security check expired — please try again." : "Security check failed. Please try again.";
            return new CaptchaResult(false, friendly);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Turnstile verification error");
            return new CaptchaResult(false, "Could not complete the security check — please try again.");
        }
    }
}
