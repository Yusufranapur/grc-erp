using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers.Mobile;

/// <summary>
/// The mobile home-screen aggregate (Mobile App M1): everything the dashboard cards need in ONE round-trip
/// (mobile networks make chatty APIs slow). Strictly PERSONAL scope — my pending approvals, my in-flight
/// requests, my projects (IProjectScope), my custody balances, my expenses this month, my unread bell.
/// Composes the SAME services/queries the v1 endpoints use; each card deep-links to the full v1-backed
/// screen. Portfolio/executive KPIs are NOT duplicated here — users with Reports.Read get them from the
/// existing /api/v1/analytics endpoints.
/// </summary>
[ApiController]
[Authorize]
[Route("api/mobile/v1/dashboard")]
public class MobileDashboardController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _current;
    private readonly IApprovalEngine _engine;
    private readonly IProjectScope _scope;

    public MobileDashboardController(IAppDbContext db, ICurrentUser current, IApprovalEngine engine, IProjectScope scope)
    { _db = db; _current = current; _engine = engine; _scope = scope; }

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        if (_current.UserId is not { } uid) return Unauthorized();
        var now = DateTime.UtcNow;
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);

        // ── Approvals: actionable by me now (engine truth: role/user/delegation, SoD-excluded) ──
        var pending = await _engine.PendingForAsync(uid, ct);
        var approvals = new
        {
            pendingCount = pending.Count,
            top = pending.OrderBy(r => r.Id).Take(5)
                .Select(r => new { r.Id, r.EntityType, r.EntityId, r.Amount, SubmittedAtUtc = r.CreatedAtUtc, r.CurrentStep }),
        };

        // ── My submitted requests still in flight ──
        var myOpenRequests = await _db.Set<ApprovalRequest>().AsNoTracking()
            .CountAsync(r => r.SubmittedById == uid && r.Status == ApprovalRequestStatus.Pending, ct);

        // ── Bell ──
        var unreadNotifications = await _db.Set<Notification>().AsNoTracking()
            .CountAsync(n => n.UserId == uid && !n.IsRead && !n.IsArchived, ct);

        // ── My projects (membership scope — admins see all, same as everywhere else) ──
        var projectsQ = _db.Set<Project>().AsNoTracking();
        if (!_scope.IsAdmin)
        {
            var visible = await _scope.VisibleProjectIdsAsync(ct);
            projectsQ = projectsQ.Where(p => visible.Contains(p.Id));
        }
        var projects = new
        {
            total = await projectsQ.CountAsync(ct),
            active = await projectsQ.CountAsync(p => p.Status == ProjectStatus.InProgress, ct),
            top = await projectsQ
                .OrderByDescending(p => p.UpdatedAtUtc ?? p.CreatedAtUtc)
                .Take(5)
                .Select(p => new { p.Id, p.ProjectNo, p.Name, p.Status, p.PhysicalProgressPct })
                .ToListAsync(ct),
        };

        // ── My custody (money in my hands) ──
        var myCustody = await _db.Set<CustodyAssignment>().AsNoTracking()
            .Where(c => c.AssigneeId == uid &&
                        (c.Status == CustodyAssignmentStatus.Active || c.Status == CustodyAssignmentStatus.Exhausted))
            .GroupBy(_ => 1)
            .Select(g => new { count = g.Count(), available = g.Sum(c => c.AvailableAmount), assigned = g.Sum(c => c.AssignedAmount), spent = g.Sum(c => c.SpentAmount) })
            .FirstOrDefaultAsync(ct);

        // ── My expenses this month (created by me) ──
        var myExpensesQ = _db.Set<Expense>().AsNoTracking()
            .Where(e => e.CreatedById == uid && e.ExpenseDate >= monthStart);
        var expenses = new
        {
            monthCount = await myExpensesQ.CountAsync(ct),
            monthTotal = await myExpensesQ.SumAsync(e => (decimal?)e.Amount, ct) ?? 0m,
            awaitingApproval = await _db.Set<Expense>().AsNoTracking()
                .CountAsync(e => e.CreatedById == uid &&
                    (e.Status == DocumentStatus.Submitted || e.Status == DocumentStatus.UnderReview), ct),
        };

        return Ok(new
        {
            approvals,
            myOpenRequests,
            unreadNotifications,
            projects,
            custody = myCustody ?? new { count = 0, available = 0m, assigned = 0m, spent = 0m },
            expenses,
            serverTimeUtc = now,
        });
    }
}
