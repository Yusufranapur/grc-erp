using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GRC.Web.Services;

/// <summary>
/// Custody nudges (bell + email via the notification pipeline):
///  1. PENDING-APPROVAL reminder — a custody expense has waited ≥ 3 days for a decision → remind the ONE
///     person the step is assigned to (matches the approval-email policy). Role-routed steps with no named
///     approver are skipped (the Approval Center + escalator cover those).
///  2. IDLE-CUSTODY reminder — an Active custody still holds unaccounted cash and hasn't moved in ≥ 14 days
///     → remind the holder that every fils must be spent, returned or settled.
/// Deduped by (user, link, title) inside the repeat window, so nobody is nagged twice for the same thing.
/// </summary>
public interface ICustodyReminder
{
    Task<int> RunOnceAsync(CancellationToken ct = default);
}

public sealed class CustodyReminder : ICustodyReminder
{
    private static readonly TimeSpan PendingAge = TimeSpan.FromDays(3);   // expense waiting this long → nudge approver
    private static readonly TimeSpan PendingRepeat = TimeSpan.FromDays(3);
    private static readonly TimeSpan IdleAge = TimeSpan.FromDays(14);     // no custody movement this long → nudge holder
    private static readonly TimeSpan IdleRepeat = TimeSpan.FromDays(7);

    private const string PendingTitle = "Custody approval reminder";
    private const string IdleTitle = "Custody reminder";

    private readonly IAppDbContext _db;
    public CustodyReminder(IAppDbContext db) { _db = db; }

    public async Task<int> RunOnceAsync(CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var raised = 0;

        // ── 1. Custody expenses stuck in approval ──
        var stuck = await _db.Set<ApprovalRequest>().AsNoTracking()
            .Where(r => r.EntityType == DocTypes.CustodyExpense && r.Status == ApprovalRequestStatus.Pending
                     && r.CreatedAtUtc <= now - PendingAge)
            .Select(r => new
            {
                r.Id, r.EntityId, r.CreatedAtUtc,
                Approver = r.Steps.Where(s => s.Status == ApprovalStepStatus.Pending).OrderBy(s => s.StepNo)
                    .Select(s => s.EscalatedToId ?? s.ApproverUserId).FirstOrDefault(),
            })
            .Where(x => x.Approver != null)
            .ToListAsync(ct);
        if (stuck.Count > 0)
        {
            var expIds = stuck.Select(s => s.EntityId).ToList();
            var exps = (await _db.Set<CustodyExpense>().AsNoTracking().Where(e => expIds.Contains(e.Id))
                .Select(e => new { e.Id, e.ExpenseNo, e.Amount }).ToListAsync(ct)).ToDictionary(e => e.Id);
            foreach (var s in stuck)
            {
                var link = DeepLinks.ForApproval(s.Id);
                if (await _db.Set<Notification>().AnyAsync(n => n.UserId == s.Approver && n.Link == link
                        && n.Title == PendingTitle && n.CreatedAtUtc > now - PendingRepeat, ct)) continue;
                var e = exps.TryGetValue(s.EntityId, out var ev) ? ev : null;
                var days = (int)(now - s.CreatedAtUtc).TotalDays;
                _db.Set<Notification>().Add(new Notification
                {
                    UserId = s.Approver!.Value, Title = PendingTitle,
                    Body = $"Custody expense {(e is null ? $"#{s.EntityId}" : $"{e.ExpenseNo} ({e.Amount:0.###} KD)")} has been waiting for your decision for {days} days — the holder cannot settle until it is decided.",
                    Link = link, Type = NotificationType.Reminder, EmailEligible = true, CreatedAtUtc = now,
                });
                raised++;
            }
        }

        // ── 2. Idle custody with unaccounted cash ──
        var idleCutoff = now - IdleAge;
        var idle = await _db.Set<CustodyAssignment>().AsNoTracking()
            .Where(a => a.Status == CustodyAssignmentStatus.Active
                     && a.AssignedAmount - a.SubAssignedAmount - a.SpentAmount - a.ReturnedAmount > 0
                     && !_db.Set<CustodyEntry>().Any(e => e.CustodyAssignmentId == a.Id && e.WhenUtc > idleCutoff)
                     // holders with a pending expense/return are already acting — don't nag them
                     && !_db.Set<CustodyExpense>().Any(e => e.CustodyAssignmentId == a.Id && (e.Status == DocumentStatus.Submitted || e.Status == DocumentStatus.UnderReview))
                     && !_db.Set<CustodyReturn>().Any(r => r.CustodyAssignmentId == a.Id && r.Status == DocumentStatus.Submitted))
            .Select(a => new { a.Id, a.AssignmentNo, a.AssigneeId, Available = a.AvailableAmount })
            .ToListAsync(ct);
        foreach (var a in idle)
        {
            var link = $"#custody/{a.Id}";
            if (await _db.Set<Notification>().AnyAsync(n => n.UserId == a.AssigneeId && n.Link == link
                    && n.Title == IdleTitle && n.CreatedAtUtc > now - IdleRepeat, ct)) continue;
            _db.Set<Notification>().Add(new Notification
            {
                UserId = a.AssigneeId, Title = IdleTitle,
                Body = $"{a.AssignmentNo}: you still hold {a.Available:0.###} KD with no movement for two weeks — record the spending, return the cash, or ask to settle.",
                Link = link, Type = NotificationType.Reminder, EmailEligible = true, CreatedAtUtc = now,
            });
            raised++;
        }

        if (raised > 0) await _db.SaveChangesAsync(ct);
        return raised;
    }
}

/// <summary>Background timer for the custody reminder pass (every 6 hours — reminders, not alarms).</summary>
public sealed class CustodyReminderHostedService : BackgroundService
{
    private readonly IServiceProvider _sp;
    private readonly ILogger<CustodyReminderHostedService> _log;
    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);
    public CustodyReminderHostedService(IServiceProvider sp, ILogger<CustodyReminderHostedService> log) { _sp = sp; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(70), stoppingToken); } catch { return; } // let startup + migrations finish
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _sp.CreateScope();
                var svc = scope.ServiceProvider.GetRequiredService<ICustodyReminder>();
                var n = await svc.RunOnceAsync(stoppingToken);
                if (n > 0) _log.LogInformation("Custody reminders: raised {Count} notification(s).", n);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogError(ex, "Custody reminder pass failed."); }
            try { await Task.Delay(Interval, stoppingToken); } catch { break; }
        }
    }
}
