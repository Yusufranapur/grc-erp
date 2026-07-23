using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ───────────────────────── Numbering ─────────────────────────
[ApiController]
[Route("api/v1/number-sequences")]
public class NumberSequencesController : ControllerBase
{
    private readonly IAppDbContext _db;
    public NumberSequencesController(IAppDbContext db) => _db = db;

    public record SequenceDto(long Id, string Key, string Prefix, int Pad, long NextValue, SequenceScope Scope, int? Year, long? ProjectId, string Format, bool IsActive);
    public record SequenceInput(string Prefix, int Pad, string Format, bool IsActive);

    [HttpGet, HasPermission("Numbering.Read")]
    public async Task<IActionResult> List([FromQuery] string? q, CancellationToken ct)
    {
        var query = _db.Set<NumberSequence>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(s => s.Key.Contains(q) || s.Prefix.Contains(q));
        var data = await query.OrderBy(s => s.Key)
            .Select(s => new SequenceDto(s.Id, s.Key, s.Prefix, s.Pad, s.NextValue, s.Scope, s.Year, s.ProjectId, s.Format, s.IsActive))
            .ToListAsync(ct);
        return Ok(new { data, page = 1, pageSize = data.Count, total = data.Count });
    }

    // Only the display config is editable — NextValue/Key/Scope stay fixed to protect uniqueness.
    [HttpPut("{id:long}"), HasPermission("Numbering.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] SequenceInput input, CancellationToken ct)
    {
        var s = await _db.Set<NumberSequence>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return NotFound();
        s.Prefix = input.Prefix?.Trim() ?? s.Prefix;
        s.Pad = Math.Clamp(input.Pad, 1, 12);
        s.Format = string.IsNullOrWhiteSpace(input.Format) ? s.Format : input.Format.Trim();
        s.IsActive = input.IsActive;
        await _db.SaveChangesAsync(ct);
        return Ok(new SequenceDto(s.Id, s.Key, s.Prefix, s.Pad, s.NextValue, s.Scope, s.Year, s.ProjectId, s.Format, s.IsActive));
    }
}

// ───────────────────────── Audit log (read-only) ─────────────────────────
[ApiController]
[Route("api/v1/audit-logs")]
public class AuditLogsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _current;
    public AuditLogsController(IAppDbContext db, ICurrentUser current) { _db = db; _current = current; }

    [HttpGet, HasPermission("Audit.Read")]
    public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] string? entityType,
        [FromQuery] long? entityId, [FromQuery] long? userId,
        [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default)
    {
        var query = _db.Set<AuditLog>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(a => a.EntityType.Contains(q) || a.Action.Contains(q) || a.Module.Contains(q));
        if (!string.IsNullOrWhiteSpace(entityType)) query = query.Where(a => a.EntityType == entityType);
        if (entityId.HasValue) query = query.Where(a => a.EntityId == entityId.Value.ToString());   // per-record history
        if (userId.HasValue) query = query.Where(a => a.UserId == userId);
        if (from.HasValue) query = query.Where(a => a.WhenUtc >= from);
        if (to.HasValue) query = query.Where(a => a.WhenUtc <= to);

        var total = await query.CountAsync(ct);
        var data = await query.OrderByDescending(a => a.Id).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(a => new
            {
                a.Id,
                userName = _db.Set<User>().Where(u => u.Id == a.UserId).Select(u => u.UserName).FirstOrDefault(),
                fullName = _db.Set<User>().Where(u => u.Id == a.UserId).Select(u => u.FullName).FirstOrDefault(),
                a.Module, a.Action, a.EntityType, a.EntityId, a.WhenUtc
            }).ToListAsync(ct);
        return Ok(new { data, page, pageSize, total });
    }

    [HttpGet("{id:long}"), HasPermission("Audit.Read")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var a = await _db.Set<AuditLog>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        var actor = await _db.Set<User>().AsNoTracking().Where(u => u.Id == a.UserId).Select(u => new { u.UserName, u.FullName }).FirstOrDefaultAsync(ct);
        // Before/After can still hold sensitive business values (secrets are already redacted at write time);
        // only super-admins see the full diff — everyone else gets the metadata.
        var showDiff = _current.IsSuperAdmin;
        return Ok(new
        {
            a.Id, a.Module, a.Action, a.EntityType, a.EntityId, a.WhenUtc, a.IpAddress, a.UserAgent,
            userName = actor?.UserName, fullName = actor?.FullName,
            beforeJson = showDiff ? a.BeforeJson : null,
            afterJson = showDiff ? a.AfterJson : null,
            diffHidden = !showDiff,
        });
    }
}

