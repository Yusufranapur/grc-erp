using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ───────────────────────── Client Payments (collections) ─────────────────────────
[ApiController]
[Route("api/v1/payments")]
public class PaymentsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly IProjectScope _scope;
    private readonly ICurrentUser _current;
    private readonly IApprovalEngine _approvals;
    private readonly IApprovalFinalizer _finalizer;
    public PaymentsController(IAppDbContext db, INumberGenerator numbers, IProjectScope scope, ICurrentUser current, IApprovalEngine approvals, IApprovalFinalizer finalizer)
    { _db = db; _numbers = numbers; _scope = scope; _current = current; _approvals = approvals; _finalizer = finalizer; }

    public record PayDto(long Id, string PaymentNo, long InvoiceId, string? InvoiceNo, long ProjectId, string? ProjectName, long ClientId, string? ClientName, decimal Amount, string? Method, DateTime ReceivedDate, string? Reference, DocumentStatus Status);
    public record PayInput(long InvoiceId, decimal Amount, string? Method, DateTime ReceivedDate, string? Reference);

    private IQueryable<Payment> Q() => _db.Set<Payment>().Include(p => p.Invoice).Include(p => p.Project).Include(p => p.Client);
    private static PayDto Map(Payment p) => new(p.Id, p.PaymentNo, p.InvoiceId, p.Invoice?.InvoiceNo, p.ProjectId, p.Project?.Name, p.ClientId, p.Client?.Name, p.Amount, p.Method, p.ReceivedDate, p.Reference, p.Status);

    [HttpGet, HasPermission("Payments.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] long? clientId, [FromQuery] string? status,
        [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(p => p.ProjectId == projectId);
        if (clientId.HasValue) query = query.Where(p => p.ClientId == clientId);
        if (createdById.HasValue) query = query.Where(p => p.CreatedById == createdById);
        if (Enum.TryParse<DocumentStatus>(status, true, out var st)) query = query.Where(p => p.Status == st);
        if (from.HasValue) query = query.Where(p => p.ReceivedDate >= from.Value);
        if (to.HasValue) query = query.Where(p => p.ReceivedDate < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => __ids.Contains(x.ProjectId)); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(p => p.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpPost, HasPermission("Payments.Create")]
    public async Task<IActionResult> Create([FromBody] PayInput i, CancellationToken ct)
    {
        if (i.Amount <= 0) return BadRequest(new ProblemDetails { Title = "Amount must be greater than zero" });
        var inv = await _db.Set<Invoice>().FirstOrDefaultAsync(x => x.Id == i.InvoiceId, ct);
        if (inv is null) return BadRequest(new ProblemDetails { Title = "Select a valid invoice" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(inv.ProjectId)) return NotFound();
        if (inv.Status != DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "Payments can only be recorded against an approved invoice" });
        var priorPaid = await _db.Set<Payment>().Where(x => x.InvoiceId == inv.Id && x.Status == DocumentStatus.Approved).SumAsync(x => (decimal?)x.Amount, ct) ?? 0;
        if (priorPaid + i.Amount > inv.NetPayable + 0.001m) return BadRequest(new ProblemDetails { Title = $"Payment exceeds the invoice balance (net {inv.NetPayable:0.###} KD, already received {priorPaid:0.###})" });
        // Maker-checker: a recorded receipt starts as Draft and only counts toward Paid/Outstanding once a second
        // person approves it (banking-grade money-in control).
        var p = new Payment { PaymentNo = await _numbers.NextAsync("PAYMENT", null, ct), InvoiceId = inv.Id, ProjectId = inv.ProjectId, ClientId = inv.ClientId, Amount = i.Amount, Method = i.Method?.Trim(), ReceivedDate = i.ReceivedDate == default ? DateTime.UtcNow : i.ReceivedDate, Reference = i.Reference?.Trim(), Status = DocumentStatus.Draft };
        _db.Set<Payment>().Add(p); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == p.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Payments.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] PayInput i, CancellationToken ct)
    {
        if (i.Amount <= 0) return BadRequest(new ProblemDetails { Title = "Amount must be greater than zero" });
        var p = await _db.Set<Payment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(p.ProjectId)) return NotFound();
        if (p.Status is not (DocumentStatus.Draft or DocumentStatus.Returned))
            return BadRequest(new ProblemDetails { Title = $"A {p.Status} payment cannot be edited — reject/reverse it first." });
        // Re-validate against the invoice balance (Create enforces this; Update must too, or an edit can overpay).
        var inv = await _db.Set<Invoice>().FirstOrDefaultAsync(x => x.Id == p.InvoiceId, ct);
        if (inv is null) return BadRequest(new ProblemDetails { Title = "The invoice for this payment no longer exists" });
        var otherPaid = await _db.Set<Payment>().Where(x => x.InvoiceId == p.InvoiceId && x.Id != id && x.Status == DocumentStatus.Approved).SumAsync(x => (decimal?)x.Amount, ct) ?? 0;
        if (otherPaid + i.Amount > inv.NetPayable + 0.001m) return BadRequest(new ProblemDetails { Title = $"Payment exceeds the invoice balance (net {inv.NetPayable:0.###} KD, other payments already {otherPaid:0.###})" });
        p.Amount = i.Amount; p.Method = i.Method?.Trim(); p.ReceivedDate = i.ReceivedDate; p.Reference = i.Reference?.Trim();
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/submit"), HasPermission("Payments.Edit")]
    public async Task<IActionResult> Submit(long id, CancellationToken ct)
    {
        var p = await _db.Set<Payment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(p.ProjectId)) return NotFound();
        if (p.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = $"Cannot submit a {p.Status} payment" });
        p.Status = DocumentStatus.Submitted;
        await _db.SaveChangesAsync(ct);
        await _approvals.RouteAsync(DocTypes.Payment, p.Id, p.ProjectId, p.Amount, _current.UserId ?? p.CreatedById ?? 0, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/approve"), HasPermission("Payments.Approve")]
    public async Task<IActionResult> Approve(long id, CancellationToken ct)
    {
        var p = await _db.Set<Payment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (p.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted payment can be approved" });
        // Re-check the invoice balance at approval time so two draft receipts can't jointly overpay.
        var inv = await _db.Set<Invoice>().FirstOrDefaultAsync(x => x.Id == p.InvoiceId, ct);
        var approvedOther = await _db.Set<Payment>().Where(x => x.InvoiceId == p.InvoiceId && x.Id != id && x.Status == DocumentStatus.Approved).SumAsync(x => (decimal?)x.Amount, ct) ?? 0;
        if (inv is not null && approvedOther + p.Amount > inv.NetPayable + 0.001m)
            return BadRequest(new ProblemDetails { Title = $"Approving this receipt would exceed the invoice balance (net {inv.NetPayable:0.###} KD, already approved {approvedOther:0.###})." });
        var req = await _approvals.FindOpenAsync(DocTypes.Payment, id, ct);
        if (req is not null)
        {
            var r = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Approve, null, null, ct);
            if (!r.Success) return StatusCode(r.Status, new ProblemDetails { Title = r.Error, Status = r.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(p.ProjectId)) return NotFound();
        if (Sod.BlocksSelfApproval(_current, p.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot approve a payment you recorded (segregation of duties)", Status = 403 });
        p.Status = DocumentStatus.Approved; await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/reject"), HasPermission("Payments.Approve")]
    public async Task<IActionResult> Reject(long id, CancellationToken ct)
    {
        var p = await _db.Set<Payment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(p.ProjectId)) return NotFound();
        if (p.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted payment can be rejected" });
        var req = await _approvals.FindOpenAsync(DocTypes.Payment, id, ct);
        if (req is not null)
        {
            var r = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Reject, null, null, ct);
            if (!r.Success) return StatusCode(r.Status, new ProblemDetails { Title = r.Error, Status = r.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        p.Status = DocumentStatus.Rejected; await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Payments.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var p = await _db.Set<Payment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(p.ProjectId)) return NotFound();
        if (p.Status == DocumentStatus.Approved)
            return BadRequest(new ProblemDetails { Title = "An approved payment cannot be deleted — a super administrator must reverse it." });
        _db.Set<Payment>().Remove(p); await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}

// ───────────────────────── Retention Release ─────────────────────────
// Phase 5: routable maker-checker document (Draft→Submit→Approve via the approval engine).
// Releasing retention gives client money back — it can no longer self-approve on create.
[ApiController]
[Route("api/v1/retention-releases")]
public class RetentionReleasesController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly IProjectScope _scope;
    private readonly ICurrentUser _current;
    private readonly IApprovalEngine _approvals;
    private readonly IApprovalFinalizer _finalizer;
    public RetentionReleasesController(IAppDbContext db, INumberGenerator numbers, IProjectScope scope, ICurrentUser current, IApprovalEngine approvals, IApprovalFinalizer finalizer)
    { _db = db; _numbers = numbers; _scope = scope; _current = current; _approvals = approvals; _finalizer = finalizer; }

    public record RrDto(long Id, string ReleaseNo, long ProjectId, string? ProjectName, long? InvoiceId, decimal Amount, DateTime ReleasedDate, DocumentStatus Status);
    public record RrInput(long ProjectId, long? InvoiceId, decimal Amount, DateTime ReleasedDate);

    private IQueryable<RetentionRelease> Q() => _db.Set<RetentionRelease>().Include(r => r.Project);
    private static RrDto Map(RetentionRelease r) => new(r.Id, r.ReleaseNo, r.ProjectId, r.Project?.Name, r.InvoiceId, r.Amount, r.ReleasedDate, r.Status);

    [HttpGet, HasPermission("Payments.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] string? status, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(r => r.ProjectId == projectId);
        if (Enum.TryParse<DocumentStatus>(status, true, out var st)) query = query.Where(r => r.Status == st);
        if (createdById.HasValue) query = query.Where(r => r.CreatedById == createdById);
        if (from.HasValue) query = query.Where(r => r.CreatedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(r => r.CreatedAtUtc < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => __ids.Contains(x.ProjectId)); }
        var data = await query.OrderByDescending(r => r.Id).Select(r => Map(r)).ToListAsync(ct);
        return Ok(new { data, page = 1, pageSize = data.Count, total = data.Count });
    }

    // Retention "reserved" by other live releases: everything that isn't dead (rejected/cancelled) counts,
    // so two parallel drafts can't jointly promise more than is held. The strict approved-only re-check
    // happens at approval time in ApprovalFinalizer.PreApproveErrorAsync.
    private async Task<string?> OverHeldErrorAsync(long projectId, decimal amount, long? excludeId, CancellationToken ct)
    {
        var withheld = await _db.Set<Invoice>().Where(x => x.ProjectId == projectId && x.Status == DocumentStatus.Approved).SumAsync(x => (decimal?)x.RetentionAmount, ct) ?? 0;
        var reserved = await _db.Set<RetentionRelease>().Where(x => x.ProjectId == projectId && x.Id != (excludeId ?? 0)
            && x.Status != DocumentStatus.Rejected && x.Status != DocumentStatus.Cancelled).SumAsync(x => (decimal?)x.Amount, ct) ?? 0;
        var held = withheld - reserved;
        return amount > held + 0.001m ? $"Release exceeds the retention held on this project ({(held < 0 ? 0 : held):0.###} KD available, counting pending releases)" : null;
    }

    [HttpPost, HasPermission("Payments.Create")]
    public async Task<IActionResult> Create([FromBody] RrInput i, CancellationToken ct)
    {
        if (i.Amount <= 0) return BadRequest(new ProblemDetails { Title = "Amount must be greater than zero" });
        if (!await _db.Set<Project>().AnyAsync(p => p.Id == i.ProjectId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid project" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(i.ProjectId)) return NotFound();
        if (await OverHeldErrorAsync(i.ProjectId, i.Amount, null, ct) is { } err) return BadRequest(new ProblemDetails { Title = err });
        var r = new RetentionRelease { ReleaseNo = await _numbers.NextAsync("RETENTION", null, ct), ProjectId = i.ProjectId, InvoiceId = i.InvoiceId, Amount = i.Amount, ReleasedDate = i.ReleasedDate == default ? DateTime.UtcNow : i.ReleasedDate, Status = DocumentStatus.Draft };
        _db.Set<RetentionRelease>().Add(r); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == r.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Payments.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] RrInput i, CancellationToken ct)
    {
        if (i.Amount <= 0) return BadRequest(new ProblemDetails { Title = "Amount must be greater than zero" });
        var r = await _db.Set<RetentionRelease>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(r.ProjectId)) return NotFound();
        if (r.Status is not (DocumentStatus.Draft or DocumentStatus.Returned))
            return BadRequest(new ProblemDetails { Title = $"A {r.Status} retention release cannot be edited." });
        if (await OverHeldErrorAsync(r.ProjectId, i.Amount, id, ct) is { } err) return BadRequest(new ProblemDetails { Title = err });
        r.InvoiceId = i.InvoiceId; r.Amount = i.Amount; r.ReleasedDate = i.ReleasedDate == default ? r.ReleasedDate : i.ReleasedDate;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/submit"), HasPermission("Payments.Edit")]
    public async Task<IActionResult> Submit(long id, CancellationToken ct)
    {
        var r = await _db.Set<RetentionRelease>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(r.ProjectId)) return NotFound();
        if (r.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = $"Cannot submit a {r.Status} retention release" });
        r.Status = DocumentStatus.Submitted;
        await _db.SaveChangesAsync(ct);
        await _approvals.RouteAsync(DocTypes.RetentionRelease, r.Id, r.ProjectId, r.Amount, _current.UserId ?? r.CreatedById ?? 0, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/approve"), HasPermission("Payments.Approve")]
    public async Task<IActionResult> Approve(long id, CancellationToken ct)
    {
        var r0 = await _db.Set<RetentionRelease>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r0 is null) return NotFound();
        if (r0.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted retention release can be approved" });
        var req = await _approvals.FindOpenAsync(DocTypes.RetentionRelease, id, ct);
        if (req is not null)
        {
            var r = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Approve, null, null, ct);
            if (!r.Success) return StatusCode(r.Status, new ProblemDetails { Title = r.Error, Status = r.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        // Legacy single-step (no matrix rule matched at submit) — same gates the engine runs.
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(r0.ProjectId)) return NotFound();
        if (Sod.BlocksSelfApproval(_current, r0.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot approve a retention release you recorded (segregation of duties)", Status = 403 });
        if (await _finalizer.PreApproveErrorAsync(DocTypes.RetentionRelease, id, _current.IsSuperAdmin, ct) is { } gateErr)
            return BadRequest(new ProblemDetails { Title = gateErr });
        await _finalizer.FinalizeAsync(DocTypes.RetentionRelease, id, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/reject"), HasPermission("Payments.Approve")]
    public async Task<IActionResult> Reject(long id, CancellationToken ct)
    {
        var r0 = await _db.Set<RetentionRelease>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r0 is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(r0.ProjectId)) return NotFound();
        if (r0.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted retention release can be rejected" });
        var req = await _approvals.FindOpenAsync(DocTypes.RetentionRelease, id, ct);
        if (req is not null)
        {
            var r = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Reject, null, null, ct);
            if (!r.Success) return StatusCode(r.Status, new ProblemDetails { Title = r.Error, Status = r.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        r0.Status = DocumentStatus.Rejected; await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Payments.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var r = await _db.Set<RetentionRelease>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(r.ProjectId)) return NotFound();
        if (r.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "A posted retention release cannot be deleted — it is a financial record." });
        _db.Set<RetentionRelease>().Remove(r); await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}

// ───────────────────────── Advance Payments ─────────────────────────
// Phase 5: routable maker-checker document (Draft→Submit→Approve via the approval engine).
// An advance is real money received — a second person must confirm it before invoices recover against it.
[ApiController]
[Route("api/v1/advances")]
public class AdvancesController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly IProjectScope _scope;
    private readonly ICurrentUser _current;
    private readonly IApprovalEngine _approvals;
    private readonly IApprovalFinalizer _finalizer;
    public AdvancesController(IAppDbContext db, INumberGenerator numbers, IProjectScope scope, ICurrentUser current, IApprovalEngine approvals, IApprovalFinalizer finalizer)
    { _db = db; _numbers = numbers; _scope = scope; _current = current; _approvals = approvals; _finalizer = finalizer; }

    public record AdvDto(long Id, string AdvanceNo, long ProjectId, string? ProjectName, long ClientId, string? ClientName, decimal Amount, decimal RecoveryPct, decimal RecoveredToDate, DateTime ReceivedDate, DocumentStatus Status);
    public record AdvInput(long ProjectId, decimal Amount, decimal RecoveryPct, DateTime ReceivedDate);

    private IQueryable<AdvancePayment> Q() => _db.Set<AdvancePayment>().Include(a => a.Project).Include(a => a.Client);
    private static AdvDto Map(AdvancePayment a) => new(a.Id, a.AdvanceNo, a.ProjectId, a.Project?.Name, a.ClientId, a.Client?.Name, a.Amount, a.RecoveryPct, a.RecoveredToDate, a.ReceivedDate, a.Status);

    [HttpGet, HasPermission("Payments.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] string? status, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(a => a.ProjectId == projectId);
        if (Enum.TryParse<DocumentStatus>(status, true, out var st)) query = query.Where(a => a.Status == st);
        if (createdById.HasValue) query = query.Where(a => a.CreatedById == createdById);
        if (from.HasValue) query = query.Where(a => a.CreatedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(a => a.CreatedAtUtc < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => __ids.Contains(x.ProjectId)); }
        var data = await query.OrderByDescending(a => a.Id).Select(a => Map(a)).ToListAsync(ct);
        return Ok(new { data, page = 1, pageSize = data.Count, total = data.Count });
    }

    [HttpPost, HasPermission("Payments.Create")]
    public async Task<IActionResult> Create([FromBody] AdvInput i, CancellationToken ct)
    {
        if (i.Amount <= 0) return BadRequest(new ProblemDetails { Title = "Amount must be greater than zero" });
        var project = await _db.Set<Project>().FirstOrDefaultAsync(p => p.Id == i.ProjectId, ct);
        if (project is null) return BadRequest(new ProblemDetails { Title = "Select a valid project" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(project.Id)) return NotFound();
        var a = new AdvancePayment { AdvanceNo = await _numbers.NextAsync("ADVANCE", null, ct), ProjectId = project.Id, ClientId = project.ClientId, Amount = i.Amount, RecoveryPct = Math.Clamp(i.RecoveryPct, 0, 100), RecoveredToDate = 0, ReceivedDate = i.ReceivedDate == default ? DateTime.UtcNow : i.ReceivedDate, Status = DocumentStatus.Draft };
        _db.Set<AdvancePayment>().Add(a); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == a.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Payments.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] AdvInput i, CancellationToken ct)
    {
        if (i.Amount <= 0) return BadRequest(new ProblemDetails { Title = "Amount must be greater than zero" });
        var a = await _db.Set<AdvancePayment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(a.ProjectId)) return NotFound();
        if (a.Status is not (DocumentStatus.Draft or DocumentStatus.Returned))
            return BadRequest(new ProblemDetails { Title = $"A {a.Status} advance cannot be edited." });
        a.Amount = i.Amount; a.RecoveryPct = Math.Clamp(i.RecoveryPct, 0, 100); a.ReceivedDate = i.ReceivedDate == default ? a.ReceivedDate : i.ReceivedDate;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/submit"), HasPermission("Payments.Edit")]
    public async Task<IActionResult> Submit(long id, CancellationToken ct)
    {
        var a = await _db.Set<AdvancePayment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(a.ProjectId)) return NotFound();
        if (a.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = $"Cannot submit a {a.Status} advance" });
        a.Status = DocumentStatus.Submitted;
        await _db.SaveChangesAsync(ct);
        await _approvals.RouteAsync(DocTypes.AdvancePayment, a.Id, a.ProjectId, a.Amount, _current.UserId ?? a.CreatedById ?? 0, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/approve"), HasPermission("Payments.Approve")]
    public async Task<IActionResult> Approve(long id, CancellationToken ct)
    {
        var a0 = await _db.Set<AdvancePayment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a0 is null) return NotFound();
        if (a0.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted advance can be approved" });
        var req = await _approvals.FindOpenAsync(DocTypes.AdvancePayment, id, ct);
        if (req is not null)
        {
            var r = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Approve, null, null, ct);
            if (!r.Success) return StatusCode(r.Status, new ProblemDetails { Title = r.Error, Status = r.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(a0.ProjectId)) return NotFound();
        if (Sod.BlocksSelfApproval(_current, a0.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot approve an advance you recorded (segregation of duties)", Status = 403 });
        await _finalizer.FinalizeAsync(DocTypes.AdvancePayment, id, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/reject"), HasPermission("Payments.Approve")]
    public async Task<IActionResult> Reject(long id, CancellationToken ct)
    {
        var a0 = await _db.Set<AdvancePayment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a0 is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(a0.ProjectId)) return NotFound();
        if (a0.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted advance can be rejected" });
        var req = await _approvals.FindOpenAsync(DocTypes.AdvancePayment, id, ct);
        if (req is not null)
        {
            var r = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Reject, null, null, ct);
            if (!r.Success) return StatusCode(r.Status, new ProblemDetails { Title = r.Error, Status = r.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        a0.Status = DocumentStatus.Rejected; await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Payments.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var a = await _db.Set<AdvancePayment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(a.ProjectId)) return NotFound();
        if (a.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "An approved advance cannot be deleted — it is a financial record." });
        if (a.RecoveredToDate > 0) return BadRequest(new ProblemDetails { Title = $"This advance has already been recovered on invoices ({a.RecoveredToDate:0.###} KD) — it cannot be deleted." });
        _db.Set<AdvancePayment>().Remove(a); await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}
