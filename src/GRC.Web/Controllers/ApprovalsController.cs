using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ───────────────────────── Approval Center ─────────────────────────
[ApiController]
[Route("api/v1/approvals")]
[Authorize]
public class ApprovalsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly IApprovalEngine _engine;
    private readonly ICurrentUser _current;
    private readonly IProjectScope _scope;
    public ApprovalsController(IAppDbContext db, IApprovalEngine engine, ICurrentUser current, IProjectScope scope) { _db = db; _engine = engine; _current = current; _scope = scope; }

    /// <summary>May the caller view this approval request? Super-admin, its submitter, anyone who can see its project,
    /// or anyone eligible to act on one of its steps (approval authority is role-based / cross-project by design).</summary>
    private async Task<bool> CanViewAsync(ApprovalRequest r, CancellationToken ct)
    {
        if (_current.IsSuperAdmin) return true;
        var uid = _current.UserId;
        if (uid is null) return false;
        if (r.SubmittedById == uid) return true;
        if (r.ProjectId is { } pid && (await _scope.VisibleProjectIdsAsync(ct)).Contains(pid)) return true;
        // eligible approver: a step named them directly, or targets a role they hold
        var myRoles = await _db.Set<UserRole>().Where(ur => ur.UserId == uid).Select(ur => ur.RoleId).ToListAsync(ct);
        return r.Steps.Any(s => s.ApproverUserId == uid || (s.ApproverRoleId is { } rid && myRoles.Contains(rid)));
    }

    public record ApprovalListDto(long Id, string EntityType, long EntityId, string? DocNo, string Slug, decimal Amount,
        long? ProjectId, string? ProjectName, string SubmittedBy, DateTime SubmittedAt, int CurrentStep, int TotalSteps, string? StepRole);
    public record StepDto(int StepNo, string? Role, long? ApproverUserId, string Status);
    public record DecisionDto(int StepNo, string Decider, string Action, string? Comments, DateTime DecidedAt);
    // SubmittedById + CanDecide are additive (mobile builds ≤1.3.0 ignore them): the id lets clients
    // detect "my own request" reliably (full-name equality breaks on duplicate names), and CanDecide
    // lets them hide decision buttons the decide endpoint would refuse anyway.
    public record ApprovalDetailDto(long Id, string EntityType, long EntityId, string? DocNo, string Slug, decimal Amount,
        long? ProjectId, string? ProjectName, string SubmittedBy, DateTime SubmittedAt, string Status, int CurrentStep,
        List<StepDto> Steps, List<DecisionDto> Decisions, long SubmittedById = 0, bool CanDecide = false);
    public record DecideInput(string Action, string? Comments, long? DelegateToId);

    // SPA slugs come from the central Deep Linking engine (GRC.Domain.Common.DeepLinks) so the
    // Approval Center, notifications, and emails all build identical links. (This also fixed the old
    // local map's "boqs" — the SPA route is "boq".)
    private static string SlugFor(string entityType) =>
        entityType == DocTypes.CustodyExpense ? "custody" : DeepLinks.SlugOf(entityType) ?? "";

    private async Task<string?> DocNoAsync(string type, long id, CancellationToken ct) => type switch
    {
        DocTypes.Expense => (await _db.Set<Expense>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.ExpenseNo,
        DocTypes.VendorInvoice => (await _db.Set<VendorInvoice>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.VendorInvNo,
        DocTypes.ChangeOrder => (await _db.Set<ChangeOrder>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.ChangeOrderNo,
        DocTypes.Quotation => (await _db.Set<Quotation>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.QuotationNo,
        DocTypes.PurchaseOrder => (await _db.Set<PurchaseOrder>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.PoNo,
        DocTypes.Invoice => (await _db.Set<Invoice>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.InvoiceNo,
        DocTypes.EquipmentCost => $"EQC-{id}",
        DocTypes.CustodyExpense => (await _db.Set<CustodyExpense>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.ExpenseNo,
        DocTypes.RetentionRelease => (await _db.Set<RetentionRelease>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.ReleaseNo,
        DocTypes.AdvancePayment => (await _db.Set<AdvancePayment>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.AdvanceNo,
        _ => $"{type}-{id}",
    };

    private async Task<ApprovalListDto> ToListDto(ApprovalRequest r, Dictionary<long, string> roleNames, CancellationToken ct)
    {
        var step = r.Steps.FirstOrDefault(s => s.StepNo == r.CurrentStep);
        var stepRole = step?.ApproverRoleId is long rid && roleNames.TryGetValue(rid, out var rn) ? rn
            : step?.ApproverUserId is not null ? "Specific approver" : "Manager";
        // A null doc-no means the underlying document no longer resolves (deleted after submission) —
        // label it instead of rendering a blank row the user can't identify.
        return new ApprovalListDto(r.Id, r.EntityType, r.EntityId, await DocNoAsync(r.EntityType, r.EntityId, ct) ?? "(deleted)",
            SlugFor(r.EntityType), r.Amount, r.ProjectId, r.Project?.Name,
            r.SubmittedBy?.FullName ?? "—", r.CreatedAtUtc, r.CurrentStep, r.Steps.Count, stepRole);
    }

    private async Task<Dictionary<long, string>> RoleNamesAsync(CancellationToken ct) =>
        await _db.Set<Role>().AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);

    /// <summary>My inbox — approvals waiting on me (current step assigned to my role / me / delegated).</summary>
    [HttpGet("pending")]
    public async Task<IActionResult> Pending(CancellationToken ct)
    {
        if (_current.UserId is not long uid) return Unauthorized();
        var reqs = await _engine.PendingForAsync(uid, ct);
        var roles = await RoleNamesAsync(ct);
        var data = new List<ApprovalListDto>();
        foreach (var r in reqs) data.Add(await ToListDto(r, roles, ct));
        return Ok(new { data, total = data.Count });
    }

    /// <summary>Badge count for the header bell.</summary>
    [HttpGet("count")]
    public async Task<IActionResult> Count(CancellationToken ct)
    {
        if (_current.UserId is not long uid) return Ok(new { count = 0 });
        return Ok(new { count = await _engine.PendingCountAsync(uid, ct) });
    }

    /// <summary>Requests I submitted — to track where they are.</summary>
    [HttpGet("my-requests")]
    public async Task<IActionResult> Mine(CancellationToken ct)
    {
        if (_current.UserId is not long uid) return Unauthorized();
        var reqs = await _db.Set<ApprovalRequest>().AsNoTracking().Include(r => r.Steps).Include(r => r.Project).Include(r => r.SubmittedBy)
            .Where(r => r.SubmittedById == uid).OrderByDescending(r => r.Id).Take(100).ToListAsync(ct);
        var roles = await RoleNamesAsync(ct);
        var data = new List<object>();
        foreach (var r in reqs)
            data.Add(new { dto = await ToListDto(r, roles, ct), status = r.Status.ToString() });
        return Ok(new { data, total = data.Count });
    }

    // ── Approvals Register: one filterable "who approved what, when" list across every document type ──
    public record RegisterRow(long id, string entityType, string docType, long entityId, string? docNo, string slug,
        string approvedBy, DateTime approvedAtUtc, string? submittedBy, decimal? amount, string? projectName);

    private static string DocTypeFriendly(string t) => t switch
    {
        DocTypes.Quotation => "Quotation", DocTypes.PurchaseOrder => "Purchase Order", DocTypes.Invoice => "Client Invoice",
        DocTypes.VendorInvoice => "Vendor Invoice", DocTypes.Payment => "Client Payment", DocTypes.VendorPayment => "Vendor Payment",
        DocTypes.Expense => "Expense", DocTypes.ChangeOrder => "Change Order", DocTypes.EquipmentCost => "Equipment Cost",
        DocTypes.Boq => "BOQ", DocTypes.MaterialRequest => "Material Request",
        _ => System.Text.RegularExpressions.Regex.Replace(t, "(?<=.)([A-Z])", " $1"),
    };

    [HttpGet("register"), HasPermission("Reports.Read")]
    public async Task<IActionResult> Register([FromQuery] string? q, [FromQuery] string? docType, [FromQuery] long? approvedById,
        [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default)
    {
        var query = _db.Set<DocumentApproval>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(docType)) query = query.Where(x => x.EntityType == docType);
        if (approvedById.HasValue) query = query.Where(x => x.ApprovedById == approvedById);
        if (from.HasValue) query = query.Where(x => x.ApprovedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(x => x.ApprovedAtUtc < to.Value.AddDays(1));
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => (x.DocNo != null && x.DocNo.Contains(q)) || x.EntityType.Contains(q));

        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(x => x.ApprovedAtUtc).ThenByDescending(x => x.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new { x.EntityType, x.EntityId, x.DocNo, x.ApprovedById, x.ApprovedAtUtc }).ToListAsync(ct);

        var approverIds = rows.Where(r => r.ApprovedById != null).Select(r => r.ApprovedById!.Value).Distinct().ToList();
        var names = await _db.Set<User>().AsNoTracking().Where(u => approverIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var entIds = rows.Select(r => r.EntityId).Distinct().ToList();
        var reqs = await _db.Set<ApprovalRequest>().AsNoTracking().Include(a => a.SubmittedBy).Include(a => a.Project)
            .Where(a => entIds.Contains(a.EntityId)).ToListAsync(ct);
        var reqMap = reqs.GroupBy(a => a.EntityType + "#" + a.EntityId).ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.Id).First());

        var data = new List<RegisterRow>();
        foreach (var r in rows)
        {
            var req = reqMap.GetValueOrDefault(r.EntityType + "#" + r.EntityId);
            var docNo = !string.IsNullOrWhiteSpace(r.DocNo) ? r.DocNo : (await DocNoAsync(r.EntityType, r.EntityId, ct) ?? "(deleted)");
            data.Add(new RegisterRow(r.EntityId, r.EntityType, DocTypeFriendly(r.EntityType), r.EntityId, docNo,
                SlugFor(r.EntityType),
                r.ApprovedById is long aid && names.TryGetValue(aid, out var n) ? n : "—",
                r.ApprovedAtUtc, req?.SubmittedBy?.FullName, req?.Amount, req?.Project?.Name));
        }
        return Ok(new { data, total, page, pageSize });
    }

    /// <summary>Batch "who approved" lookup for a page of documents of one type — powers the "Approved by"
    /// column shown on each document list. Returns { "entityId": { approvedBy, approvedAt } } for approved ones.</summary>
    // Authenticated-only by design: this feeds the "Approved by" column on every document list, so it must not
    // require a report permission. It returns only approver name + date for ids the caller supplies (obtained from
    // a list they were already authorized to see); low-sensitivity, so no per-type scope gate (see readiness report).
    [HttpGet("stamps")]
    public async Task<IActionResult> Stamps([FromQuery] string? entityType, [FromQuery] string? ids, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(entityType) || string.IsNullOrWhiteSpace(ids)) return Ok(new Dictionary<string, object>());
        var idList = ids.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => long.TryParse(s.Trim(), out var n) ? n : 0).Where(n => n > 0).Distinct().ToList();
        if (idList.Count == 0) return Ok(new Dictionary<string, object>());

        var stamps = await _db.Set<DocumentApproval>().AsNoTracking()
            .Where(x => x.EntityType == entityType && idList.Contains(x.EntityId))
            .Select(x => new { x.EntityId, x.ApprovedById, x.ApprovedAtUtc }).ToListAsync(ct);
        var approverIds = stamps.Where(s => s.ApprovedById != null).Select(s => s.ApprovedById!.Value).Distinct().ToList();
        var names = await _db.Set<User>().AsNoTracking().Where(u => approverIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

        var result = stamps.GroupBy(s => s.EntityId).ToDictionary(
            g => g.Key.ToString(),
            g => { var latest = g.OrderByDescending(x => x.ApprovedAtUtc).First();
                   return (object)new { approvedBy = latest.ApprovedById is long a && names.TryGetValue(a, out var n) ? n : null, approvedAt = latest.ApprovedAtUtc }; });
        return Ok(result);
    }

    /// <summary>Full trail for one request — steps + every decision (who/what/when/comment).</summary>
    [HttpGet("{id:long}")]
    public async Task<IActionResult> Detail(long id, CancellationToken ct)
    {
        var r = await _db.Set<ApprovalRequest>().AsNoTracking().Include(x => x.Steps).Include(x => x.Project).Include(x => x.SubmittedBy)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!await CanViewAsync(r, ct)) return NotFound(); // don't leak cross-project approval details (amount, decision trail)
        var roles = await RoleNamesAsync(ct);
        var stepIds = r.Steps.Select(s => s.Id).ToList();
        var decisions = await _db.Set<ApprovalDecision>().AsNoTracking().Include(d => d.Decider)
            .Where(d => stepIds.Contains(d.ApprovalStepId)).OrderBy(d => d.Id).ToListAsync(ct);
        var stepNoById = r.Steps.ToDictionary(s => s.Id, s => s.StepNo);
        var detail = new ApprovalDetailDto(r.Id, r.EntityType, r.EntityId, await DocNoAsync(r.EntityType, r.EntityId, ct) ?? "(deleted)",
            SlugFor(r.EntityType), r.Amount, r.ProjectId, r.Project?.Name, r.SubmittedBy?.FullName ?? "—",
            r.CreatedAtUtc, r.Status.ToString(), r.CurrentStep,
            r.Steps.OrderBy(s => s.StepNo).Select(s => new StepDto(s.StepNo,
                s.ApproverRoleId is long rid && roles.TryGetValue(rid, out var rn) ? rn : (s.ApproverUserId is not null ? "Specific approver" : "Manager"),
                s.ApproverUserId, s.Status.ToString())).ToList(),
            decisions.Select(d => new DecisionDto(stepNoById.GetValueOrDefault(d.ApprovalStepId), d.Decider?.FullName ?? "—",
                d.Action.ToString(), d.Comments, d.DecidedAtUtc)).ToList(),
            r.SubmittedById,
            _current.UserId is { } cuid && await _engine.CanDecideAsync(r.Id, cuid, ct));
        return Ok(detail);
    }

    /// <summary>Act on the current step: approve / reject / return / delegate.</summary>
    [HttpPost("{id:long}/decide")]
    public async Task<IActionResult> Decide(long id, [FromBody] DecideInput input, CancellationToken ct)
    {
        if (_current.UserId is not long uid) return Unauthorized();
        if (!Enum.TryParse<ApprovalAction>(input.Action, true, out var action))
            return BadRequest(new ProblemDetails { Title = "Unknown action" });
        var result = await _engine.DecideAsync(id, uid, action, input.Comments, input.DelegateToId, ct);
        if (!result.Success) return StatusCode(result.Status, new ProblemDetails { Title = result.Error, Status = result.Status });
        return Ok(new { ok = true, completed = result.Completed });
    }

    /// <summary>Maker withdraws their own pending request (before any level approved it) — back to Draft.</summary>
    [HttpPost("{id:long}/withdraw")]
    public async Task<IActionResult> Withdraw(long id, CancellationToken ct)
    {
        if (_current.UserId is not long uid) return Unauthorized();
        var result = await _engine.WithdrawAsync(id, uid, ct);
        if (!result.Success) return StatusCode(result.Status, new ProblemDetails { Title = result.Error, Status = result.Status });
        return Ok(new { ok = true });
    }

    /// <summary>Maker nudges their own pending request: sends the approval manager (fallback reporting manager) an
    /// in-app bell + email reminder that the document is awaiting approval. Per-document 1-hour cooldown to avoid spam.</summary>
    [HttpPost("{id:long}/remind")]
    public async Task<IActionResult> Remind(long id, CancellationToken ct)
    {
        if (_current.UserId is not long uid) return Unauthorized();
        var req = await _db.Set<ApprovalRequest>().Include(r => r.SubmittedBy).FirstOrDefaultAsync(r => r.Id == id, ct);
        if (req is null) return NotFound(new ProblemDetails { Title = "Request not found", Status = 404 });
        if (req.SubmittedById != uid && !_current.IsSuperAdmin)
            return StatusCode(403, new ProblemDetails { Title = "You can only send reminders for your own requests.", Status = 403 });
        if (req.Status != ApprovalRequestStatus.Pending)
            return BadRequest(new ProblemDetails { Title = "This request is not pending approval.", Status = 400 });

        // Same recipient as the "approval needed" email policy: ONE person — the submitter's approval manager.
        var mgrId = req.SubmittedBy?.ApprovalManagerId ?? req.SubmittedBy?.ReportingManagerId;
        if (mgrId is null)
            return BadRequest(new ProblemDetails { Title = "No approval manager is set on your account — ask an administrator to set one.", Status = 400 });

        // Per-document cooldown (1h) via the audit trail: block repeat nudges (double-clicks / nagging the manager).
        var eid = req.EntityId.ToString();
        var since = DateTime.UtcNow.AddHours(-1);
        var already = await _db.Set<AuditLog>().AsNoTracking().AnyAsync(a =>
            a.Module == "Approvals" && a.Action == "Reminder" && a.EntityType == req.EntityType && a.EntityId == eid && a.WhenUtc >= since, ct);
        if (already)
            return StatusCode(429, new ProblemDetails { Title = "A reminder for this document was already sent in the last hour. Please try again later.", Status = 429 });

        var docNo = await DocNoAsync(req.EntityType, req.EntityId, ct);
        var label = string.IsNullOrWhiteSpace(docNo) ? $"{req.EntityType} #{req.EntityId}" : docNo;
        _db.Set<Notification>().Add(new Notification
        {
            UserId = mgrId.Value,
            Title = "Reminder: approval pending",
            Body = $"Reminder from {req.SubmittedBy?.FullName ?? "the submitter"}: {label} is awaiting your approval.",
            Link = "#approvals",
            Type = NotificationType.Approval,
            EmailEligible = true,                 // → the background emailer sends it to the manager
            CreatedAtUtc = DateTime.UtcNow,
        });
        _db.Set<AuditLog>().Add(new AuditLog
        {
            UserId = uid, Module = "Approvals", Action = "Reminder", EntityType = req.EntityType, EntityId = eid,
            WhenUtc = DateTime.UtcNow, IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
            UserAgent = Request.Headers.UserAgent.ToString(),
        });
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true });
    }

    /// <summary>Super Admin: run the overdue-approval escalation pass on demand (it also runs automatically every few minutes).</summary>
    [HttpPost("run-escalation")]
    public async Task<IActionResult> RunEscalation([FromServices] IApprovalEscalator escalator, CancellationToken ct)
    {
        if (!_current.IsSuperAdmin) return StatusCode(403, new ProblemDetails { Title = "Only a Super Admin can run escalation", Status = 403 });
        var n = await escalator.RunOnceAsync(ct);
        return Ok(new { escalated = n });
    }
}

// ───────────────────────── Approval Matrix (config) ─────────────────────────
[ApiController]
[Route("api/v1/approval-rules")]
public class ApprovalRulesController : ControllerBase
{
    private readonly IAppDbContext _db;
    public ApprovalRulesController(IAppDbContext db) => _db = db;

    public record RuleDto(long Id, string DocType, decimal MinAmount, decimal MaxAmount, int RequiredSteps,
        long? Step1RoleId, string? Step1Role, long? Step2RoleId, string? Step2Role, long? Step3RoleId, string? Step3Role,
        long? ProjectId, int? EscalationHours, bool IsActive);
    public record RuleInput(string DocType, decimal MinAmount, decimal MaxAmount, int RequiredSteps,
        long? Step1RoleId, long? Step2RoleId, long? Step3RoleId, long? ProjectId, int? EscalationHours, bool IsActive);

    private IQueryable<ApprovalMatrixRule> Q() => _db.Set<ApprovalMatrixRule>().Include(r => r.Step1Role).Include(r => r.Step2Role).Include(r => r.Step3Role);
    private static RuleDto Map(ApprovalMatrixRule r) => new(r.Id, r.DocType, r.MinAmount, r.MaxAmount, r.RequiredSteps,
        r.Step1RoleId, r.Step1Role?.Name, r.Step2RoleId, r.Step2Role?.Name, r.Step3RoleId, r.Step3Role?.Name,
        r.ProjectId, r.EscalationHours, r.IsActive);

    [HttpGet, HasPermission("ApprovalMatrix.Read")]
    public async Task<IActionResult> List([FromQuery] string? docType, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(docType)) query = query.Where(r => r.DocType == docType);
        var rows = await query.OrderBy(r => r.DocType).ThenBy(r => r.MinAmount).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), total = rows.Count });
    }

    /// <summary>The document types that can be routed through the engine (for the config dropdown).</summary>
    [HttpGet("doc-types"), HasPermission("ApprovalMatrix.Read")]
    public IActionResult DocTypeList() => Ok(new { data = DocTypes.Routable });

    [HttpPost, HasPermission("ApprovalMatrix.Create")]
    public async Task<IActionResult> Create([FromBody] RuleInput i, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(i.DocType)) return BadRequest(new ProblemDetails { Title = "Choose a document type" });
        if (i.MaxAmount < i.MinAmount) return BadRequest(new ProblemDetails { Title = "Max amount must be ≥ min amount" });
        var r = new ApprovalMatrixRule
        {
            DocType = i.DocType.Trim(), MinAmount = i.MinAmount, MaxAmount = i.MaxAmount,
            RequiredSteps = Math.Clamp(i.RequiredSteps, 1, 3), Step1RoleId = i.Step1RoleId, Step2RoleId = i.Step2RoleId, Step3RoleId = i.Step3RoleId,
            ProjectId = i.ProjectId, EscalationHours = i.EscalationHours, IsActive = i.IsActive,
        };
        _db.Set<ApprovalMatrixRule>().Add(r); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == r.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("ApprovalMatrix.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] RuleInput i, CancellationToken ct)
    {
        var r = await _db.Set<ApprovalMatrixRule>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (i.MaxAmount < i.MinAmount) return BadRequest(new ProblemDetails { Title = "Max amount must be ≥ min amount" });
        r.DocType = i.DocType.Trim(); r.MinAmount = i.MinAmount; r.MaxAmount = i.MaxAmount;
        r.RequiredSteps = Math.Clamp(i.RequiredSteps, 1, 3); r.Step1RoleId = i.Step1RoleId; r.Step2RoleId = i.Step2RoleId; r.Step3RoleId = i.Step3RoleId;
        r.ProjectId = i.ProjectId; r.EscalationHours = i.EscalationHours; r.IsActive = i.IsActive;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("ApprovalMatrix.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var r = await _db.Set<ApprovalMatrixRule>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        _db.Set<ApprovalMatrixRule>().Remove(r); await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}
