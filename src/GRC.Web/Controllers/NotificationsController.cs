using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using GRC.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ───────────────────────── Notifications (per-user inbox) ─────────────────────────
// Every authenticated user sees only their OWN notifications (no permission gate — it's personal).
// Created by the system on key events (e.g. an approval is routed to you, or your document is decided).
[ApiController]
[Route("api/v1/notifications")]
[Authorize]
public class NotificationsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _current;
    public NotificationsController(IAppDbContext db, ICurrentUser current) { _db = db; _current = current; }

    public record NotifDto(long Id, string Title, string Body, string? Link, string Type, bool IsRead,
        DateTime CreatedAtUtc, string When, string Category, string Priority);

    // Derive the management category from the deep-link slug (shared with the push dispatcher's mute check).
    private static string CategoryOf(string? link, string type) => NotificationCategories.Of(link, type);

    private static string PriorityOf(string title, string type)
    {
        var t = title.ToLowerInvariant();
        if (t.Contains("rejected") || t.Contains("overdue") || t.Contains("escalat") || t.Contains("locked") || t.Contains("exceed")) return "High";
        if (type is "Approval" or "Alert" || t.Contains("needs your") || t.Contains("returned")) return "Medium";
        return "Low";
    }

    private NotifDto Map(Notification n) => new(n.Id, n.Title, n.Body, n.Link, n.Type.ToString(), n.IsRead, n.CreatedAtUtc,
        AppTime.FmtLong(n.CreatedAtUtc), CategoryOf(n.Link, n.Type.ToString()), PriorityOf(n.Title, n.Type.ToString()));

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] bool unreadOnly = false, [FromQuery] bool archived = false,
        [FromQuery] string? category = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 30, CancellationToken ct = default)
    {
        var uid = _current.UserId ?? 0;
        var query = _db.Set<Notification>().AsNoTracking().Where(n => n.UserId == uid && n.IsArchived == archived);
        if (unreadOnly) query = query.Where(n => !n.IsRead);
        // Category is derived per-row from the link — when it's set, filter the WHOLE (per-user, bounded) set BEFORE
        // paging so the pager and total are correct (QA P-5); otherwise page in the query for efficiency.
        if (!string.IsNullOrWhiteSpace(category))
        {
            var all = (await query.OrderByDescending(n => n.Id).ToListAsync(ct))
                .Select(Map).Where(d => string.Equals(d.Category, category, StringComparison.OrdinalIgnoreCase)).ToList();
            return Ok(new { data = all.Skip((page - 1) * pageSize).Take(pageSize).ToList(), page, pageSize, total = all.Count });
        }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(n => n.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map).ToList(), page, pageSize, total });
    }

    [HttpGet("count")]
    public async Task<IActionResult> Count(CancellationToken ct)
    {
        var uid = _current.UserId ?? 0;
        return Ok(new { unread = await _db.Set<Notification>().CountAsync(n => n.UserId == uid && !n.IsRead && !n.IsArchived, ct) });
    }

    [HttpPost("{id:long}/archive")]
    public async Task<IActionResult> Archive(long id, CancellationToken ct)
    {
        var uid = _current.UserId ?? 0;
        var n = await _db.Set<Notification>().FirstOrDefaultAsync(x => x.Id == id && x.UserId == uid, ct);
        if (n is null) return NotFound();
        n.IsArchived = true; n.IsRead = true; await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("{id:long}/read")]
    public async Task<IActionResult> MarkRead(long id, CancellationToken ct)
    {
        var uid = _current.UserId ?? 0;
        var n = await _db.Set<Notification>().FirstOrDefaultAsync(x => x.Id == id && x.UserId == uid, ct);
        if (n is null) return NotFound();
        n.IsRead = true; await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("read-all")]
    public async Task<IActionResult> MarkAllRead(CancellationToken ct)
    {
        var uid = _current.UserId ?? 0;
        var rows = await _db.Set<Notification>().Where(n => n.UserId == uid && !n.IsRead).ToListAsync(ct);
        foreach (var n in rows) n.IsRead = true;
        await _db.SaveChangesAsync(ct);
        return Ok(new { marked = rows.Count });
    }

    // ── Push delivery preferences (per user; governs PUSH only, never the in-app bell) ──

    public record PrefsDto(bool PushEnabled, string[] MutedCategories, bool QuietHoursEnabled,
        int QuietStartMinutes, int QuietEndMinutes, string[] AllCategories);
    public record PrefsInput(bool PushEnabled, string[]? MutedCategories, bool QuietHoursEnabled,
        int QuietStartMinutes, int QuietEndMinutes);

    [HttpGet("preferences")]
    public async Task<IActionResult> GetPreferences(CancellationToken ct)
    {
        var uid = _current.UserId ?? 0;
        var p = await _db.Set<NotificationPreference>().AsNoTracking().FirstOrDefaultAsync(x => x.UserId == uid, ct);
        // Absent = the permissive defaults (push on, nothing muted, no quiet hours).
        return Ok(new PrefsDto(
            p?.PushEnabled ?? true,
            (p?.MutedCategories ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            p?.QuietHoursEnabled ?? false,
            p?.QuietStartMinutes ?? 1320,
            p?.QuietEndMinutes ?? 420,
            NotificationCategories.All));
    }

    [HttpPut("preferences")]
    public async Task<IActionResult> SavePreferences([FromBody] PrefsInput input, CancellationToken ct)
    {
        var uid = _current.UserId ?? 0;
        if (uid == 0) return Unauthorized();
        static int Clamp(int m) => m < 0 ? 0 : (m > 1439 ? 1439 : m);   // minutes-of-day
        // Keep only real category names (ignore anything a client makes up).
        var muted = (input.MutedCategories ?? Array.Empty<string>())
            .Where(c => NotificationCategories.All.Contains(c, StringComparer.OrdinalIgnoreCase)).Distinct();

        var p = await _db.Set<NotificationPreference>().FirstOrDefaultAsync(x => x.UserId == uid, ct);
        if (p is null)
        {
            p = new NotificationPreference { UserId = uid, CreatedAtUtc = DateTime.UtcNow };
            _db.Set<NotificationPreference>().Add(p);
        }
        p.PushEnabled = input.PushEnabled;
        p.MutedCategories = string.Join(',', muted);
        p.QuietHoursEnabled = input.QuietHoursEnabled;
        p.QuietStartMinutes = Clamp(input.QuietStartMinutes);
        p.QuietEndMinutes = Clamp(input.QuietEndMinutes);
        p.UpdatedAtUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    // ── Web Push (Firebase Cloud Messaging) ──

    /// <summary>Firebase web config for the SPA to initialize push. Returned only when push is ENABLED by an
    /// admin AND the server is configured; otherwise {enabled:false} so the client shows nothing.
    /// Anonymous: the SERVICE WORKER fetches this too and can't attach a bearer token — every value here is
    /// public by design (the same config ships inside any Firebase web app's JS).</summary>
    [HttpGet("push-config"), AllowAnonymous]
    public async Task<IActionResult> PushConfig([FromServices] IConfiguration cfg, [FromServices] IPushSender push, CancellationToken ct)
    {
        var enabled = await _db.Set<CompanyProfile>().AsNoTracking().OrderBy(x => x.Id).Select(x => x.PushEnabled).FirstOrDefaultAsync(ct);
        if (!enabled || !push.Configured) return Ok(new { enabled = false });
        var w = cfg.GetSection("Firebase:Web");
        return Ok(new
        {
            enabled = true,
            vapidKey = w["vapidKey"],
            config = new
            {
                apiKey = w["apiKey"], authDomain = w["authDomain"], projectId = w["projectId"],
                storageBucket = w["storageBucket"], messagingSenderId = w["messagingSenderId"], appId = w["appId"],
            },
        });
    }

    public record DeviceTokenInput(string Token, string? UserAgent);

    /// <summary>Register (or refresh) this browser's FCM token for the signed-in user. Idempotent by token.</summary>
    [HttpPost("device-token")]
    public async Task<IActionResult> RegisterToken([FromBody] DeviceTokenInput input, CancellationToken ct)
    {
        var uid = _current.UserId ?? 0;
        if (uid == 0 || string.IsNullOrWhiteSpace(input.Token)) return BadRequest();
        var tok = input.Token.Trim();
        var existing = await _db.Set<DeviceToken>().FirstOrDefaultAsync(t => t.Token == tok, ct);
        if (existing is null)
            _db.Set<DeviceToken>().Add(new DeviceToken { UserId = uid, Token = tok, DeviceName = DeviceNameOf(input.UserAgent), CreatedAtUtc = DateTime.UtcNow, LastSeenUtc = DateTime.UtcNow });
        else { existing.UserId = uid; existing.LastSeenUtc = DateTime.UtcNow; }   // same browser, possibly a different user now
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Remove this browser's token (called on logout or when the user turns notifications off).</summary>
    [HttpDelete("device-token")]
    public async Task<IActionResult> UnregisterToken([FromQuery] string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) return NoContent();
        var t = await _db.Set<DeviceToken>().FirstOrDefaultAsync(x => x.Token == token, ct);
        if (t is not null) { _db.Set<DeviceToken>().Remove(t); await _db.SaveChangesAsync(ct); }
        return NoContent();
    }

    private static string DeviceNameOf(string? ua)
    {
        if (string.IsNullOrWhiteSpace(ua)) return "Browser";
        var b = ua.Contains("Edg") ? "Edge" : ua.Contains("Chrome") ? "Chrome" : ua.Contains("Firefox") ? "Firefox" : ua.Contains("Safari") ? "Safari" : "Browser";
        var os = ua.Contains("Windows") ? "Windows" : ua.Contains("Android") ? "Android" : ua.Contains("iPhone") || ua.Contains("iPad") ? "iOS" : ua.Contains("Mac") ? "macOS" : ua.Contains("Linux") ? "Linux" : "";
        return os.Length > 0 ? $"{b} on {os}" : b;
    }
}
