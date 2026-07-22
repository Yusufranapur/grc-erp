using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Services;

/// <inheritdoc />
public sealed class ApprovalEngine : IApprovalEngine
{
    private readonly IAppDbContext _db;
    private readonly IApprovalFinalizer _finalizer;
    private readonly IClientContext _client;
    public ApprovalEngine(IAppDbContext db, IApprovalFinalizer finalizer, IClientContext client) { _db = db; _finalizer = finalizer; _client = client; }

    public async Task<ApprovalRequest?> FindOpenAsync(string entityType, long entityId, CancellationToken ct = default) =>
        await _db.Set<ApprovalRequest>().Include(r => r.Steps)
            .FirstOrDefaultAsync(r => r.EntityType == entityType && r.EntityId == entityId && r.Status == ApprovalRequestStatus.Pending, ct);

    public async Task<ApprovalRequest?> RouteAsync(string entityType, long entityId, long? projectId, decimal amount, long submitterId, CancellationToken ct = default)
    {
        // Already routed? (idempotent — re-submitting a returned doc reuses nothing; old request is closed.)
        var existing = await FindOpenAsync(entityType, entityId, ct);
        if (existing != null) return existing;

        // Match the narrowest, most-specific active rule for this doc type + amount band + project.
        var rules = await _db.Set<ApprovalMatrixRule>().AsNoTracking()
            .Where(r => r.IsActive && r.DocType == entityType && r.MinAmount <= amount && amount <= r.MaxAmount && (r.ProjectId == null || r.ProjectId == projectId))
            .ToListAsync(ct);
        var rule = rules.OrderByDescending(r => r.ProjectId.HasValue).ThenBy(r => r.MaxAmount - r.MinAmount).FirstOrDefault();
        // Fail-closed (T2-G): a ROUTABLE document whose amount matches no matrix band must still get a real
        // approval request — a single mandatory step to the submitter's manager (super-admin can always act) —
        // so the personal ApprovalLimit and SoD still apply. Never let an unbanded (often the LARGEST) amount
        // fall through to a limit-less legacy direct-approve. Non-routable types with no rule are unchanged.
        if (rule is null && !DocTypes.Routable.Contains(entityType)) return null;

        var submitter = await _db.Set<User>().AsNoTracking().FirstOrDefaultAsync(u => u.Id == submitterId, ct);
        var req = new ApprovalRequest
        {
            EntityType = entityType, EntityId = entityId, ProjectId = projectId,
            SubmittedById = submitterId, Amount = amount, CurrentStep = 1, Status = ApprovalRequestStatus.Pending,
        };
        var steps = Math.Clamp(rule?.RequiredSteps ?? 1, 1, 3);
        for (var i = 1; i <= steps; i++)
        {
            var roleId = rule is null ? (long?)null : i switch { 1 => rule.Step1RoleId, 2 => rule.Step2RoleId, 3 => rule.Step3RoleId, _ => (long?)null };
            long? approverUserId = null;
            // A step routed to a role that has NO active member would be un-actionable (stuck). Fall back to the
            // submitter's approval/reporting manager and drop the role, so the request can always be progressed.
            var roleHasMembers = roleId is { } rid && await _db.Set<UserRole>()
                .AnyAsync(ur => ur.RoleId == rid && _db.Set<User>().Any(u => u.Id == ur.UserId && u.Status == UserStatus.Active && !u.IsDeleted), ct);
            if (roleId is null || !roleHasMembers)
            {
                approverUserId = submitter?.ApprovalManagerId ?? submitter?.ReportingManagerId;
                roleId = null;
            }
            req.Steps.Add(new ApprovalStep
            {
                StepNo = i, ApproverRoleId = roleId, ApproverUserId = approverUserId,
                Status = ApprovalStepStatus.Pending,
                DueAtUtc = (i == 1 && rule?.EscalationHours is { } esc) ? DateTime.UtcNow.AddHours(esc) : null,
            });
        }
        // Supersede any lingering Returned request for this document so re-submitting doesn't pile up duplicates.
        foreach (var stale in await _db.Set<ApprovalRequest>()
                     .Where(r => r.EntityType == entityType && r.EntityId == entityId && r.Status == ApprovalRequestStatus.Returned).ToListAsync(ct))
            stale.Status = ApprovalRequestStatus.Cancelled;
        _db.Set<ApprovalRequest>().Add(req);
        // Save FIRST so the request/step ids exist — the approver notifications deep-link to "#approvals/{requestId}".
        await _db.SaveChangesAsync(ct);
        await NotifyStepApproversAsync(req.Steps.First(s => s.StepNo == 1), entityType, req.SubmittedById, ct);
        await _db.SaveChangesAsync(ct);
        return req;
    }

