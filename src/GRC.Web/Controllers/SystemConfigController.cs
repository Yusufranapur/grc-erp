using System.Text.Json;
using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

/// <summary>
/// System Configuration center (System Administration → System Configuration).
/// The single CompanyProfile row remains the storage + write path for integration settings
/// (api/v1/company-profile — its validation and encrypt-on-write logic is NOT duplicated here).
/// This controller adds what that screen never had:
///   • an overview with per-section status (enabled / configured / last test result),
///   • a Test Connection framework (SMTP, Microsoft, Turnstile, UPayments, Firebase),
///   • audited secret reveal for authorized admins,
///   • encrypted configuration export / import / snapshots / restore.
/// Permission mapping (module "SystemConfig"): Read=View · Edit=Edit · Approve=Test ·
/// FullControl=Reveal/Export/Import/Restore. Only Super Admin + the Admin role are seeded with it.
/// Environments: dev and prod are separate databases, so every value is inherently per-environment —
/// prod credentials can never leak into dev by design.
/// </summary>
[ApiController]
[Route("api/v1/system-config")]
public class SystemConfigController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly ISecretCipher _cipher;
    private readonly ICurrentUser _current;
    private readonly IConfiguration _cfg;
    public SystemConfigController(IAppDbContext db, ISecretCipher cipher, ICurrentUser current, IConfiguration cfg)
    { _db = db; _cipher = cipher; _current = current; _cfg = cfg; }

    private Task<CompanyProfile?> ProfileAsync(CancellationToken ct) =>
        _db.Set<CompanyProfile>().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);

    private void Activity(string action, string detail) =>
        _db.Set<ActivityLog>().Add(new ActivityLog
        {
            UserId = _current.UserId,
            EntityType = "SystemConfig",
            EntityId = action,
            Message = detail,
            WhenUtc = DateTime.UtcNow,
        });

    // Last-test results live as small non-secret AppSettings rows so the overview can show
    // "when was this last verified, by whom, did it pass" without a schema change.
    private async Task StampTestAsync(string integration, bool ok, string? error, CancellationToken ct)
    {
        var key = $"SysCfg.LastTest.{integration}";
        var row = await _db.Set<AppSetting>().Where(s => s.Key == key).OrderByDescending(s => s.Id).FirstOrDefaultAsync(ct);
        if (row is null) { row = new AppSetting { Key = key, Category = "SysCfg" }; _db.Set<AppSetting>().Add(row); }
        row.Value = JsonSerializer.Serialize(new { ok, whenUtc = DateTime.UtcNow, by = _current.UserId, error = ok ? null : Trunc(error, 300) });
        Activity($"Test.{integration}", ok ? $"Test connection OK ({integration})" : $"Test connection FAILED ({integration}): {Trunc(error, 200)}");
        await _db.SaveChangesAsync(ct);
    }

    private static string? Trunc(string? s, int n) => s is null ? null : (s.Length <= n ? s : s[..n]);

    // ───────────────────────── Overview ─────────────────────────

    [HttpGet("overview"), HasPermission("SystemConfig.Read")]
    public async Task<IActionResult> Overview(CancellationToken ct)
    {
        var p = await ProfileAsync(ct);
        var tests = await _db.Set<AppSetting>().AsNoTracking()
            .Where(s => s.Category == "SysCfg" && s.Key.StartsWith("SysCfg.LastTest."))
            .ToListAsync(ct);
        object? Test(string k)
        {
            var row = tests.Where(t => t.Key == $"SysCfg.LastTest.{k}").OrderByDescending(t => t.Id).FirstOrDefault();
            return row?.Value is null ? null : JsonSerializer.Deserialize<object>(row.Value);
        }
        var fbPath = _cfg["Firebase:ServiceAccountPath"];
        var pushConfigured = !string.IsNullOrWhiteSpace(fbPath) && System.IO.File.Exists(fbPath);
        return Ok(new
        {
            sections = new object[]
            {
                new { key = "company",   configured = p is not null && !string.IsNullOrWhiteSpace(p.Name), enabled = true, lastTest = (object?)null },
                new { key = "branding",  configured = !string.IsNullOrWhiteSpace(p?.Logo) || !string.IsNullOrWhiteSpace(p?.BrandColor), enabled = true, lastTest = (object?)null },
                new { key = "smtp",      configured = !string.IsNullOrWhiteSpace(p?.SmtpHost) && !string.IsNullOrEmpty(p?.SmtpPassword), enabled = p?.SmtpEnabled == true, lastTest = Test("smtp") },
                new { key = "microsoft", configured = !string.IsNullOrWhiteSpace(p?.MicrosoftClientId) && !string.IsNullOrEmpty(p?.MicrosoftClientSecret), enabled = p?.MicrosoftAuthEnabled == true, lastTest = Test("microsoft") },
                new { key = "payment",   configured = !string.IsNullOrEmpty(p?.UpayApiToken), enabled = p?.UpayEnabled == true, lastTest = Test("upayments") },
                new { key = "turnstile", configured = !string.IsNullOrWhiteSpace(p?.TurnstileSiteKey) && !string.IsNullOrEmpty(p?.TurnstileSecretKey), enabled = p?.TurnstileEnabled == true, lastTest = Test("turnstile") },
                new { key = "mobile",    configured = pushConfigured, enabled = p?.PushEnabled == true, lastTest = Test("firebase") },
                new { key = "security",  configured = true, enabled = p?.OtpEnabled == true, lastTest = (object?)null },
                new { key = "backup",    configured = true, enabled = true, lastTest = (object?)null },
            },
        });
    }

    // ───────────────────────── Test Connection framework ─────────────────────────
    // Tests always run against the SAVED configuration (save first, then test) — what is verified
    // is exactly what the system will use at 3am, not an unsaved form value.

    public record TestSmtpInput(string? ToEmail);

    [HttpPost("test/smtp"), HasPermission("SystemConfig.Approve")]
    public async Task<IActionResult> TestSmtp([FromBody] TestSmtpInput? input, [FromServices] IEmailSender email, CancellationToken ct)
    {
        var to = input?.ToEmail?.Trim();
        if (string.IsNullOrWhiteSpace(to) && _current.UserId is long uid)
            to = await _db.Set<User>().Where(u => u.Id == uid).Select(u => u.Email).FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(to))
            return Ok(new { ok = false, error = "No recipient email — enter one or set an email on your account." });
        var p = await ProfileAsync(ct);
        var name = string.IsNullOrWhiteSpace(p?.Name) ? "G&R Enterprise" : p!.Name;
        var (html, text) = EmailTemplates.BuildSimple(name, p?.BrandColor, "https://cms.mashayeikhconstruction.com/",
            "SMTP test from System Configuration ✅",
            "If you can read this, the SMTP settings saved in System Configuration are working.");
        var r = await email.SendHtmlAsync(to!, $"{name} — SMTP test", html, text, ct);
        await StampTestAsync("smtp", r.Sent, r.Error, ct);
        return Ok(new { ok = r.Sent, to, error = r.Error });
    }

    /// <summary>Validates Tenant + ClientId + ClientSecret with a real client-credentials token request
    /// against Microsoft Entra ID. Succeeding proves the app registration and secret are valid; the
    /// exact AADSTS error is surfaced when they aren't.</summary>
    [HttpPost("test/microsoft"), HasPermission("SystemConfig.Approve")]
    public async Task<IActionResult> TestMicrosoft([FromServices] IHttpClientFactory httpFactory, CancellationToken ct)
    {
        var p = await ProfileAsync(ct);
        var secret = _cipher.Decrypt(p?.MicrosoftClientSecret);
        if (p is null || string.IsNullOrWhiteSpace(p.MicrosoftClientId) || string.IsNullOrWhiteSpace(secret))
        { await StampTestAsync("microsoft", false, "Client ID or secret not configured.", ct); return Ok(new { ok = false, error = "Client ID or secret not configured — save them first." }); }
        // client-credentials flow needs a REAL tenant (the "organizations" multi-tenant alias can't issue app tokens)
        var tenant = string.IsNullOrWhiteSpace(p.MicrosoftTenantId) ? null : p.MicrosoftTenantId.Trim();
        if (tenant is null)
        { await StampTestAsync("microsoft", false, "Tenant ID required for the test.", ct); return Ok(new { ok = false, error = "Enter the Tenant ID (GUID) to test — the multi-tenant default can't be validated this way." }); }
        try
        {
            var http = httpFactory.CreateClient();
            http.Timeout = TimeSpan.FromSeconds(15);
            var res = await http.PostAsync($"https://login.microsoftonline.com/{Uri.EscapeDataString(tenant)}/oauth2/v2.0/token",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = p.MicrosoftClientId!,
                    ["client_secret"] = secret!,
                    ["grant_type"] = "client_credentials",
                    ["scope"] = "https://graph.microsoft.com/.default",
                }), ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            if (res.IsSuccessStatusCode)
            { await StampTestAsync("microsoft", true, null, ct); return Ok(new { ok = true }); }
            // surface Microsoft's own error description (AADSTS…) — it names the exact problem
            string? desc = null;
            try { desc = JsonDocument.Parse(body).RootElement.TryGetProperty("error_description", out var d) ? d.GetString() : null; } catch { }
            var err = Trunc(desc, 260) ?? $"Microsoft answered {(int)res.StatusCode}.";
            await StampTestAsync("microsoft", false, err, ct);
            return Ok(new { ok = false, error = err });
        }
        catch (Exception ex)
        { await StampTestAsync("microsoft", false, ex.Message, ct); return Ok(new { ok = false, error = "Could not reach Microsoft: " + ex.Message }); }
    }

    /// <summary>Validates the Turnstile SECRET key by calling siteverify with a dummy token: a valid
    /// secret answers "invalid-input-response" (bad token, key fine); a bad secret answers
    /// "invalid-input-secret". The distinction is Cloudflare telling us whether the key is real.</summary>
    [HttpPost("test/turnstile"), HasPermission("SystemConfig.Approve")]
    public async Task<IActionResult> TestTurnstile([FromServices] IHttpClientFactory httpFactory, CancellationToken ct)
    {
        var p = await ProfileAsync(ct);
        var secret = _cipher.Decrypt(p?.TurnstileSecretKey);
        if (string.IsNullOrWhiteSpace(secret))
        { await StampTestAsync("turnstile", false, "Secret key not configured.", ct); return Ok(new { ok = false, error = "Secret key not configured — save it first." }); }
        try
        {
            var http = httpFactory.CreateClient();
            http.Timeout = TimeSpan.FromSeconds(15);
            var res = await http.PostAsync("https://challenges.cloudflare.com/turnstile/v0/siteverify",
                new FormUrlEncodedContent(new Dictionary<string, string> { ["secret"] = secret!, ["response"] = "systemconfig-test" }), ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            var codes = JsonDocument.Parse(body).RootElement.TryGetProperty("error-codes", out var ec)
                ? ec.EnumerateArray().Select(e => e.GetString()).ToList() : new List<string?>();
            if (codes.Contains("invalid-input-secret"))
            { await StampTestAsync("turnstile", false, "Cloudflare rejected the secret key.", ct); return Ok(new { ok = false, error = "Cloudflare rejected the secret key (invalid-input-secret)." }); }
            await StampTestAsync("turnstile", true, null, ct);
            return Ok(new { ok = true, note = "Secret key accepted by Cloudflare." });
        }
        catch (Exception ex)
        { await StampTestAsync("turnstile", false, ex.Message, ct); return Ok(new { ok = false, error = "Could not reach Cloudflare: " + ex.Message }); }
    }

    /// <summary>Validates the UPayments API token by querying a dummy track-id: an authenticated
    /// "not found" proves the token works; an auth error proves it doesn't. The gateway's own
    /// answer is surfaced so the admin sees exactly what UPayments said.</summary>
    [HttpPost("test/upayments"), HasPermission("SystemConfig.Approve")]
    public async Task<IActionResult> TestUpayments([FromServices] IUPaymentsGateway gateway, CancellationToken ct)
    {
        var p = await ProfileAsync(ct);
        if (p is null || string.IsNullOrEmpty(p.UpayApiToken))
        { await StampTestAsync("upayments", false, "API token not configured.", ct); return Ok(new { ok = false, error = "API token not configured — save it first." }); }
        try
        {
            var r = await gateway.GetStatusAsync(p, "SYSCFG-TEST-000", ct);
            var raw = (r.Error ?? r.Raw ?? "").ToLowerInvariant();
            var authProblem = raw.Contains("unauthoriz") || raw.Contains("401") || raw.Contains("invalid token") || raw.Contains("authentication");
            if (authProblem)
            { await StampTestAsync("upayments", false, r.Error ?? "Authentication rejected.", ct); return Ok(new { ok = false, error = "UPayments rejected the token: " + Trunc(r.Error, 200) }); }
            await StampTestAsync("upayments", true, null, ct);
            return Ok(new { ok = true, note = "Token accepted by the gateway (test lookup answered: " + Trunc(r.Error ?? r.ResultText ?? "ok", 120) + ")" });
        }
        catch (Exception ex)
        { await StampTestAsync("upayments", false, ex.Message, ct); return Ok(new { ok = false, error = "Could not reach UPayments: " + ex.Message }); }
    }

    /// <summary>Sends a real push notification to the CURRENT admin's registered devices/browsers.</summary>
    [HttpPost("test/firebase"), HasPermission("SystemConfig.Approve")]
    public async Task<IActionResult> TestFirebase([FromServices] IPushSender push, CancellationToken ct)
    {
        if (!push.Configured)
        { await StampTestAsync("firebase", false, "Server not configured (service-account file missing).", ct); return Ok(new { ok = false, error = "Firebase is not configured on the server (service-account file missing)." }); }
        if (_current.UserId is not long uid)
            return Ok(new { ok = false, error = "No signed-in user." });
        var sent = await push.PushToUserAsync(uid, "System Configuration test 🔔",
            "If you can see this, push notifications are working.", "#dashboard", ct);
        var ok = sent > 0;
        await StampTestAsync("firebase", ok, ok ? null : "No registered device/browser received it — allow notifications on at least one device first.", ct);
        return Ok(new { ok, devices = sent, error = ok ? null : "No registered device/browser for your account — open the web app or mobile app and allow notifications, then retest." });
    }

    // ───────────────────────── Audited secret reveal ─────────────────────────

    private static readonly Dictionary<string, string> RevealableFields = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SmtpPassword"] = "SMTP password",
        ["MicrosoftClientSecret"] = "Microsoft client secret",
        ["TurnstileSecretKey"] = "Turnstile secret key",
        ["UpayApiToken"] = "UPayments API token",
    };

    public record RevealInput(string Field);

    /// <summary>Returns ONE decrypted secret to a FullControl holder. Every reveal is written to the
    /// activity trail (who, which field, when, from which IP) BEFORE the value is returned.</summary>
    [HttpPost("reveal"), HasPermission("SystemConfig.FullControl")]
    public async Task<IActionResult> Reveal([FromBody] RevealInput input, CancellationToken ct)
    {
        if (input?.Field is null || !RevealableFields.TryGetValue(input.Field, out var label))
            return BadRequest(new ProblemDetails { Title = "Unknown secret field.", Status = 400 });
        var p = await ProfileAsync(ct);
        if (p is null) return NotFound();
        var stored = input.Field.ToLowerInvariant() switch
        {
            "smtppassword" => p.SmtpPassword,
            "microsoftclientsecret" => p.MicrosoftClientSecret,
            "turnstilesecretkey" => p.TurnstileSecretKey,
            "upayapitoken" => p.UpayApiToken,
            _ => null,
        };
        if (string.IsNullOrEmpty(stored)) return Ok(new { value = (string?)null, set = false });
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "?";
        Activity("SecretRevealed", $"{label} revealed (IP {ip})");
        await _db.SaveChangesAsync(ct);   // the audit row lands BEFORE the secret leaves the server
        var value = _cipher.Decrypt(stored);
        if (value is null)
            return Ok(new { value = (string?)null, set = true, error = "Stored value can no longer be decrypted (cipher key changed) — re-enter it." });
        return Ok(new { value, set = true });
    }

    // ───────────────────────── Encrypted export / import / snapshots / restore ─────────────────────────

    private static readonly string[] SecretFields = { "SmtpPassword", "MicrosoftClientSecret", "TurnstileSecretKey", "UpayApiToken" };
    private static readonly string[] SkipFields = { "Id", "CreatedAtUtc", "CreatedById", "UpdatedAtUtc", "UpdatedById", "IsDeleted", "DeleteReason", "RowVersion" };

    private string BuildExportJson(CompanyProfile p)
    {
        // secrets are DECRYPTED into the payload (the whole blob is then encrypted) so a backup
        // survives a cipher-key rotation and can be restored on a rebuilt server.
        var dict = new Dictionary<string, object?>();
        foreach (var prop in typeof(CompanyProfile).GetProperties())
        {
            if (SkipFields.Contains(prop.Name) || !prop.CanWrite) continue;
            var v = prop.GetValue(p);
            if (SecretFields.Contains(prop.Name) && v is string s) v = _cipher.Decrypt(s);
            dict[prop.Name] = v;
        }
        return JsonSerializer.Serialize(new { version = 1, takenAtUtc = DateTime.UtcNow, company = dict });
    }

    private async Task<int> ApplyImportAsync(string json, CancellationToken ct)
    {
        var root = JsonDocument.Parse(json).RootElement;
        if (!root.TryGetProperty("company", out var company))
            throw new InvalidOperationException("Not a configuration backup (missing company block).");
        var p = await ProfileAsync(ct);
        if (p is null) { p = new CompanyProfile(); _db.Set<CompanyProfile>().Add(p); }
        var applied = 0;
        foreach (var prop in typeof(CompanyProfile).GetProperties())
        {
            if (SkipFields.Contains(prop.Name) || !prop.CanWrite) continue;
            if (!company.TryGetProperty(prop.Name, out var el)) continue;
            object? v = el.ValueKind switch
            {
                JsonValueKind.Null => null,
                _ => JsonSerializer.Deserialize(el.GetRawText(), prop.PropertyType),
            };
            if (SecretFields.Contains(prop.Name) && v is string s && !string.IsNullOrEmpty(s))
                v = s.StartsWith(SecretCipher.Prefix, StringComparison.Ordinal) ? s : _cipher.Encrypt(s);
            prop.SetValue(p, v); applied++;
        }
        // safety net inherited from the profile screen: never accept a non-official gateway URL from a backup
        if (!string.IsNullOrWhiteSpace(p.UpayBaseUrl) && !CompanyProfileController.IsAllowedGatewayUrl(p.UpayBaseUrl))
            p.UpayBaseUrl = null;
        return applied;
    }

    private async Task SnapshotAsync(string reason, CancellationToken ct)
    {
        var p = await ProfileAsync(ct);
        if (p is null) return;
        _db.Set<ConfigSnapshot>().Add(new ConfigSnapshot
        {
            TakenAtUtc = DateTime.UtcNow,
            TakenById = _current.UserId,
            Reason = reason,
            Blob = _cipher.Encrypt(BuildExportJson(p)),
        });
        // retention: keep the newest 20
        var old = await _db.Set<ConfigSnapshot>().OrderByDescending(s => s.Id).Skip(20).ToListAsync(ct);
        if (old.Count > 0) _db.Set<ConfigSnapshot>().RemoveRange(old);
    }

    [HttpGet("export"), HasPermission("SystemConfig.FullControl")]
    public async Task<IActionResult> Export(CancellationToken ct)
    {
        var p = await ProfileAsync(ct);
        if (p is null) return NotFound(new ProblemDetails { Title = "No configuration to export yet.", Status = 404 });
        await SnapshotAsync("export", ct);
        Activity("Export", "Configuration exported (encrypted)");
        await _db.SaveChangesAsync(ct);
        // returned as JSON (not a streamed file) so the SPA can save it with its normal authed client
        var blob = _cipher.Encrypt(BuildExportJson(p));
        return Ok(new { fileName = $"grc-config-{DateTime.UtcNow:yyyyMMdd-HHmm}.grccfg", blob });
    }

    public record ImportInput(string Blob);

    [HttpPost("import"), HasPermission("SystemConfig.FullControl")]
    public async Task<IActionResult> Import([FromBody] ImportInput input, CancellationToken ct)
    {
        var json = _cipher.Decrypt(input?.Blob?.Trim());
        if (string.IsNullOrEmpty(json) || json == input?.Blob?.Trim())
            return BadRequest(new ProblemDetails { Title = "That file can't be read — it is not a configuration backup from THIS system (or the encryption key has changed).", Status = 400 });
        await SnapshotAsync("before-import", ct);
        int applied;
        try { applied = await ApplyImportAsync(json, ct); }
        catch (Exception ex) { return BadRequest(new ProblemDetails { Title = "Backup file rejected: " + ex.Message, Status = 400 }); }
        Activity("Import", $"Configuration imported ({applied} fields applied)");
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, applied });
    }

    [HttpGet("snapshots"), HasPermission("SystemConfig.FullControl")]
    public async Task<IActionResult> Snapshots(CancellationToken ct)
    {
        var rows = await _db.Set<ConfigSnapshot>().AsNoTracking()
            .OrderByDescending(s => s.Id).Take(20)
            .Select(s => new { s.Id, s.TakenAtUtc, s.Reason, s.TakenById })
            .ToListAsync(ct);
        var userIds = rows.Where(r => r.TakenById != null).Select(r => r.TakenById!.Value).Distinct().ToList();
        var names = await _db.Set<User>().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return Ok(rows.Select(r => new { r.Id, r.TakenAtUtc, r.Reason, by = r.TakenById is long id && names.TryGetValue(id, out var n) ? n : "—" }));
    }

    [HttpPost("snapshots/{id:long}/restore"), HasPermission("SystemConfig.FullControl")]
    public async Task<IActionResult> Restore(long id, CancellationToken ct)
    {
        var snap = await _db.Set<ConfigSnapshot>().AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (snap is null) return NotFound();
        var json = _cipher.Decrypt(snap.Blob);
        if (string.IsNullOrEmpty(json) || json == snap.Blob)
            return BadRequest(new ProblemDetails { Title = "This snapshot can no longer be decrypted (the encryption key has changed since it was taken).", Status = 400 });
        await SnapshotAsync("before-restore", ct);
        var applied = await ApplyImportAsync(json, ct);
        Activity("Restore", $"Configuration restored from snapshot #{id} of {snap.TakenAtUtc:yyyy-MM-dd HH:mm} UTC ({applied} fields)");
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, applied });
    }
}
