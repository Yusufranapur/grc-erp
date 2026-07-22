using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

/// <summary>
/// Approval delegations (Phase 4). Until now delegations could only be inserted directly in the database —
/// unvalidated, unscoped, invisible. This gives them a managed lifecycle:
///  · a user may delegate their OWN approvals (leave/travel cover); super admins may manage anyone's;
///  · never to yourself; only to an active user; a bounded date window;
///  · optional MODULE scope (one document type) — enforced by the engine, no longer decorative.
/// Personal feature → [Authorize] only; row-level security keeps non-admins on their own rows.
/// </summary>
[ApiController]
[Authorize]
[Route("api/v1/delegations")]
public class DelegationsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _current;
    public DelegationsController(IAppDbContext db, ICurrentUser current) { _db = db; _current = current; }

    public record DelegationInput(long? FromUserId, long ToUserId, DateTime FromDate, DateTime ToDate, string? Module);

    private object Map(Delegation d, Dictionary<long, string> names) => new
    {
        d.Id, d.FromUserId, fromUserName = names.GetValueOrDefault(d.FromUserId),
        d.ToUserId, toUserName = names.GetValueOrDefault(d.ToUserId),
        d.FromDate, d.ToDate, d.Module, d.IsActive,
        isLive = d.IsActive && d.FromDate <= DateTime.UtcNow && d.ToDate >= DateTime.UtcNow,
    };

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var q = _db.Set<Delegation>().AsNoTracking();
        if (!_current.IsSuperAdmin) q = q.Where(d => d.FromUserId == _current.UserId || d.ToUserId == _current.UserId);
        var rows = await q.OrderByDescending(d => d.Id).Take(200).ToListAsync(ct);
        var ids = rows.SelectMany(d => new[] { d.FromUserId, d.ToUserId }).Distinct().ToList();
        var names = await _db.Set<User>().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return Ok(new { data = rows.Select(d => Map(d, names)), total = rows.Count });
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] DelegationInput i, CancellationToken ct)
    {
        // Non-admins delegate THEIR OWN approvals only; admins may set FromUserId for anyone.
        var fromId = _current.IsSuperAdmin && i.FromUserId is { } f ? f : (_current.UserId ?? 0);
        if (i.ToUserId == fromId) return BadRequest(new ProblemDetails { Title = "You cannot delegate approvals to yourself" });
        var to = await _db.Set<User>().AsNoTracking().FirstOrDefaultAsync(u => u.Id == i.ToUserId && u.Status == UserStatus.Active, ct);
        if (to is null) return BadRequest(new ProblemDetails { Title = "Select an active user to delegate to" });
        if (i.FromDate == default || i.ToDate == default || i.ToDate < i.FromDate)
            return BadRequest(new ProblemDetails { Title = "Choose a valid date range (start before end)" });
        if ((i.ToDate - i.FromDate).TotalDays > 92)
            return BadRequest(new ProblemDetails { Title = "A delegation may cover at most 3 months — renew it if needed (keeps stale hand-overs from lingering)" });
        var module = string.IsNullOrWhiteSpace(i.Module) ? null : i.Module.Trim();
        if (module is not null && !DocTypes.Routable.Contains(module))
            return BadRequest(new ProblemDetails { Title = $"Unknown document type '{module}' — leave blank for all types" });

        var d = new Delegation { FromUserId = fromId, ToUserId = i.ToUserId, FromDate = i.FromDate.Date, ToDate = i.ToDate.Date.AddDays(1).AddSeconds(-1), Module = module, IsActive = true };
        _db.Set<Delegation>().Add(d);
        _db.Set<Notification>().Add(new Notification
        {
            UserId = i.ToUserId, Title = "Approvals delegated to you",
            Body = $"You now cover {(module is null ? "all approvals" : module + " approvals")} from {i.FromDate:dd-MMM} to {i.ToDate:dd-MMM}.",
            Link = "#approvals", Type = NotificationType.Approval, EmailEligible = true, CreatedAtUtc = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync(ct);
        var names = await _db.Set<User>().AsNoTracking().Where(u => u.Id == fromId || u.Id == i.ToUserId).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return Ok(Map(d, names));
    }

    /// <summary>End a delegation (owner or super admin) — takes effect immediately.</summary>
    [HttpPost("{id:long}/deactivate")]
    public async Task<IActionResult> Deactivate(long id, CancellationToken ct)
    {
        var d = await _db.Set<Delegation>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return NotFound();
        if (!_current.IsSuperAdmin && d.FromUserId != _current.UserId) return NotFound();
        d.IsActive = false;
        await _db.SaveChangesAsync(ct);
        return Ok(new { d.Id, d.IsActive });
    }
}