    public async Task<DecisionResult> DecideAsync(long requestId, long deciderId, ApprovalAction action, string? comments, long? delegateToId, CancellationToken ct = default)
    {
        var req = await _db.Set<ApprovalRequest>().Include(r => r.Steps).FirstOrDefaultAsync(r => r.Id == requestId, ct);
        if (req is null) return new DecisionResult(false, "Approval request not found", 404);
        if (req.Status != ApprovalRequestStatus.Pending) return new DecisionResult(false, $"This request is already {req.Status}", 400);

        var step = req.Steps.FirstOrDefault(s => s.StepNo == req.CurrentStep);
        if (step is null) return new DecisionResult(false, "This request has no active step", 400);

        var decider = await _db.Set<User>().FirstOrDefaultAsync(u => u.Id == deciderId, ct);
        if (decider is null) return new DecisionResult(false, "Unknown user", 401);

        // Segregation of duties — absolute, EXCEPT a Super Admin who may override (bypass) approvals,
        // consistent with Sod.BlocksSelfApproval. The decision is still recorded against the admin.
        var sodOverride = req.SubmittedById == deciderId && decider.IsSuperAdmin; // self-approval, sanctioned only for super-admin
        if (req.SubmittedById == deciderId && !decider.IsSuperAdmin)
            return new DecisionResult(false, "You cannot approve your own request (segregation of duties)", 403);
        // SoD key alignment (Phase 4): the document's CREATOR can't decide it either — the engine used to key
        // only on the submitter, so a proxy-submitted document could be approved by its own creator.
        if (!decider.IsSuperAdmin && action is ApprovalAction.Approve or ApprovalAction.Reject
            && await _finalizer.CreatedByOfAsync(req.EntityType, req.EntityId, ct) == deciderId)
            return new DecisionResult(false, "You cannot decide a document you created (segregation of duties)", 403);
        if (!await IsEligibleAsync(step, decider, req.EntityType, ct)) return new DecisionResult(false, "This approval step is not assigned to you", 403);

        // Personal approval authority (Phase 4): the matrix decides WHO is asked; the user's ApprovalLimit decides
        // how much THAT person may sign. 0 = unlimited (default). Super-admin is exempt (system-wide override).
        if (action == ApprovalAction.Approve && !decider.IsSuperAdmin && decider.ApprovalLimit > 0 && req.Amount > decider.ApprovalLimit)
            return new DecisionResult(false, $"This request ({req.Amount:0.###} KD) exceeds your personal approval limit of {decider.ApprovalLimit:0.###} KD — a higher approver must decide it (delegate it upward or ask an administrator).", 403);

        // Cross-step SoD: the same person cannot satisfy two approval levels of one request (e.g. hold both the
        // checker and approver role). A decider who approved an earlier step may not approve a later one. Super-admin
        // override still applies (it clears all remaining steps in one go anyway).
        if (action == ApprovalAction.Approve && !decider.IsSuperAdmin)
        {
            var priorStepIds = req.Steps.Where(s => s.StepNo < step.StepNo).Select(s => s.Id).ToList();
            if (priorStepIds.Count > 0 && await _db.Set<ApprovalDecision>()
                    .AnyAsync(d => priorStepIds.Contains(d.ApprovalStepId) && d.DeciderId == deciderId && d.Action == ApprovalAction.Approve, ct))
                return new DecisionResult(false, "You already approved an earlier level of this request — a different approver must complete it (segregation of duties)", 403);
        }

        _db.Set<ApprovalDecision>().Add(new ApprovalDecision
        {
            ApprovalStepId = step.Id, DeciderId = deciderId, Action = action, Comments = comments?.Trim(),
            DecidedAtUtc = DateTime.UtcNow, DelegatedToId = delegateToId,
            IsSoDOverride = sodOverride,                                  // never a silent self-approval
            SoDOverrideReason = sodOverride ? "Super-admin self-approval (segregation-of-duties bypass)" : null,
            IpAddress = _client.IpAddress, UserAgent = _client.UserAgent, // parity with the immutable audit rows
        });
        // Immutable audit of the approval action (the operational ApprovalDecision table is editable; this isn't).
        _db.Set<AuditLog>().Add(new AuditLog
        {
            UserId = deciderId, Module = "Approvals", Action = action.ToString(),
            EntityType = req.EntityType, EntityId = req.EntityId.ToString(), WhenUtc = DateTime.UtcNow,
            IpAddress = _client.IpAddress, UserAgent = _client.UserAgent,   // full identity + device on every decision
            AfterJson = System.Text.Json.JsonSerializer.Serialize(new { step = req.CurrentStep, requestId = req.Id, comments = comments?.Trim(), delegateToId, isSoDOverride = sodOverride }),
        });

        switch (action)
        {
            case ApprovalAction.Approve:
                // Approve-time financial gate (budget / payment caps). Enforced HERE — not only in the document
                // controllers — so approving from the Approval Center inbox can't bypass it. Runs only when this
                // approval will finalize the document (super-admin override, or the last step). On block, nothing
                // is persisted (the decision/audit rows added above are never saved). Super-admin may override.
                if (decider.IsSuperAdmin || req.CurrentStep >= req.Steps.Count)
                {
                    var gateErr = await _finalizer.PreApproveErrorAsync(req.EntityType, req.EntityId, decider.IsSuperAdmin, ct);
                    if (gateErr is not null) return new DecisionResult(false, gateErr, 409);
                }
                step.Status = ApprovalStepStatus.Approved;
                // Super Admin override: a single admin approval clears all remaining steps (bypass).
                if (!decider.IsSuperAdmin && req.CurrentStep < req.Steps.Count)
                {
                    req.CurrentStep++;
                    var nextStep = req.Steps.First(s => s.StepNo == req.CurrentStep);
                    // Arm escalation on the newly-active step too (previously only step 1 had a due date, so a
                    // stalled 2nd/3rd approver never escalated).
                    var escHours = await _db.Set<ApprovalMatrixRule>().AsNoTracking()
                        .Where(r => r.IsActive && r.DocType == req.EntityType && r.MinAmount <= req.Amount && req.Amount <= r.MaxAmount && (r.ProjectId == null || r.ProjectId == req.ProjectId))
                        .OrderByDescending(r => r.ProjectId.HasValue).ThenBy(r => r.MaxAmount - r.MinAmount)
                        .Select(r => r.EscalationHours).FirstOrDefaultAsync(ct);
                    if (escHours.HasValue) nextStep.DueAtUtc = DateTime.UtcNow.AddHours(escHours.Value);
                    await NotifyStepApproversAsync(nextStep, req.EntityType, req.SubmittedById, ct);
                    await _db.SaveChangesAsync(ct);
                    return new DecisionResult(true, null, 200, Completed: false);
                }
                foreach (var skip in req.Steps.Where(s => s.Status == ApprovalStepStatus.Pending && s.StepNo != step.StepNo))
                    skip.Status = ApprovalStepStatus.Skipped;
                req.Status = ApprovalRequestStatus.Approved;
                await _db.SaveChangesAsync(ct);
                await _finalizer.FinalizeAsync(req.EntityType, req.EntityId, ct); // sets doc → Approved; the interceptor notifies the submitter
                return new DecisionResult(true, null, 200, Completed: true);

            case ApprovalAction.Reject:
                step.Status = ApprovalStepStatus.Rejected;
                req.Status = ApprovalRequestStatus.Rejected;
                await _db.SaveChangesAsync(ct);
                await _finalizer.SetStatusAsync(req.EntityType, req.EntityId, DocumentStatus.Rejected, ct); // interceptor notifies the submitter
                return new DecisionResult(true, null, 200, Completed: true);

            case ApprovalAction.Return:
                step.Status = ApprovalStepStatus.Skipped;
                req.Status = ApprovalRequestStatus.Returned;
                await _db.SaveChangesAsync(ct);
                await _finalizer.SetStatusAsync(req.EntityType, req.EntityId, DocumentStatus.Returned, ct); // interceptor notifies the submitter
                return new DecisionResult(true, null, 200, Completed: true);

            case ApprovalAction.Delegate:
            case ApprovalAction.Forward:
            {
                if (delegateToId is null) return new DecisionResult(false, "Choose a colleague to delegate this approval to", 400);
                if (delegateToId == req.SubmittedById) return new DecisionResult(false, "You cannot delegate to the submitter", 400);
                if (delegateToId == deciderId) return new DecisionResult(false, "You already hold this approval — pick a different colleague", 400);
                // The document's creator must never end up as its approver via delegation either (Phase 4 SoD).
                if (await _finalizer.CreatedByOfAsync(req.EntityType, req.EntityId, ct) == delegateToId)
                    return new DecisionResult(false, "You cannot delegate this approval to the person who created the document (segregation of duties)", 400);
                step.ApproverUserId = delegateToId;
                step.ApproverRoleId = null; // now assigned to a specific person
                // Alert the delegate — in-app bell + email (EmailEligible) — so a handed-over approval isn't silently
                // parked in their inbox. This IS the one designated approver for the item now, so the email is warranted.
                var deciderName = (await _db.Set<User>().AsNoTracking().FirstOrDefaultAsync(u => u.Id == deciderId, ct))?.FullName ?? "A colleague";
                _db.Set<Notification>().Add(new Notification
                {
                    UserId = delegateToId.Value,
                    Title = "An approval was delegated to you",
                    Body = $"{deciderName} delegated a {req.EntityType} approval to you.",
                    Link = DeepLinks.ForApproval(req.Id),
                    Type = NotificationType.Approval,
                    EmailEligible = true,
                    CreatedAtUtc = DateTime.UtcNow,
                });
                await _db.SaveChangesAsync(ct);
                return new DecisionResult(true, null, 200, Completed: false);
            }

            default:
                return new DecisionResult(false, "Unsupported action", 400);
        }
    }