// ───────────────────────── Company profile / Settings ─────────────────────────
[ApiController]
[Route("api/v1/company-profile")]
public class CompanyProfileController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly ISecretCipher _cipher;
    private readonly IConfiguration _cfg;
    public CompanyProfileController(IAppDbContext db, ISecretCipher cipher, IConfiguration cfg) { _db = db; _cipher = cipher; _cfg = cfg; }

    // Push is "configured" only when the Firebase service-account file actually exists on the server.
    private bool PushConfigured()
    { var p = _cfg["Firebase:ServiceAccountPath"]; return !string.IsNullOrWhiteSpace(p) && System.IO.File.Exists(p); }

    // Allow-list of official UPayments API hosts. The gateway base URL must be HTTPS on one of these — this is the
    // control that stops an admin (or a compromised Settings.Edit account) from redirecting the payment source-of-truth
    // and the API-token destination to an attacker-controlled server (pentest F1).
    private static readonly string[] AllowedGatewayHosts =
        { "uapi.upayments.com", "api.upayments.com", "sandboxapi.upayments.com" };
    public static bool IsAllowedGatewayUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u)
        && u.Scheme == Uri.UriSchemeHttps
        && AllowedGatewayHosts.Contains(u.Host, StringComparer.OrdinalIgnoreCase);

    // HasLogo/HasStamp/HasSignature/HasBackgroundLogo (appended, defaulted) let clients skip the
    // base64 payload entirely (GET ?images=false): the stored logos are ~800 KB each, and shipping
    // them inline made the settings page take seconds to open over the tunnel.
    public record ProfileDto(long Id, string Name, string? Address, string? TaxNumber, string Currency, decimal DefaultVatPct, decimal DefaultRetentionPct, string? Logo,
        string? Phone, string? Email, string? Website, string? BrandColor, string? StampImage, string? SignatureImage, string? BackgroundLogo, int? BackgroundLogoOpacity,
        // Email / SMTP — the stored password is NEVER returned; SmtpHasPassword tells the UI whether one is set.
        bool SmtpEnabled, string? SmtpHost, int SmtpPort, bool SmtpUseSsl, string? SmtpUsername, string? SmtpFromEmail, string? SmtpFromName, bool SmtpHasPassword,
        // Sign in with Microsoft — the client secret is NEVER returned; MicrosoftHasSecret tells the UI whether one is set.
        bool MicrosoftAuthEnabled, string? MicrosoftTenantId, string? MicrosoftClientId, bool MicrosoftHasSecret,
        // Cloudflare Turnstile — the secret key is NEVER returned; TurnstileHasSecret tells the UI whether one is set.
        bool TurnstileEnabled, string? TurnstileSiteKey, int CaptchaFailThreshold, bool TurnstileHasSecret,
        // Login OTP (email verification) + Remember-Me trusted devices.
        bool OtpEnabled, int OtpLength, int OtpExpiryMinutes, int OtpMaxAttempts, int OtpMaxResends, int OtpRememberDays,
        // Cost control (budget gate): company-wide mode + warn threshold.
        CostControlMode BudgetControlMode, int BudgetWarnThresholdPct,
        // Web Push (Firebase): admin on/off toggle + whether the server is configured (service-account file present).
        bool PushEnabled, bool PushConfigured,
        // Online payments (UPayments) — the API token is NEVER returned; UpayHasToken tells the UI whether one is set.
        bool UpayEnabled = false, string? UpayBaseUrl = null, bool UpayHasToken = false,
        bool UpayMultivendor = false, string? UpaySubMerchantIban = null, decimal UpayCommissionFixed = 0,
        bool HasLogo = false, bool HasStamp = false, bool HasSignature = false, bool HasBackgroundLogo = false);
    public record ProfileInput(string Name, string? Address, string? TaxNumber, string Currency, decimal DefaultVatPct, decimal DefaultRetentionPct, string? Logo,
        string? Phone, string? Email, string? Website, string? BrandColor, string? StampImage, string? SignatureImage, string? BackgroundLogo, int? BackgroundLogoOpacity,
        bool SmtpEnabled, string? SmtpHost, int SmtpPort, bool SmtpUseSsl, string? SmtpUsername, string? SmtpPassword, string? SmtpFromEmail, string? SmtpFromName,
        bool MicrosoftAuthEnabled, string? MicrosoftTenantId, string? MicrosoftClientId, string? MicrosoftClientSecret,
        bool TurnstileEnabled, string? TurnstileSiteKey, string? TurnstileSecretKey, int CaptchaFailThreshold,
        bool OtpEnabled = false, int OtpLength = 6, int OtpExpiryMinutes = 10, int OtpMaxAttempts = 5, int OtpMaxResends = 3, int OtpRememberDays = 7,
        CostControlMode BudgetControlMode = CostControlMode.Block, int BudgetWarnThresholdPct = 80, bool PushEnabled = false,
        bool UpayEnabled = false, string? UpayApiToken = null, string? UpayBaseUrl = null,
        bool UpayMultivendor = false, string? UpaySubMerchantIban = null, decimal UpayCommissionFixed = 0);
    public record TestEmailInput(string? ToEmail);

    private static ProfileDto ToDto(CompanyProfile p, bool pushConfigured = false, bool withImages = true) => new(p.Id, p.Name, p.Address, p.TaxNumber, p.Currency, p.DefaultVatPct, p.DefaultRetentionPct, withImages ? p.Logo : null,
        p.Phone, p.Email, p.Website, p.BrandColor, withImages ? p.StampImage : null, withImages ? p.SignatureImage : null, withImages ? p.BackgroundLogo : null, p.BackgroundLogoOpacity ?? 50,
        p.SmtpEnabled, p.SmtpHost, p.SmtpPort, p.SmtpUseSsl, p.SmtpUsername, p.SmtpFromEmail, p.SmtpFromName, !string.IsNullOrEmpty(p.SmtpPassword),
        p.MicrosoftAuthEnabled, p.MicrosoftTenantId, p.MicrosoftClientId, !string.IsNullOrEmpty(p.MicrosoftClientSecret),
        p.TurnstileEnabled, p.TurnstileSiteKey, p.CaptchaFailThreshold, !string.IsNullOrEmpty(p.TurnstileSecretKey),
        p.OtpEnabled, p.OtpLength <= 0 ? 6 : p.OtpLength, p.OtpExpiryMinutes <= 0 ? 10 : p.OtpExpiryMinutes,
        p.OtpMaxAttempts <= 0 ? 5 : p.OtpMaxAttempts, p.OtpMaxResends < 0 ? 3 : p.OtpMaxResends, p.OtpRememberDays <= 0 ? 7 : p.OtpRememberDays,
        p.BudgetControlMode == CostControlMode.Default ? CostControlMode.Block : p.BudgetControlMode,
        p.BudgetWarnThresholdPct is > 0 and <= 100 ? p.BudgetWarnThresholdPct : 80,
        p.PushEnabled, pushConfigured,
        p.UpayEnabled, p.UpayBaseUrl, !string.IsNullOrEmpty(p.UpayApiToken),
        p.UpayMultivendor, p.UpaySubMerchantIban, p.UpayCommissionFixed,
        !string.IsNullOrEmpty(p.Logo), !string.IsNullOrEmpty(p.StampImage),
        !string.IsNullOrEmpty(p.SignatureImage), !string.IsNullOrEmpty(p.BackgroundLogo));

    /// <summary>`?images=false` omits the base64 logo/stamp/signature/background blobs (the Has* booleans
    /// still say which exist) — previews load separately from the cacheable /image/{kind} endpoint.</summary>
    [HttpGet, HasPermission("Settings.Read")]
    public async Task<IActionResult> Get(CancellationToken ct, [FromQuery] bool images = true)
    {
        var p = await _db.Set<CompanyProfile>().AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        if (p is null) return Ok(new ProfileDto(0, "G&R Construction", null, null, "KD", 0, 0, null, null, null, null, null, null, null, null, 50,
            false, null, 587, true, null, null, null, false,
            false, null, null, false,
            false, null, 0, false,
            false, 6, 10, 5, 3, 7,
            CostControlMode.Block, 80, false, PushConfigured()));
        return Ok(ToDto(p, PushConfigured(), images));
    }

    /// <summary>One branding image as real binary with ETag/304 caching, so the browser downloads each
    /// logo once instead of re-receiving ~800 KB of base64 inside every settings-page JSON.</summary>
    [HttpGet("image/{kind}"), HasPermission("Settings.Read")]
    public async Task<IActionResult> Image(string kind, CancellationToken ct)
    {
        var p = await _db.Set<CompanyProfile>().AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        var stored = kind?.ToLowerInvariant() switch
        {
            "logo" => p?.Logo,
            "stamp" => p?.StampImage,
            "signature" => p?.SignatureImage,
            "background" => p?.BackgroundLogo,
            _ => null,
        };
        if (string.IsNullOrEmpty(stored)) return NotFound();
        // stored form is a data URI: data:image/png;base64,....
        var comma = stored.IndexOf(',');
        var header = comma > 0 ? stored[..comma] : "";
        var mime = header.StartsWith("data:") ? header[5..].Split(';')[0] : "image/png";
        byte[] bytes;
        try { bytes = Convert.FromBase64String(comma > 0 ? stored[(comma + 1)..] : stored); }
        catch { return NotFound(); }
        var etag = $"\"{Convert.ToHexString(System.Security.Cryptography.MD5.HashData(bytes))[..16]}\"";
        if (Request.Headers.IfNoneMatch.ToString().Contains(etag))
            return StatusCode(StatusCodes.Status304NotModified);
        Response.Headers.ETag = etag;
        Response.Headers.CacheControl = "private, max-age=86400";
        return File(bytes, string.IsNullOrWhiteSpace(mime) ? "image/png" : mime);
    }

    [HttpPut, HasPermission("Settings.Edit")]
    public async Task<IActionResult> Update([FromBody] ProfileInput input, CancellationToken ct)
    {
        var p = await _db.Set<CompanyProfile>().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        if (p is null) { p = new CompanyProfile(); _db.Set<CompanyProfile>().Add(p); }
        p.Name = input.Name?.Trim() ?? p.Name;
        p.Address = input.Address; p.TaxNumber = input.TaxNumber;
        p.Currency = string.IsNullOrWhiteSpace(input.Currency) ? p.Currency : input.Currency.Trim();
        p.DefaultVatPct = input.DefaultVatPct; p.DefaultRetentionPct = input.DefaultRetentionPct;
        p.Phone = input.Phone; p.Email = input.Email; p.Website = input.Website;
        p.BrandColor = input.BrandColor; p.BackgroundLogoOpacity = input.BackgroundLogoOpacity;
        // Images: ABSENT (null) = keep the stored one, "" = clear it, a data URI = replace. This is what
        // lets clients save the settings form without re-uploading ~800 KB per logo on every save (and
        // protects against a client that fetched ?images=false accidentally wiping the branding).
        static string? Img(string? incoming, string? current) =>
            incoming is null ? current : (incoming.Length == 0 ? null : incoming);
        p.Logo = Img(input.Logo, p.Logo);
        p.StampImage = Img(input.StampImage, p.StampImage);
        p.SignatureImage = Img(input.SignatureImage, p.SignatureImage);
        p.BackgroundLogo = Img(input.BackgroundLogo, p.BackgroundLogo);
        // SMTP — only overwrite the password when a fresh non-empty value is supplied (mirrors the user-password pattern).
        p.SmtpEnabled = input.SmtpEnabled;
        p.SmtpHost = input.SmtpHost?.Trim();
        p.SmtpPort = input.SmtpPort <= 0 ? 587 : input.SmtpPort;
        p.SmtpUseSsl = input.SmtpUseSsl;
        p.SmtpUsername = input.SmtpUsername?.Trim();
        if (!string.IsNullOrWhiteSpace(input.SmtpPassword)) p.SmtpPassword = _cipher.Encrypt(input.SmtpPassword.Trim());   // encrypted at rest
        p.SmtpFromEmail = input.SmtpFromEmail?.Trim();
        p.SmtpFromName = input.SmtpFromName?.Trim();
        // Sign in with Microsoft — only overwrite the client secret when a fresh non-empty value is supplied.
        p.MicrosoftAuthEnabled = input.MicrosoftAuthEnabled;
        p.MicrosoftTenantId = input.MicrosoftTenantId?.Trim();
        p.MicrosoftClientId = input.MicrosoftClientId?.Trim();
        if (!string.IsNullOrWhiteSpace(input.MicrosoftClientSecret)) p.MicrosoftClientSecret = _cipher.Encrypt(input.MicrosoftClientSecret.Trim());   // encrypted at rest
        // Cloudflare Turnstile — secret key is write-only (only overwrite when a fresh non-empty value is supplied).
        p.TurnstileEnabled = input.TurnstileEnabled;
        p.TurnstileSiteKey = input.TurnstileSiteKey?.Trim();
        if (!string.IsNullOrWhiteSpace(input.TurnstileSecretKey)) p.TurnstileSecretKey = _cipher.Encrypt(input.TurnstileSecretKey.Trim());   // encrypted at rest
        p.CaptchaFailThreshold = Math.Max(0, input.CaptchaFailThreshold);
        // Login OTP — refuses to turn ON without working outbound email (otherwise every user is locked out
        // at the code step). Values are clamped to sane bands; the service clamps again at read time.
        if (input.OtpEnabled && (!input.SmtpEnabled || string.IsNullOrWhiteSpace(input.SmtpHost)))
            return BadRequest(new ProblemDetails { Title = "Login OTP needs outbound email: enable + configure SMTP first (and use “Send test email” to verify), then enable OTP.", Status = 400 });
        p.OtpEnabled = input.OtpEnabled;
        p.OtpLength = Math.Clamp(input.OtpLength <= 0 ? 6 : input.OtpLength, 4, 8);
        p.OtpExpiryMinutes = Math.Clamp(input.OtpExpiryMinutes <= 0 ? 10 : input.OtpExpiryMinutes, 1, 60);
        p.OtpMaxAttempts = Math.Clamp(input.OtpMaxAttempts <= 0 ? 5 : input.OtpMaxAttempts, 3, 10);
        p.OtpMaxResends = Math.Clamp(input.OtpMaxResends < 0 ? 3 : input.OtpMaxResends, 0, 10);
        p.OtpRememberDays = Math.Clamp(input.OtpRememberDays <= 0 ? 7 : input.OtpRememberDays, 1, 90);
        // Cost control — company-wide default gate mode (a project can still override; Default is not a valid company value).
        p.BudgetControlMode = input.BudgetControlMode == CostControlMode.Default ? CostControlMode.Block : input.BudgetControlMode;
        p.BudgetWarnThresholdPct = Math.Clamp(input.BudgetWarnThresholdPct is > 0 and <= 100 ? input.BudgetWarnThresholdPct : 80, 1, 100);
        // Web Push — refuse to turn ON unless the server is configured (service-account file present), like OTP↔SMTP.
        if (input.PushEnabled && !PushConfigured())
            return BadRequest(new ProblemDetails { Title = "Push isn't configured on the server yet: place the Firebase service-account file at the configured path first, then enable push.", Status = 400 });
        p.PushEnabled = input.PushEnabled;
        // Online payments (UPayments) — token is write-only + encrypted at rest (SMTP-password pattern).
        // Refuse to turn ON without a token; refuse multivendor without an IBAN (the split would silently not happen).
        if (input.UpayEnabled && string.IsNullOrWhiteSpace(input.UpayApiToken) && string.IsNullOrEmpty(p.UpayApiToken))
            return BadRequest(new ProblemDetails { Title = "Online payments need the UPayments API token — paste it first, then enable.", Status = 400 });
        if (input.UpayMultivendor && string.IsNullOrWhiteSpace(input.UpaySubMerchantIban))
            return BadRequest(new ProblemDetails { Title = "Multivendor split needs the company (sub-merchant) IBAN that receives the money.", Status = 400 });
        p.UpayEnabled = input.UpayEnabled;
        if (!string.IsNullOrWhiteSpace(input.UpayApiToken)) p.UpayApiToken = _cipher.Encrypt(input.UpayApiToken.Trim());
        // SECURITY (pentest F1): the base URL is the SERVER-TO-SERVER source of truth for "is this paid?" AND the
        // host the encrypted API token is sent to. An attacker-controlled URL forges captures + steals the token.
        // Lock it to HTTPS on an official UPayments host — reject anything else, even from a Settings.Edit holder.
        if (!string.IsNullOrWhiteSpace(input.UpayBaseUrl))
        {
            var trimmed = input.UpayBaseUrl.Trim().TrimEnd('/');
            if (!IsAllowedGatewayUrl(trimmed))
                return BadRequest(new ProblemDetails { Title = "Gateway URL must be an official UPayments HTTPS endpoint (e.g. https://uapi.upayments.com/api/v1 or the sandbox).", Status = 400 });
            p.UpayBaseUrl = trimmed;
        }
        p.UpayMultivendor = input.UpayMultivendor;
        p.UpaySubMerchantIban = input.UpaySubMerchantIban?.Trim();
        p.UpayCommissionFixed = Math.Max(0, input.UpayCommissionFixed);
        await _db.SaveChangesAsync(ct);
        // images omitted from the response (Has* flags still present) — no client needs ~1.6 MB back after a save
        return Ok(ToDto(p, PushConfigured(), withImages: false));
    }

    /// <summary>Send a one-off test email so the admin can confirm SMTP settings before relying on them.
    /// Persisted settings are read live, so save first. Returns 200 {sent,error}; never throws on SMTP failure.</summary>
    [HttpPost("test-email"), HasPermission("Settings.Edit")]
    public async Task<IActionResult> TestEmail([FromBody] TestEmailInput input, [FromServices] IEmailSender email,
        [FromServices] ICurrentUser current, CancellationToken ct)
    {
        var to = input?.ToEmail?.Trim();
        if (string.IsNullOrWhiteSpace(to) && current.UserId is long uid)
            to = await _db.Set<User>().Where(u => u.Id == uid).Select(u => u.Email).FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(to)) return BadRequest(new { error = "No recipient email address. Enter one or set an email on your account." });
        var company = await _db.Set<CompanyProfile>().AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        var companyName = string.IsNullOrWhiteSpace(company?.Name) ? "G&R Construction" : company!.Name;
        var (html, text) = EmailTemplates.BuildSimple(companyName, company?.BrandColor, "https://cms.mashayeikhconstruction.com/",
            "Your email settings are working ✅",
            "This is a test email from your G&R Enterprise system. If you can read this, your SMTP settings are configured correctly and workflow notifications will be delivered by email.");
        var r = await email.SendHtmlAsync(to, $"{companyName} ERP — test email", html, text, ct);
        return Ok(new { sent = r.Sent, to, error = r.Error });
    }

    /// <summary>Preview what a workflow notification email looks like (rendered with the live company branding),
    /// without sending anything. <c>kind</c> = needed | approved | rejected | returned. Returns text/html.</summary>
    [HttpGet("email-preview"), HasPermission("Settings.Edit")]
    public async Task<IActionResult> EmailPreview([FromQuery] string? kind, CancellationToken ct)
    {
        var company = await _db.Set<CompanyProfile>().AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        var name = string.IsNullOrWhiteSpace(company?.Name) ? "G&R Construction" : company!.Name;
        var (title, body) = (kind ?? "needed").ToLowerInvariant() switch
        {
            "approved" => ("Your Purchase Order PO-2026-0042 was approved",
                           "Good news — your Purchase Order PO-2026-0042 (KD 12,500) has been approved and is ready for the next step."),
            "rejected" => ("Your Expense EXP-2026-0007 was rejected",
                           "Your Expense EXP-2026-0007 was rejected. Open it to read the approver’s comments, then revise and resubmit if needed."),
            "returned" => ("Your Quotation QTN-2026-0018 was returned for changes",
                           "Your Quotation QTN-2026-0018 was returned. Open it to see what needs adjusting, then resubmit for approval."),
            _ => ("A Purchase Order needs your approval",
                  "A Purchase Order PO-2026-0042 (KD 12,500) submitted by Raji Faraj is waiting for your approval."),
        };
        var (html, _) = EmailTemplates.BuildNotification(name, company?.BrandColor,
            "https://cms.mashayeikhconstruction.com/", "Yusuf Ranapur", title, body, "#approvals");
        return Content(html, "text/html");
    }
}
