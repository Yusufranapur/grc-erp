using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GRC.Web.Services;

/// <summary>Escalates approval steps that are past their due time and not yet escalated.</summary>
public interface IApprovalEscalator
{
    Task<int> RunOnceAsync(CancellationToken ct = default);
}

public sealed class ApprovalEscalator : IApprovalEscalator
{
    private readonly IAppDbContext _db;
    private readonly IEmailSender _email;
    public ApprovalEscalator(IAppDbContext db, IEmailSender email) { _db = db; _email = email; }

    public async Task<int> RunOnceAsync(CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var pending = await _db.Set<ApprovalRequest>().Include(r => r.Steps)
            .Where(r => r.Status == ApprovalRequestStatus.Pending)
            .ToListAsync(ct);
        if (pending.Count == 0) return 0;

        // Escalation target = an active Super Admin other than the submitter (they can act on any step).
        var superAdmins = await _db.Set<User>().AsNoTracking()
            .Where(u => u.IsSuperAdmin && u.Status == UserStatus.Active)
            .Select(u => new { u.Id, u.Email }).ToListAsync(ct);

        var escalated = 0;
        foreach (var req in pending)
        {
            var step = req.Steps.FirstOrDefault(s => s.StepNo == req.CurrentStep);
            if (step is null || step.Status != ApprovalStepStatus.Pending) continue;
            if (step.DueAtUtc is not { } due || due > now || step.EscalatedToId != null) continue; // not overdue, or already escalated

            var sa = superAdmins.FirstOrDefault(u => u.Id != req.SubmittedById);
            if (sa is null || sa.Id == 0) continue; // no eligible escalation target
            var target = sa.Id;

            step.EscalatedToId = target;
            step.DueAtUtc = now.AddHours(48); // give the escalation target a fresh window so it doesn't re-fire
            _db.Set<Notification>().Add(new Notification
            {
                UserId = target, Title = "Overdue approval escalated to you",
                Body = $"A {req.EntityType} approval has waited past its deadline and was escalated to you.",
                Link = DeepLinks.ForApproval(req.Id), Type = NotificationType.Approval, CreatedAtUtc = now,
            });
            _db.Set<AuditLog>().Add(new AuditLog
            {
                UserId = target, Module = "Approvals", Action = "Escalate",
                EntityType = req.EntityType, EntityId = req.EntityId.ToString(), WhenUtc = now,
                AfterJson = System.Text.Json.JsonSerializer.Serialize(new { requestId = req.Id, step = step.StepNo, escalatedTo = target }),
            });
            escalated++;
        }
        if (escalated > 0) await _db.SaveChangesAsync(ct);

        // Email is delivered by NotificationEmailer from the Notification row above (single, branded, HTML template) —
        // no separate send here, so the escalation target is never double-emailed.
        return escalated;
    }
}

/// <summary>Background timer that runs the escalation pass every few minutes.</summary>
public sealed class ApprovalEscalationHostedService : BackgroundService
{
    private readonly IServiceProvider _sp;
    private readonly ILogger<ApprovalEscalationHostedService> _log;
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    public ApprovalEscalationHostedService(IServiceProvider sp, ILogger<ApprovalEscalationHostedService> log) { _sp = sp; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken); } catch { return; } // let startup + migrations finish
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _sp.CreateScope();
                var esc = scope.ServiceProvider.GetRequiredService<IApprovalEscalator>();
                var n = await esc.RunOnceAsync(stoppingToken);
                if (n > 0) _log.LogInformation("Approval escalation: escalated {Count} overdue approval(s).", n);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogError(ex, "Approval escalation pass failed."); }
            try { await Task.Delay(Interval, stoppingToken); } catch { break; }
        }
    }
}