    public async Task<DecisionResult> WithdrawAsync(long requestId, long userId, CancellationToken ct = default)
    {
        var req = await _db.Set<ApprovalRequest>().Include(r => r.Steps).FirstOrDefaultAsync(r => r.Id == requestId, ct);
        if (req is null) return new DecisionResult(false, "Approval request not found", 404);
        if (req.Status != ApprovalRequestStatus.Pending) return new DecisionResult(false, $"This request is already {req.Status}", 400);
        if (req.SubmittedById != userId) return new DecisionResult(false, "Only the submitter can withdraw this request", 403);
        // Integrity: once a checker has approved ANY level, the maker can no longer pull it back — an approver must reject it.
        var stepIds = req.Steps.Select(s => s.Id).ToList();
        if (await _db.Set<ApprovalDecision>().AnyAsync(d => stepIds.Contains(d.ApprovalStepId) && d.Action == ApprovalAction.Approve, ct))
            return new DecisionResult(false, "This request has already been approved at one level and can no longer be withdrawn — ask an approver to reject it", 400);

        req.Status = ApprovalRequestStatus.Cancelled;
        foreach (var s in req.Steps.Where(s => s.Status == ApprovalStepStatus.Pending)) s.Status = ApprovalStepStatus.Skipped;
        _db.Set<AuditLog>().Add(new AuditLog
        {
            UserId = userId, Module = "Approvals", Action = "Withdraw",
            EntityType = req.EntityType, EntityId = req.EntityId.ToString(), WhenUtc = DateTime.UtcNow,
            IpAddress = _client.IpAddress, UserAgent = _client.UserAgent,
        });
        await _db.SaveChangesAsync(ct);
        await _finalizer.SetStatusAsync(req.EntityType, req.EntityId, DocumentStatus.Draft, ct);
        NotifyUser(req.SubmittedById, $"{req.EntityType} withdrawn", $"You withdrew your {req.EntityType}; it is back to draft for editing.", NotificationType.Info,
            DeepLinks.For(req.EntityType, req.EntityId));   // straight back to the draft document
        await _db.SaveChangesAsync(ct);
        return new DecisionResult(true, null, 200, Completed: true);
    }

