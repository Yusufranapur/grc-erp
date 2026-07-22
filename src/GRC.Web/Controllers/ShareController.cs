using System.Security.Cryptography;
using System.Text;
using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

/// <summary>
/// External sharing (Deep Linking engine): tokenized, expiring, view-only links to a document's
/// CLIENT-COPY PDF for people outside the system (client gets the quotation/invoice, vendor gets the PO).
///
/// Security model:
///   • Creation is authenticated + permission-gated per document type, and only APPROVED documents can
///     be shared (a draft must never reach a client).
///   • The 256-bit token appears once, in the URL returned to the creator; the DB stores its SHA-256.
///   • The anonymous viewer gets ONLY the rendered client-copy PDF — no API surface, no internal figures.
///   • Optional viewer password (locks after 10 wrong tries) · expiry · one-click revoke · every open is
///     audited with IP.
/// Policy is admin-tunable via AppSettings: ExternalShare.Enabled (default true), ExternalShare.DefaultDays
/// (7), ExternalShare.MaxDays (30) — no code changes needed.
/// </summary>
[ApiController]
public class ShareController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _current;
    private readonly IProjectScope _scope;
    private readonly ISharedPdfRenderer _pdf;
    private readonly IConfiguration _cfg;
    public ShareController(IAppDbContext db, ICurrentUser current, IProjectScope scope, ISharedPdfRenderer pdf, IConfiguration cfg)
    { _db = db; _current = current; _scope = scope; _pdf = pdf; _cfg = cfg; }

    // Which permission guards sharing each document type (same module Read the PDF endpoints require).
    private static readonly Dictionary<string, string> PermFor = new()
    { ["Quotation"] = "Quotations.Read", ["PurchaseOrder"] = "Procurement.Read", ["Invoice"] = "Billing.Read" };

    private static string Sha256Hex(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    private string ClientIp() => HttpContext.Connection.RemoteIpAddress?.ToString() ?? "";

    private async Task<decimal> SettingAsync(string key, decimal fallback, CancellationToken ct)
    {
        var raw = await _db.Set<AppSetting>().AsNoTracking().Where(s => s.Key == key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        return decimal.TryParse(raw, out var v) ? v : fallback;
    }
    private async Task<bool> EnabledAsync(CancellationToken ct)
    {
        var raw = await _db.Set<AppSetting>().AsNoTracking().Where(s => s.Key == "ExternalShare.Enabled").Select(s => s.Value).FirstOrDefaultAsync(ct);
        return raw is null || raw.Trim().ToLowerInvariant() is not ("false" or "0" or "no");
    }

    private void Audit(string action, ShareLink l, object? extra = null) => _db.Set<AuditLog>().Add(new AuditLog
    {
        UserId = _current.UserId, Module = "ShareLinks", Action = action,
        EntityType = l.EntityType, EntityId = l.EntityId.ToString(), WhenUtc = DateTime.UtcNow,
        IpAddress = ClientIp(), UserAgent = Request.Headers.UserAgent.ToString(),
        AfterJson = System.Text.Json.JsonSerializer.Serialize(new { shareLinkId = l.Id, docNo = l.DocNo, expiresAtUtc = l.ExpiresAtUtc, extra }),
    });

    public record CreateInput(string EntityType, long EntityId, int? Days, string? Password);

    /// <summary>Create a secure external link for an APPROVED quotation / PO / client invoice.</summary>
    [HttpPost("api/v1/share"), Authorize]
    public async Task<IActionResult> Create([FromBody] CreateInput input, CancellationToken ct)
    {
        if (!await EnabledAsync(ct)) return BadRequest(new ProblemDetails { Title = "External sharing is disabled by the administrator" });
        if (!SharedPdfRenderer.AllowedTypes.Contains(input.EntityType)) return BadRequest(new ProblemDetails { Title = "This document type cannot be shared externally" });
        if (!_current.IsSuperAdmin && !_current.HasPermission(PermFor[input.EntityType]))
            return StatusCode(403, new ProblemDetails { Title = "You don't have permission to share this document type", Status = 403 });

        var (docNo, status) = await _pdf.DescribeAsync(input.EntityType, input.EntityId, ct);
        if (docNo is null && status is null) return NotFound();
        if (status != DocumentStatus.Approved)
            return BadRequest(new ProblemDetails { Title = "Only an APPROVED document can be shared externally" });

        // Project-scoped types: the caller must be able to see the document's project (quotations are pre-project).
        if (input.EntityType is "PurchaseOrder" or "Invoice" && !_scope.IsAdmin)
        {
            var pid = input.EntityType == "PurchaseOrder"
                ? await _db.Set<PurchaseOrder>().AsNoTracking().Where(x => x.Id == input.EntityId).Select(x => (long?)x.ProjectId).FirstOrDefaultAsync(ct)
                : await _db.Set<Invoice>().AsNoTracking().Where(x => x.Id == input.EntityId).Select(x => (long?)x.ProjectId).FirstOrDefaultAsync(ct);
            if (pid is { } p && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(p)) return NotFound();
        }

        var maxDays = (int)await SettingAsync("ExternalShare.MaxDays", 30, ct);
        var defDays = (int)await SettingAsync("ExternalShare.DefaultDays", 7, ct);
        var days = Math.Clamp(input.Days is > 0 ? input.Days.Value : defDays, 1, Math.Max(1, maxDays));

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));   // 256-bit, shown once
        var link = new ShareLink
        {
            TokenHash = Sha256Hex(token),
            EntityType = input.EntityType, EntityId = input.EntityId, DocNo = docNo,
            ExpiresAtUtc = DateTime.UtcNow.AddDays(days),
        };
        if (!string.IsNullOrWhiteSpace(input.Password))
        {
            if (input.Password!.Length < 4) return BadRequest(new ProblemDetails { Title = "The link password must be at least 4 characters" });
            link.PasswordHash = Sha256Hex(input.Password + ":" + link.TokenHash);
        }
        _db.Set<ShareLink>().Add(link);
        await _db.SaveChangesAsync(ct);
        Audit("Generate", link, new { days, passwordProtected = link.PasswordHash != null });
        await _db.SaveChangesAsync(ct);

        var baseUrl = _cfg["App:PublicBaseUrl"] ?? $"{Request.Scheme}://{Request.Host}/";
        return Ok(new
        {
            id = link.Id, docNo, expiresAtUtc = link.ExpiresAtUtc, passwordProtected = link.PasswordHash != null,
            url = baseUrl.TrimEnd('/') + "/share/" + token,
        });
    }

    /// <summary>Active links for one record (management list in the share dialog). Creator sees own; admin sees all.</summary>
    [HttpGet("api/v1/share"), Authorize]
    public async Task<IActionResult> List([FromQuery] string entityType, [FromQuery] long entityId, CancellationToken ct)
    {
        if (!SharedPdfRenderer.AllowedTypes.Contains(entityType)) return BadRequest(new ProblemDetails { Title = "Unknown document type" });
        var q = _db.Set<ShareLink>().AsNoTracking().Where(l => l.EntityType == entityType && l.EntityId == entityId && l.RevokedAtUtc == null);
        if (!_current.IsSuperAdmin) q = q.Where(l => l.CreatedById == _current.UserId);
        var rows = await q.OrderByDescending(l => l.Id).Take(20)
            .Select(l => new { l.Id, l.DocNo, l.ExpiresAtUtc, passwordProtected = l.PasswordHash != null, l.AccessCount, l.LastAccessAtUtc, l.CreatedAtUtc })
            .ToListAsync(ct);
        return Ok(new { data = rows.Select(r => new { r.Id, r.DocNo, r.ExpiresAtUtc, r.passwordProtected, r.AccessCount, r.LastAccessAtUtc, r.CreatedAtUtc, expired = r.ExpiresAtUtc < DateTime.UtcNow }) });
    }

    /// <summary>Revoke a link — it stops working immediately.</summary>
    [HttpDelete("api/v1/share/{id:long}"), Authorize]
    public async Task<IActionResult> Revoke(long id, CancellationToken ct)
    {
        var l = await _db.Set<ShareLink>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (l is null || l.RevokedAtUtc != null) return NotFound();
        if (!_current.IsSuperAdmin && l.CreatedById != _current.UserId)
            return StatusCode(403, new ProblemDetails { Title = "Only the person who created a link (or an administrator) can revoke it", Status = 403 });
        l.RevokedAtUtc = DateTime.UtcNow;
        Audit("Revoke", l);
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true });
    }

    // ── The anonymous viewer surface (outside /api — this is the URL clients/vendors receive) ──

    private async Task<ShareLink?> ValidAsync(string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length is < 32 or > 128) return null;
        var hash = Sha256Hex(token);
        var l = await _db.Set<ShareLink>().FirstOrDefaultAsync(x => x.TokenHash == hash, ct);
        return l is null || l.RevokedAtUtc != null || l.ExpiresAtUtc < DateTime.UtcNow || l.WrongPasswordCount >= 10 ? null : l;
    }

    private ContentResult Page(string title, string inner, int statusCode = 200) => new()
    {
        ContentType = "text/html; charset=utf-8",
        StatusCode = statusCode,
        Content = $@"<!doctype html><html><head><meta charset=""utf-8""><meta name=""viewport"" content=""width=device-width,initial-scale=1""><meta name=""robots"" content=""noindex,nofollow""><title>{title} · G&amp;R Enterprise</title>
<style>body{{font-family:Segoe UI,Arial,sans-serif;background:#f4f6fa;margin:0;display:flex;min-height:100vh;align-items:center;justify-content:center}}.card{{background:#fff;border-radius:12px;box-shadow:0 6px 24px rgba(10,37,64,.08);padding:34px 38px;max-width:420px;width:92%}}h2{{color:#0A2540;margin:0 0 8px}}p{{color:#5b6b7b;margin:0 0 16px}}input{{width:100%;padding:10px 12px;border:1px solid #d7dee8;border-radius:8px;box-sizing:border-box;margin-bottom:12px}}button{{background:#2E7BF6;color:#fff;border:0;border-radius:8px;padding:10px 18px;font-weight:600;cursor:pointer;width:100%}}.err{{color:#b02a37;margin:0 0 12px}}</style></head>
<body><div class=""card"">{inner}</div></body></html>",
    };

    /// <summary>Open a shared document. Password-protected links show a small password page first.</summary>
    [HttpGet("/share/{token}"), AllowAnonymous]
    public async Task<IActionResult> Open(string token, CancellationToken ct)
    {
        var l = await ValidAsync(token, ct);
        if (l is null) return Page("Link unavailable", "<h2>This link is no longer available</h2><p>It may have expired or been revoked. Please ask the sender for a new link.</p>", 404);
        if (l.PasswordHash != null)
            return Page("Protected document", $"<h2>Protected document</h2><p>Enter the password the sender gave you to open <strong>{System.Net.WebUtility.HtmlEncode(l.DocNo ?? "the document")}</strong>.</p><form method=\"post\"><input type=\"password\" name=\"password\" placeholder=\"Password\" autofocus /><button type=\"submit\">Open document</button></form>");
        return await ServeAsync(l, token, ct);
    }

    /// <summary>Password submission for a protected link.</summary>
    [HttpPost("/share/{token}"), AllowAnonymous]
    public async Task<IActionResult> OpenWithPassword(string token, [FromForm] string? password, CancellationToken ct)
    {
        var l = await ValidAsync(token, ct);
        if (l is null) return Page("Link unavailable", "<h2>This link is no longer available</h2><p>It may have expired or been revoked. Please ask the sender for a new link.</p>", 404);
        if (l.PasswordHash is null) return await ServeAsync(l, token, ct);
        var ok = CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(Sha256Hex((password ?? "") + ":" + l.TokenHash)), Encoding.UTF8.GetBytes(l.PasswordHash));
        if (!ok)
        {
            l.WrongPasswordCount++;
            Audit("OpenDenied", l, new { reason = "wrong password", wrongCount = l.WrongPasswordCount });
            await _db.SaveChangesAsync(ct);
            var msg = l.WrongPasswordCount >= 10 ? "<p class=\"err\">Too many wrong attempts — this link is now locked. Ask the sender for a new one.</p>"
                : "<p class=\"err\">Wrong password — try again.</p>";
            return Page("Protected document", $"<h2>Protected document</h2>{msg}" + (l.WrongPasswordCount >= 10 ? "" :
                "<form method=\"post\"><input type=\"password\" name=\"password\" placeholder=\"Password\" autofocus /><button type=\"submit\">Open document</button></form>"), 401);
        }
        return await ServeAsync(l, token, ct);
    }

    private async Task<IActionResult> ServeAsync(ShareLink l, string token, CancellationToken ct)
    {
        var rendered = await _pdf.RenderClientCopyAsync(l.EntityType, l.EntityId, Request, ct);
        if (rendered is null) return Page("Link unavailable", "<h2>This document is no longer available</h2><p>Please contact the sender.</p>", 404);
        l.AccessCount++; l.LastAccessAtUtc = DateTime.UtcNow; l.LastAccessIp = ClientIp();
        Audit("Open", l, new { accessCount = l.AccessCount });
        await _db.SaveChangesAsync(ct);
        Response.Headers.ContentDisposition = $"inline; filename=\"{rendered.Value.FileName}\"";
        return File(rendered.Value.Bytes, "application/pdf");
    }
}
