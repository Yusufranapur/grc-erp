using System.Text.Json;
using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

[ApiController]
[Route("api/v1/invoices")]
public class InvoicesController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly ICurrentUser _current;
    private readonly IProjectScope _scope;
    private readonly IApprovalEngine _approvals;
    private readonly IApprovalFinalizer _finalizer;
    public InvoicesController(IAppDbContext db, INumberGenerator numbers, ICurrentUser current, IProjectScope scope, IApprovalEngine approvals, IApprovalFinalizer finalizer)
    { _db = db; _numbers = numbers; _current = current; _scope = scope; _approvals = approvals; _finalizer = finalizer; }

    public record LineDto(long Id, long? CostCodeId, string Description, decimal ScheduledValue, decimal PreviousPct, decimal PercentComplete, decimal AmountThisPeriod);
    public record LineInput(long? CostCodeId, string Description, decimal ScheduledValue, decimal PreviousPct, decimal PercentComplete);
    public record InvDto(long Id, string InvoiceNo, long ProjectId, string? ProjectName, long ClientId, string? ClientName, string? ClientRefNo, BillingType BillingType,
        DateTime InvoiceDate, decimal RetentionPct, decimal RetentionAmount, decimal PreviouslyBilled, decimal ThisPeriodBilled, decimal SubTotal, decimal Vat, decimal GrandTotal,
        decimal AdvanceRecoveredThisPeriod, decimal NetPayable, decimal Paid, decimal Outstanding, DocumentStatus Status, List<LineDto> Lines, string? RowVersion);
    public record InvInput(long ProjectId, BillingType? BillingType, DateTime? InvoiceDate, decimal RetentionPct, decimal VatPct, decimal AdvanceRecoveredThisPeriod, List<LineInput> Lines, bool AutoAdvanceRecovery = false, string? RowVersion = null);
    // Template used to pre-fill a new invoice from the project's approved quotation (no invoice is created).
    public record QtnLine(string Description, decimal ScheduledValue, decimal PreviousPct);
    public record QtnTemplate(long ProjectId, decimal RetentionPct, decimal VatPct, List<QtnLine> Lines);

    private IQueryable<Invoice> Q() => _db.Set<Invoice>().Include(i => i.Project).Include(i => i.Client).Include(i => i.Lines);
    private static InvDto Map(Invoice i, decimal paid = 0) => new(i.Id, i.InvoiceNo, i.ProjectId, i.Project?.Name, i.ClientId, i.Client?.Name, i.Client?.ClientCode, i.BillingType, i.InvoiceDate,
        i.RetentionPct, i.RetentionAmount, i.PreviouslyBilled, i.ThisPeriodBilled, i.SubTotal, i.Vat, i.GrandTotal, i.AdvanceRecoveredThisPeriod, i.NetPayable,
        paid, Math.Max(0, i.NetPayable - paid), i.Status,
        i.Lines.Select(l => new LineDto(l.Id, l.CostCodeId, l.Description, l.ScheduledValue, l.PreviousPct, l.PercentComplete, l.AmountThisPeriod)).ToList(), Concurrency.Token(i));

    // Approved-payment total per invoice (for Paid / Outstanding display).
    private async Task<Dictionary<long, decimal>> PaidByInvoiceAsync(IEnumerable<long> invoiceIds, CancellationToken ct) =>
        (await _db.Set<Payment>().AsNoTracking().Where(p => invoiceIds.Contains(p.InvoiceId) && p.Status == DocumentStatus.Approved)
            .GroupBy(p => p.InvoiceId).Select(g => new { g.Key, Sum = g.Sum(x => x.Amount) }).ToListAsync(ct))
        .ToDictionary(x => x.Key, x => x.Sum);

    private async Task RecalcAsync(Invoice inv, InvInput input, CancellationToken ct)
    {
        if (inv.Lines.Count > 0) { _db.Set<InvoiceLine>().RemoveRange(inv.Lines); inv.Lines.Clear(); }
        decimal period = 0, priorTotal = 0;
        foreach (var l in input.Lines ?? new())
        {
            var sv = Math.Max(0, l.ScheduledValue);
            var pct = Math.Clamp(l.PercentComplete, 0, 100);
            // Cumulative-value billing (Schedule of Values): bill the difference between the cumulative earned
            // value (ScheduledValue × %complete) and what prior APPROVED invoices already billed for this line.
            // Self-correcting when the scheduled value changes between periods, and NEVER trusts a client-supplied
            // "previously billed" — the prior figure is always derived server-side (anti-double-billing).
            var alreadyBilled = await AlreadyBilledAsync(inv, l, ct);
            var thisPeriod = Math.Max(0, sv * pct / 100m - alreadyBilled);
            var prevPct = sv > 0 ? Math.Min(100m, Math.Round(alreadyBilled / sv * 100m, 2)) : 0;
            inv.Lines.Add(new InvoiceLine { CostCodeId = l.CostCodeId, Description = l.Description?.Trim() ?? "", ScheduledValue = sv, PreviousPct = prevPct, PercentComplete = pct, AmountThisPeriod = thisPeriod });
            period += thisPeriod; priorTotal += alreadyBilled;
        }
        inv.PreviouslyBilled = priorTotal;                 // stable prior-billing figure (was never populated)
        inv.RetentionPct = input.RetentionPct;
        inv.ThisPeriodBilled = period;
        inv.SubTotal = period;
        inv.RetentionAmount = period * input.RetentionPct / 100m;
        inv.Vat = period * input.VatPct / 100m;
        inv.GrandTotal = inv.SubTotal + inv.Vat;
        // Advance recovery — either auto-computed from each outstanding advance's own recovery %, or the explicit
        // figure the user typed. Auto mode draws each advance down by (this-period-billed × its RecoveryPct),
        // capped at what that advance still has outstanding. Never let recovery push the net payable negative.
        decimal advance;
        if (input.AutoAdvanceRecovery)
        {
            advance = 0m;
            foreach (var a in await _db.Set<AdvancePayment>().Where(a => a.ProjectId == inv.ProjectId && a.Status == DocumentStatus.Approved).ToListAsync(ct))
            {
                var outstanding = Math.Max(0, a.Amount - a.RecoveredToDate);
                if (outstanding <= 0) continue;
                advance += Math.Min(outstanding, period * Math.Clamp(a.RecoveryPct, 0, 100) / 100m);
            }
        }
        else advance = Math.Max(0, input.AdvanceRecoveredThisPeriod);
        inv.AdvanceRecoveredThisPeriod = Math.Min(advance, Math.Max(0, inv.GrandTotal - inv.RetentionAmount));
        inv.NetPayable = inv.GrandTotal - inv.RetentionAmount - inv.AdvanceRecoveredThisPeriod;
    }

    /// <summary>Cumulative amount already billed on prior APPROVED invoices for this SOV line — keyed by cost code,
    /// or (for non-cost-coded lines) by description — for this project, excluding the current invoice. This is the
    /// anti-double-billing floor; it can never be set from client input.</summary>
    private async Task<decimal> AlreadyBilledAsync(Invoice inv, LineInput l, CancellationToken ct)
    {
        var q = _db.Set<InvoiceLine>().Where(x => x.InvoiceId != inv.Id
            && _db.Set<Invoice>().Any(iv => iv.Id == x.InvoiceId && iv.ProjectId == inv.ProjectId && iv.Status == DocumentStatus.Approved));
        if (l.CostCodeId is { } cc) q = q.Where(x => x.CostCodeId == cc);
        else { var d = l.Description == null ? "" : l.Description.Trim(); q = q.Where(x => x.CostCodeId == null && x.Description == d); }
        return await q.Select(x => (decimal?)x.AmountThisPeriod).SumAsync(ct) ?? 0;
    }

    /// <summary>True when the project already has an APPROVED Final invoice (other than <paramref name="excludeInvoiceId"/>) —
    /// i.e. billing is closed. A Final invoice makes the project fully-billed; further invoices are blocked until it's reversed.</summary>
    private Task<bool> FinalizedAsync(long projectId, long excludeInvoiceId, CancellationToken ct) =>
        _db.Set<Invoice>().AnyAsync(i => i.ProjectId == projectId && i.Id != excludeInvoiceId && i.BillingType == BillingType.Final && i.Status == DocumentStatus.Approved, ct);

    [HttpGet, HasPermission("Billing.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] long? clientId, [FromQuery] string? status,
        [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(i => i.ProjectId == projectId);
        if (clientId.HasValue) query = query.Where(i => i.ClientId == clientId);
        if (createdById.HasValue) query = query.Where(i => i.CreatedById == createdById);
        if (Enum.TryParse<DocumentStatus>(status, true, out var st)) query = query.Where(i => i.Status == st);
        if (from.HasValue) query = query.Where(i => i.InvoiceDate >= from.Value);
        if (to.HasValue) query = query.Where(i => i.InvoiceDate < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => __ids.Contains(x.ProjectId)); }
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(i => i.InvoiceNo.Contains(q));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(i => i.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var paidById = await PaidByInvoiceAsync(rows.Select(r => r.Id).ToList(), ct);
        return Ok(new { data = rows.Select(r => Map(r, paidById.GetValueOrDefault(r.Id))), page, pageSize, total });
    }

    [HttpPost, HasPermission("Billing.Create")]
    public async Task<IActionResult> Create([FromBody] InvInput input, CancellationToken ct)
    {
        var project = await _db.Set<Project>().FirstOrDefaultAsync(p => p.Id == input.ProjectId, ct);
        if (project is null) return BadRequest(new ProblemDetails { Title = "Select a valid project" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(project.Id)) return NotFound();
        if (input.BillingType is null) return BadRequest(new ProblemDetails { Title = "Select a billing type (Advance, Progress, or Final)" });
        if (InputGuards.First(InputGuards.Pct("Retention %", input.RetentionPct), InputGuards.Pct("VAT %", input.VatPct), InputGuards.NonNeg("Advance recovered", input.AdvanceRecoveredThisPeriod)) is { } verr) return BadRequest(new ProblemDetails { Title = verr });
        if (await FinalizedAsync(project.Id, 0, ct)) return BadRequest(new ProblemDetails { Title = "This project has been finalized — a Final invoice was already approved. Reverse that Final invoice to bill more." });
        var inv = new Invoice { InvoiceNo = await _numbers.NextAsync("INVOICE", null, ct), ProjectId = project.Id, ClientId = project.ClientId, BillingType = input.BillingType.Value, InvoiceDate = input.InvoiceDate is { } d && d != default ? d : DateTime.UtcNow, Status = DocumentStatus.Draft };
        await RecalcAsync(inv, input, ct);
        _db.Set<Invoice>().Add(inv); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == inv.Id, ct)));
    }

    /// <summary>Enter-once: draft a progress invoice with one SOV line per budget cost code.</summary>
    [HttpPost("from-budget/{projectId:long}"), HasPermission("Billing.Create")]
    public async Task<IActionResult> FromBudget(long projectId, CancellationToken ct)
    {
        var project = await _db.Set<Project>().FirstOrDefaultAsync(p => p.Id == projectId, ct);
        if (project is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(project.Id)) return NotFound();
        var budget = await _db.Set<Budget>().Include(b => b.Lines).ThenInclude(l => l.CostCode).Where(b => b.ProjectId == projectId && b.IsActive).OrderByDescending(b => b.Revision).FirstOrDefaultAsync(ct);
        if (budget is null || budget.Lines.Count == 0) return BadRequest(new ProblemDetails { Title = "Generate the budget first" });
        var input = new InvInput(projectId, BillingType.Progress, DateTime.UtcNow, project.RetentionPct, 0, 0,
            budget.Lines.Select(l => new LineInput(l.CostCodeId, l.CostCode == null ? "" : l.CostCode.Name, l.RevisedAmount, 0, 0)).ToList());
        return await Create(input, ct);
    }

    /// <summary>Enter-once: build a progress-invoice template from the project's APPROVED quotation — one Schedule-of-Values
    /// line per quotation line (its description + amount as the contract/scheduled value), with the % already billed on
    /// prior approved invoices pre-filled. Read-only: no invoice is created; the SPA opens a fresh form pre-populated so
    /// the user only enters this period's % complete.</summary>
    [HttpGet("from-quotation/{projectId:long}"), HasPermission("Billing.Create")]
    public async Task<IActionResult> FromQuotation(long projectId, CancellationToken ct)
    {
        var project = await _db.Set<Project>().FirstOrDefaultAsync(p => p.Id == projectId, ct);
        if (project is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(project.Id)) return NotFound();
        var quotation = project.SourceQuotationId is { } sq
            ? await _db.Set<Quotation>().Include(q => q.Lines).FirstOrDefaultAsync(q => q.Id == sq, ct)
            : null;
        if (quotation is null || quotation.Lines.Count == 0)
            return BadRequest(new ProblemDetails { Title = "This project has no approved quotation to bill from — add the schedule of values manually below." });
        var lines = new List<QtnLine>();
        foreach (var l in quotation.Lines.OrderBy(l => l.Id))
        {
            var desc = l.Description?.Trim() ?? "";
            var sv = l.Amount;
            var already = await AlreadyBilledByDescriptionAsync(projectId, desc, ct);
            var prevPct = sv > 0 ? Math.Min(100m, Math.Round(already / sv * 100m, 2)) : 0;
            lines.Add(new QtnLine(desc, sv, prevPct));
        }
        return Ok(new QtnTemplate(projectId, project.RetentionPct, quotation.VatPct, lines));
    }

    /// <summary>Amount already billed on prior APPROVED invoices for a non-cost-coded line (matched by description) on this project.</summary>
    private async Task<decimal> AlreadyBilledByDescriptionAsync(long projectId, string description, CancellationToken ct) =>
        await _db.Set<InvoiceLine>()
            .Where(x => x.Description == description
                && _db.Set<Invoice>().Any(iv => iv.Id == x.InvoiceId && iv.ProjectId == projectId && iv.Status == DocumentStatus.Approved))
            .Select(x => (decimal?)x.AmountThisPeriod).SumAsync(ct) ?? 0;

    [HttpPut("{id:long}"), HasPermission("Billing.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] InvInput input, CancellationToken ct)
    {
        var inv = await _db.Set<Invoice>().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (inv is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(inv.ProjectId)) return NotFound();
        if (inv.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = "Only a draft or returned invoice can be edited" });
        if (await _db.Set<Payment>().AnyAsync(p => p.InvoiceId == id, ct)) return BadRequest(new ProblemDetails { Title = "This invoice already has payments recorded and cannot be edited" });
        if (input.BillingType is null) return BadRequest(new ProblemDetails { Title = "Select a billing type (Advance, Progress, or Final)" });
        if (InputGuards.First(InputGuards.Pct("Retention %", input.RetentionPct), InputGuards.Pct("VAT %", input.VatPct), InputGuards.NonNeg("Advance recovered", input.AdvanceRecoveredThisPeriod)) is { } verr) return BadRequest(new ProblemDetails { Title = verr });
        inv.BillingType = input.BillingType.Value;
        await RecalcAsync(inv, input, ct);
        Concurrency.Stamp(_db, inv, input.RowVersion);   // stale edit → 409 via DbExceptionMiddleware
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Billing.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var inv = await _db.Set<Invoice>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (inv is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(inv.ProjectId)) return NotFound();
        if (inv.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "An approved invoice cannot be deleted" });
        _db.Set<Invoice>().Remove(inv); await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    // ── Workflow — routed through the central approval engine (matrix + SoD + Super-Admin bypass). ──
    [HttpPost("{id:long}/submit"), HasPermission("Billing.Edit")]
    public async Task<IActionResult> Submit(long id, CancellationToken ct)
    {
        var inv = await _db.Set<Invoice>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (inv is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(inv.ProjectId)) return NotFound();
        if (inv.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = $"Cannot submit a {inv.Status} invoice" });
        if (await FinalizedAsync(inv.ProjectId, inv.Id, ct)) return BadRequest(new ProblemDetails { Title = "This project has been finalized — a Final invoice was already approved. Reverse that Final invoice to bill more." });
        // Over-billing guard: cumulative progress billing (approved + in-pipeline, pre-VAT) can't exceed the revised
        // contract value. Advance invoices are excluded (they're a prepayment, recovered later, not progress billing).
        if (inv.BillingType != BillingType.Advance)
        {
            var proj = await _db.Set<Project>().AsNoTracking().Where(p => p.Id == inv.ProjectId).Select(p => new { p.ContractValue, p.RevisedContractValue }).FirstOrDefaultAsync(ct);
            var contract = proj is null ? 0 : (proj.RevisedContractValue == 0 ? proj.ContractValue : proj.RevisedContractValue);
            if (contract > 0)
            {
                var priorBilled = await _db.Set<Invoice>()
                    .Where(x => x.ProjectId == inv.ProjectId && x.Id != inv.Id && x.BillingType != BillingType.Advance
                        && (x.Status == DocumentStatus.Approved || x.Status == DocumentStatus.Submitted || x.Status == DocumentStatus.UnderReview))
                    .SumAsync(x => (decimal?)x.SubTotal, ct) ?? 0;
                if (priorBilled + inv.SubTotal > contract + 0.001m)
                    return BadRequest(new ProblemDetails { Title = $"This would bill {(priorBilled + inv.SubTotal):0.###} KD against a contract of {contract:0.###} KD. Reduce the invoice, or raise an approved change order to increase the contract first." });
            }
        }
        // Validate advance recovery is feasible before the invoice enters approval (the drawdown happens on finalize).
        // Check against the TOTAL outstanding across ALL of the project's advances (not just the first), and ensure
        // the recovery can't push the net payable negative.
        if (inv.AdvanceRecoveredThisPeriod > 0)
        {
            var totalOutstanding = (await _db.Set<AdvancePayment>().Where(a => a.ProjectId == inv.ProjectId && a.Status == DocumentStatus.Approved)
                .Select(a => a.Amount - a.RecoveredToDate).ToListAsync(ct)).Where(x => x > 0).Sum();
            if (totalOutstanding <= 0) return BadRequest(new ProblemDetails { Title = "No outstanding client advance to recover against" });
            if (inv.AdvanceRecoveredThisPeriod > totalOutstanding + 0.001m) return BadRequest(new ProblemDetails { Title = $"Advance recovery exceeds the outstanding advance ({totalOutstanding:0.###} KD)" });
            if (inv.AdvanceRecoveredThisPeriod > inv.GrandTotal - inv.RetentionAmount + 0.001m) return BadRequest(new ProblemDetails { Title = "Advance recovery cannot exceed the billable amount (the net payable would be negative)" });
        }
        inv.Status = DocumentStatus.Submitted; await _db.SaveChangesAsync(ct);
        await _approvals.RouteAsync(DocTypes.Invoice, inv.Id, inv.ProjectId, inv.GrandTotal, _current.UserId ?? inv.CreatedById ?? 0, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/approve"), HasPermission("Billing.Approve")]
    public async Task<IActionResult> Approve(long id, CancellationToken ct)
    {
        var inv = await _db.Set<Invoice>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (inv is null) return NotFound();
        if (inv.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted invoice can be approved" });
        var req = await _approvals.FindOpenAsync(DocTypes.Invoice, id, ct);
        if (req is not null)
        {
            var r = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Approve, null, null, ct);
            if (!r.Success) return StatusCode(r.Status, new ProblemDetails { Title = r.Error, Status = r.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(inv.ProjectId)) return NotFound();
        if (Sod.BlocksSelfApproval(_current, inv.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot approve an invoice you created", Status = 403 });
        await _finalizer.FinalizeAsync(DocTypes.Invoice, id, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/reject"), HasPermission("Billing.Approve")]
    public async Task<IActionResult> Reject(long id, CancellationToken ct)
    {
        var inv = await _db.Set<Invoice>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (inv is null) return NotFound();
        if (inv.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted invoice can be rejected" });
        var req = await _approvals.FindOpenAsync(DocTypes.Invoice, id, ct);
        if (req is not null)
        {
            var rr = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Reject, null, null, ct);
            if (!rr.Success) return StatusCode(rr.Status, new ProblemDetails { Title = rr.Error, Status = rr.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(inv.ProjectId)) return NotFound();
        inv.Status = DocumentStatus.Rejected; await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    /// <summary>
    /// Super-Admin only: reverse an accidental invoice approval back to Draft so it can be corrected and
    /// re-submitted. Allowed ONLY when the invoice is downstream-clean: no payments recorded against it, it is the
    /// project's LATEST approved invoice (so the cumulative-billing floor of later invoices stays consistent), and
    /// reversing won't drop the retention still held below what has already been released. Any advance this invoice
    /// recovered is returned to the advance(s) it drew from (LIFO unwind — exact for the latest approved invoice).
    /// </summary>
    [HttpPost("{id:long}/reverse-approval"), HasPermission("Billing.Approve")]
    public async Task<IActionResult> ReverseApproval(long id, CancellationToken ct)
    {
        if (!_current.IsSuperAdmin)
            return StatusCode(403, new ProblemDetails { Status = 403, Title = "Only a Super Admin can reverse an approval" });

        var inv = await _db.Set<Invoice>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (inv is null) return NotFound();
        if (inv.Status != DocumentStatus.Approved)
            return BadRequest(new ProblemDetails { Title = $"Only an approved invoice can be reversed (this one is {inv.Status})" });

        var blockers = new List<string>();
        if (await _db.Set<Payment>().AnyAsync(p => p.InvoiceId == id, ct)) blockers.Add("payments have been recorded against it");
        if (await _db.Set<Invoice>().AnyAsync(x => x.ProjectId == inv.ProjectId && x.Status == DocumentStatus.Approved && x.Id > inv.Id, ct))
            blockers.Add("a later approved invoice on this project depends on it");
        if (inv.RetentionAmount > 0)
        {
            var withheld = await _db.Set<Invoice>().Where(x => x.ProjectId == inv.ProjectId && x.Status == DocumentStatus.Approved).SumAsync(x => (decimal?)x.RetentionAmount, ct) ?? 0;
            var released = await _db.Set<RetentionRelease>().Where(x => x.ProjectId == inv.ProjectId && x.Status == DocumentStatus.Approved).SumAsync(x => (decimal?)x.Amount, ct) ?? 0;
            if (released > withheld - inv.RetentionAmount + 0.001m) blockers.Add("retention already released on this project relies on it");
        }
        if (blockers.Count > 0)
            return StatusCode(409, new ProblemDetails { Status = 409, Title = $"Cannot reverse {inv.InvoiceNo} — {string.Join("; ", blockers)}. Reversal only undoes an accidental approval before any downstream activity." });

        // Return any advance this invoice recovered to the advance(s) it drew from (unwind the FIFO drawdown in LIFO
        // order — exact because this is the project's latest approved invoice).
        if (inv.AdvanceRecoveredThisPeriod > 0)
        {
            var remaining = inv.AdvanceRecoveredThisPeriod;
            foreach (var adv in await _db.Set<AdvancePayment>().Where(a => a.ProjectId == inv.ProjectId && a.Status == DocumentStatus.Approved).OrderByDescending(a => a.Id).ToListAsync(ct))
            {
                if (remaining <= 0) break;
                var give = Math.Min(remaining, adv.RecoveredToDate);
                adv.RecoveredToDate -= give; remaining -= give;
            }
        }

        inv.Status = DocumentStatus.Draft;
        foreach (var r in await _db.Set<ApprovalRequest>().Where(r => r.EntityType == DocTypes.Invoice && r.EntityId == id && r.Status == ApprovalRequestStatus.Approved).ToListAsync(ct))
            r.Status = ApprovalRequestStatus.Cancelled;
        _db.Set<AuditLog>().Add(new AuditLog
        {
            UserId = _current.UserId ?? 0, Module = "Invoices", Action = "ReverseApproval",
            EntityType = DocTypes.Invoice, EntityId = id.ToString(), WhenUtc = DateTime.UtcNow,
            AfterJson = JsonSerializer.Serialize(new { inv.InvoiceNo, reversedAdvanceRecovery = inv.AdvanceRecoveredThisPeriod }),
        });
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }
}