    public async Task<IReadOnlyList<ApprovalRequest>> PendingForAsync(long userId, CancellationToken ct = default)
    {
        var user = await _db.Set<User>().AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return Array.Empty<ApprovalRequest>();

        var pending = await _db.Set<ApprovalRequest>().AsNoTracking()
            .Include(r => r.Steps).Include(r => r.SubmittedBy)
            .Where(r => r.Status == ApprovalRequestStatus.Pending && r.SubmittedById != userId)
            .OrderBy(r => r.Id).ToListAsync(ct);

        if (user.IsSuperAdmin) return pending; // admin oversight inbox sees everything pending

        var roleIds = await _db.Set<UserRole>().AsNoTracking().Where(ur => ur.UserId == userId).Select(ur => ur.RoleId).ToListAsync(ct);
        var now = DateTime.UtcNow;
        // Delegations honor their MODULE scope now (Phase 4): a delegation scoped to one doc type only passes
        // through requests of that type; Module = null remains an all-types delegation.
        var delegs = await _db.Set<Delegation>().AsNoTracking()
            .Where(d => d.ToUserId == userId && d.IsActive && d.FromDate <= now && d.ToDate >= now)
            .Select(d => new { d.FromUserId, d.Module }).ToListAsync(ct);
        var delegUserIds = delegs.Select(d => d.FromUserId).Distinct().ToList();
        var delegRoles = delegUserIds.Count == 0 ? new() :
            await _db.Set<UserRole>().AsNoTracking().Where(ur => delegUserIds.Contains(ur.UserId))
                .Select(ur => new { ur.UserId, ur.RoleId }).ToListAsync(ct);

        return pending.Where(r =>
        {
            var s = r.Steps.FirstOrDefault(x => x.StepNo == r.CurrentStep);
            if (s is null) return false;
            bool inScope(string? module) => module == null || module == r.EntityType;
            if (s.ApproverUserId == userId) return true;
            if (s.ApproverUserId is long uid && delegs.Any(d => d.FromUserId == uid && inScope(d.Module))) return true;
            if (s.ApproverRoleId is long rid)
            {
                if (roleIds.Contains(rid)) return true;
                if (delegs.Any(d => inScope(d.Module) && delegRoles.Any(x => x.UserId == d.FromUserId && x.RoleId == rid))) return true;
            }
            return false;
        }).ToList();
    }

    public async Task<int> PendingCountAsync(long userId, CancellationToken ct = default) =>
        (await PendingForAsync(userId, ct)).Count;

    public async Task<bool> CanDecideAsync(long requestId, long userId, CancellationToken ct = default)
    {
        var req = await _db.Set<ApprovalRequest>().AsNoTracking().Include(r => r.Steps)
            .FirstOrDefaultAsync(r => r.Id == requestId, ct);
        if (req is null || req.Status != ApprovalRequestStatus.Pending) return false;
        var step = req.Steps.FirstOrDefault(s => s.StepNo == req.CurrentStep);
        if (step is null) return false;
        var decider = await _db.Set<User>().AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (decider is null) return false;
        if (req.SubmittedById == userId && !decider.IsSuperAdmin) return false; // SoD
        return await IsEligibleAsync(step, decider, req.EntityType, ct);
    }

    private async Task<bool> IsEligibleAsync(ApprovalStep step, User decider, string entityType, CancellationToken ct)
    {
        if (decider.IsSuperAdmin) return true; // admin override (decision still recorded against the admin)
        if (step.ApproverUserId == decider.Id) return true;
        if (step.ApproverRoleId is long rid && await _db.Set<UserRole>().AnyAsync(ur => ur.UserId == decider.Id && ur.RoleId == rid, ct)) return true;

        var now = DateTime.UtcNow;
        // Module-scoped delegations (Phase 4): a delegation limited to one doc type grants eligibility ONLY there.
        var delegations = await _db.Set<Delegation>().AsNoTracking()
            .Where(d => d.ToUserId == decider.Id && d.IsActive && d.FromDate <= now && d.ToDate >= now
                     && (d.Module == null || d.Module == entityType)).ToListAsync(ct);
        foreach (var d in delegations)
        {
            if (step.ApproverUserId == d.FromUserId) return true;
            if (step.ApproverRoleId is long rid2 && await _db.Set<UserRole>().AnyAsync(ur => ur.UserId == d.FromUserId && ur.RoleId == rid2, ct)) return true;
        }
        return false;
    }

    // ── notifications (emitted on routing / decision; persisted with the caller's SaveChanges) ──
    private async Task NotifyStepApproversAsync(ApprovalStep step, string entityType, long submitterId, CancellationToken ct)
    {
        // Deep link straight to this request's trail in the Approval Center (falls back to the inbox for
        // legacy rows without a request id — step.ApprovalRequestId is always set for engine-routed steps).
        var link = step.ApprovalRequestId > 0 ? DeepLinks.ForApproval(step.ApprovalRequestId) : "#approvals";
        // In-app (the bell) still goes to EVERY approver of the step so anyone can pick it up.
        List<long> ids;
        if (step.ApproverUserId is long uid) ids = new() { uid };
        else if (step.ApproverRoleId is long rid) ids = await _db.Set<UserRole>().AsNoTracking()
            .Where(ur => ur.RoleId == rid && _db.Set<User>().Any(u => u.Id == ur.UserId && u.Status == UserStatus.Active && !u.IsDeleted))
            .Select(ur => ur.UserId).Distinct().ToListAsync(ct);
        else ids = new();

        // EMAIL goes to ONE person only — the submitter's Approval Manager (fallback Reporting Manager) — never the
        // whole role. Everyone else gets the in-app notice but no email (EmailEligible = false).
        var submitter = await _db.Set<User>().AsNoTracking().FirstOrDefaultAsync(u => u.Id == submitterId, ct);
        var emailTo = submitter?.ApprovalManagerId ?? submitter?.ReportingManagerId;

        foreach (var id in ids)
            _db.Set<Notification>().Add(new Notification { UserId = id, Title = "Approval needed", Body = $"A {entityType} needs your approval.", Link = link, Type = NotificationType.Approval, EmailEligible = emailTo == id, CreatedAtUtc = DateTime.UtcNow });

        // If the approval manager isn't one of the step's approvers, still send them the single email (with in-app link)
        // so the one designated person is always informed.
        if (emailTo is long mgr && !ids.Contains(mgr))
            _db.Set<Notification>().Add(new Notification { UserId = mgr, Title = "Approval needed", Body = $"A {entityType} was submitted and needs approval.", Link = link, Type = NotificationType.Approval, EmailEligible = true, CreatedAtUtc = DateTime.UtcNow });
    }
    private void NotifyUser(long userId, string title, string body, NotificationType type, string? link = null)
        => _db.Set<Notification>().Add(new Notification { UserId = userId, Title = title, Body = body, Link = link ?? "#approvals", Type = type, CreatedAtUtc = DateTime.UtcNow });
}
