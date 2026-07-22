using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// On approval a vendor invoice posts CostEntry rows (Actual) keyed to (Project, CostCode, CostType),
// with PoLineId so the committed amount is relieved in the cost ledger.
[ApiController]
[Route("api/v1/vendor-invoices")]
public class VendorInvoicesController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly IDateTimeProvider _clock;
    private readonly ICurrentUser _current;
    private readonly IApprovalEngine _approvals;
    private readonly IApprovalFinalizer _finalizer;
    private readonly IProjectScope _scope;
    public VendorInvoicesController(IAppDbContext db, INumberGenerator numbers, IDateTimeProvider clock, ICurrentUser current, IApprovalEngine approvals, IApprovalFinalizer finalizer, IProjectScope scope)
    { _db = db; _numbers = numbers; _clock = clock; _current = current; _approvals = approvals; _finalizer = finalizer; _scope = scope; }

    public record LineDto(long Id, long? PoLineId, string Description, decimal Quantity, decimal UnitPrice, decimal Amount, long CostCodeId, string? CostCodeName, CostType CostType);
    public record LineInput(long? PoLineId, string Description, decimal Quantity, decimal UnitPrice, long CostCodeId, CostType CostType);
    public record InvDto(long Id, string VendorInvNo, long PurchaseOrderId, string? PoNo, long VendorId, string? VendorName, long ProjectId, string? ProjectName,
        DateTime InvoiceDate, decimal Amount, decimal Vat, decimal Total, DocumentStatus Status, List<LineDto> Lines, string? RowVersion);
    public record InvInput(long PurchaseOrderId, long? GoodsReceiptId, DateTime InvoiceDate, decimal VatPct, List<LineInput> Lines, string? RowVersion = null);

    private IQueryable<VendorInvoice> Q() => _db.Set<VendorInvoice>().Include(v => v.PurchaseOrder).Include(v => v.Vendor).Include(v => v.Project).Include(v => v.Lines).ThenInclude(l => l.CostCode);
    private static InvDto Map(VendorInvoice v) => new(v.Id, v.VendorInvNo, v.PurchaseOrderId, v.PurchaseOrder?.PoNo, v.VendorId, v.Vendor?.Name, v.ProjectId, v.Project?.Name,
        v.InvoiceDate, v.Amount, v.Vat, v.Total, v.Status,
        v.Lines.Select(l => new LineDto(l.Id, l.PoLineId, l.Description, l.Quantity, l.UnitPrice, l.Amount, l.CostCodeId, l.CostCode == null ? null : l.CostCode.Code + " · " + l.CostCode.Name, l.CostType)).ToList(), Concurrency.Token(v));

    private void Recalc(VendorInvoice v, List<LineInput> lines, decimal vatPct)
    {
        if (v.Lines.Count > 0) { _db.Set<VendorInvoiceLine>().RemoveRange(v.Lines); v.Lines.Clear(); }
        foreach (var l in lines ?? new())
            v.Lines.Add(new VendorInvoiceLine { PoLineId = l.PoLineId, Description = l.Description?.Trim() ?? "", Quantity = l.Quantity, UnitPrice = l.UnitPrice, Amount = l.Quantity * l.UnitPrice, CostCodeId = l.CostCodeId, CostType = l.CostType });
        v.Amount = v.Lines.Sum(l => l.Amount);
        v.Vat = v.Amount * vatPct / 100m;
        v.Total = v.Amount + v.Vat;
    }

    /// <summary>3-way match + input validation for a vendor invoice against its PO. Returns the first error, or null.
    /// Prior-billed quantities/amounts are fetched in ONE grouped query (no N+1), and each PO-linked line is capped by
    /// both quantity AND amount and must carry the SAME cost code/type as its PO line (so commitment relief is correct).
    /// A line with no PoLineId is an off-PO extra (allowed, but it gets no commitment relief).</summary>
    private async Task<string?> MatchErrorAsync(PurchaseOrder po, List<LineInput>? lines, decimal vatPct, long? excludeInvoiceId, CancellationToken ct)
    {
        lines ??= new();
        if (InputGuards.First(InputGuards.Pct("VAT %", vatPct)) is { } ve) return ve;
        foreach (var l in lines)
            if (InputGuards.First(InputGuards.NonNeg("Quantity", l.Quantity), InputGuards.NonNeg("Unit price", l.UnitPrice)) is { } le) return le;

        var poLineIds = lines.Where(x => x.PoLineId != null).Select(x => x.PoLineId!.Value).Distinct().ToList();
        var prior = poLineIds.Count == 0 ? new() : await _db.Set<VendorInvoiceLine>()
            .Where(x => x.PoLineId != null && poLineIds.Contains(x.PoLineId.Value) && x.VendorInvoiceId != excludeInvoiceId
                && _db.Set<VendorInvoice>().Any(v => v.Id == x.VendorInvoiceId && (v.Status == DocumentStatus.Approved || v.Status == DocumentStatus.Submitted || v.Status == DocumentStatus.UnderReview)))
            .GroupBy(x => x.PoLineId!.Value)
            .Select(g => new { PoLineId = g.Key, Qty = g.Sum(x => x.Quantity), Amt = g.Sum(x => x.Amount) })
            .ToDictionaryAsync(g => g.PoLineId, g => new { g.Qty, g.Amt }, ct);

        // ── REAL 3-way match (Phase 3): a GOODS invoice line can only bill quantity that was actually RECEIVED
        //    (Σ accepted qty on APPROVED GRNs for that PO line). Services/subcontract commitments stay 2-way
        //    (no physical receipt exists). Policy switch: AppSetting Procurement.RequireGrnMatch = Off disables. ──
        var grnMatchOn = !string.Equals(
            await _db.Set<AppSetting>().Where(s => s.Key == "Procurement.RequireGrnMatch").Select(s => s.Value).FirstOrDefaultAsync(ct),
            "Off", StringComparison.OrdinalIgnoreCase);
        var receivedByLine = new Dictionary<long, decimal>();
        if (grnMatchOn && po.CommitmentType == CommitmentType.PurchaseOrder && poLineIds.Count > 0)
            receivedByLine = await _db.Set<GrnLine>()
                .Where(g => poLineIds.Contains(g.PoLineId)
                    && _db.Set<GoodsReceipt>().Any(r => r.Id == g.GoodsReceiptId && r.Status == DocumentStatus.Approved))
                .GroupBy(g => g.PoLineId)
                .Select(g => new { PoLineId = g.Key, Qty = g.Sum(x => x.QtyAccepted) })
                .ToDictionaryAsync(g => g.PoLineId, g => g.Qty, ct);

        // Accumulate WITHIN this request too, so two lines pointing at the same PO line can't each pass against the
        // same DB-only prior total (duplicate-line 3-way-match bypass).
        var seenQty = new Dictionary<long, decimal>();
        var seenAmt = new Dictionary<long, decimal>();
        foreach (var l in lines.Where(x => x.PoLineId != null))
        {
            var poLine = po.Lines.FirstOrDefault(x => x.Id == l.PoLineId);
            if (poLine is null) return "An invoice line references an invalid PO line.";
            if (l.CostCodeId != poLine.CostCodeId || l.CostType != poLine.CostType)
                return "An invoice line's cost code/type must match the PO line it bills against (so the commitment is relieved on the right code).";
            var pq = prior.GetValueOrDefault(l.PoLineId!.Value);
            var priorQty = (pq?.Qty ?? 0) + seenQty.GetValueOrDefault(l.PoLineId!.Value);
            var priorAmt = (pq?.Amt ?? 0) + seenAmt.GetValueOrDefault(l.PoLineId!.Value);
            if (priorQty + l.Quantity > poLine.Quantity + 0.001m)
                return $"Over-billing (qty): PO line ordered {poLine.Quantity:0.###}, already invoiced {priorQty:0.###}, invoicing {l.Quantity:0.###}.";
            if (priorAmt + l.Quantity * l.UnitPrice > poLine.Amount + 0.001m)
                return $"Over-billing (amount): PO line is {poLine.Amount:0.###} KD, already invoiced {priorAmt:0.###}, this line {l.Quantity * l.UnitPrice:0.###}.";
            if (grnMatchOn && po.CommitmentType == CommitmentType.PurchaseOrder)
            {
                var received = receivedByLine.GetValueOrDefault(l.PoLineId!.Value);
                if (priorQty + l.Quantity > received + 0.001m)
                    return $"3-way match: only {received:0.###} received (accepted) for this PO line — already invoiced {priorQty:0.###}, invoicing {l.Quantity:0.###}. Record and approve the goods receipt first.";
            }
            seenQty[l.PoLineId!.Value] = seenQty.GetValueOrDefault(l.PoLineId!.Value) + l.Quantity;
            seenAmt[l.PoLineId!.Value] = seenAmt.GetValueOrDefault(l.PoLineId!.Value) + l.Quantity * l.UnitPrice;
        }
        return null;
    }

    [HttpGet, HasPermission("Procurement.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] string? status, [FromQuery] long? createdById,
        [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(v => v.ProjectId == projectId);
        if (createdById.HasValue) query = query.Where(v => v.CreatedById == createdById);
        if (Enum.TryParse<DocumentStatus>(status, true, out var st)) query = query.Where(v => v.Status == st);
        if (from.HasValue) query = query.Where(v => v.InvoiceDate >= from.Value);
        if (to.HasValue) query = query.Where(v => v.InvoiceDate < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => __ids.Contains(x.ProjectId)); }
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(v => v.VendorInvNo.Contains(q));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(v => v.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpPost, HasPermission("Procurement.Create")]
    public async Task<IActionResult> Create([FromBody] InvInput input, CancellationToken ct)
    {
        var po = await _db.Set<PurchaseOrder>().Include(p => p.Lines).FirstOrDefaultAsync(p => p.Id == input.PurchaseOrderId, ct);
        if (po is null) return BadRequest(new ProblemDetails { Title = "Select a valid purchase order" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(po.ProjectId)) return NotFound();
        if (po.Status != DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = $"You can only invoice against an APPROVED purchase order (this PO is {po.Status}). Get the PO approved first." });
        if (await MatchErrorAsync(po, input.Lines, input.VatPct, null, ct) is { } merr) return BadRequest(new ProblemDetails { Title = merr });
        var v = new VendorInvoice { VendorInvNo = await _numbers.NextAsync("VENDORINVOICE", null, ct), PurchaseOrderId = po.Id, GoodsReceiptId = input.GoodsReceiptId, VendorId = po.VendorId, ProjectId = po.ProjectId, InvoiceDate = input.InvoiceDate == default ? _clock.UtcNow : input.InvoiceDate, Status = DocumentStatus.Draft };
        Recalc(v, input.Lines, input.VatPct);
        _db.Set<VendorInvoice>().Add(v); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == v.Id, ct)));
    }

    /// <summary>Enter-once: draft an invoice from a PO, copying its lines.</summary>
    [HttpPost("from-po/{poId:long}"), HasPermission("Procurement.Create")]
    public async Task<IActionResult> FromPo(long poId, CancellationToken ct)
    {
        var po = await _db.Set<PurchaseOrder>().Include(p => p.Lines).FirstOrDefaultAsync(p => p.Id == poId, ct);
        if (po is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(po.ProjectId)) return NotFound();
        if (po.Status != DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = $"You can only invoice against an APPROVED purchase order (this PO is {po.Status})." });
        // Only invoice the quantity not yet invoiced on each PO line (3-way match). One grouped query, no N+1.
        var poLineIds = po.Lines.Select(x => x.Id).ToList();
        var priorByLine = await _db.Set<VendorInvoiceLine>()
            .Where(x => x.PoLineId != null && poLineIds.Contains(x.PoLineId.Value)
                && _db.Set<VendorInvoice>().Any(v => v.Id == x.VendorInvoiceId && (v.Status == DocumentStatus.Approved || v.Status == DocumentStatus.Submitted || v.Status == DocumentStatus.UnderReview)))
            .GroupBy(x => x.PoLineId!.Value).Select(g => new { PoLineId = g.Key, Qty = g.Sum(x => x.Quantity) })
            .ToDictionaryAsync(g => g.PoLineId, g => g.Qty, ct);
        var lines = new List<LineInput>();
        foreach (var l in po.Lines.OrderBy(x => x.Id))
        {
            var remaining = l.Quantity - priorByLine.GetValueOrDefault(l.Id);
            if (remaining > 0) lines.Add(new LineInput(l.Id, l.Description, remaining, l.UnitPrice, l.CostCodeId, l.CostType));
        }
        if (lines.Count == 0) return BadRequest(new ProblemDetails { Title = "This purchase order is already fully invoiced" });

        var v = new VendorInvoice { VendorInvNo = await _numbers.NextAsync("VENDORINVOICE", null, ct), PurchaseOrderId = po.Id, VendorId = po.VendorId, ProjectId = po.ProjectId, InvoiceDate = _clock.UtcNow, Status = DocumentStatus.Draft };
        Recalc(v, lines, 0);
        _db.Set<VendorInvoice>().Add(v); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == v.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Procurement.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] InvInput input, CancellationToken ct)
    {
        var v = await _db.Set<VendorInvoice>().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(v.ProjectId)) return NotFound();
        if (v.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = "Only a draft or returned invoice can be edited — a submitted invoice is locked while it awaits approval (maker-checker)" });
        var po = await _db.Set<PurchaseOrder>().Include(p => p.Lines).FirstOrDefaultAsync(p => p.Id == v.PurchaseOrderId, ct);
        if (po is not null && await MatchErrorAsync(po, input.Lines, input.VatPct, v.Id, ct) is { } merr) return BadRequest(new ProblemDetails { Title = merr });
        Recalc(v, input.Lines, input.VatPct);
        Concurrency.Stamp(_db, v, input.RowVersion);   // stale edit → 409 via DbExceptionMiddleware
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Procurement.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var v = await _db.Set<VendorInvoice>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(v.ProjectId)) return NotFound();
        if (v.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "An approved invoice cannot be deleted" });
        _db.Set<VendorInvoice>().Remove(v); await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("{id:long}/submit"), HasPermission("Procurement.Edit")]
    public async Task<IActionResult> Submit(long id, CancellationToken ct)
    {
        var v = await _db.Set<VendorInvoice>().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(v.ProjectId)) return NotFound();
        if (v.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = $"Cannot submit a {v.Status} invoice" });
        // Re-run the 3-way match at SUBMIT (Phase 3): drafts don't reserve quantity, so two drafts could each
        // pass at create time — the caps must hold at the moment the invoice actually enters the workflow.
        var poNow = await _db.Set<PurchaseOrder>().Include(p => p.Lines).AsNoTracking().FirstOrDefaultAsync(p => p.Id == v.PurchaseOrderId, ct);
        if (poNow is null) return BadRequest(new ProblemDetails { Title = "The invoice's purchase order no longer exists" });
        var asInputs = v.Lines.Select(l => new LineInput(l.PoLineId, l.Description, l.Quantity, l.UnitPrice, l.CostCodeId, l.CostType)).ToList();
        if (await MatchErrorAsync(poNow, asInputs, 0, excludeInvoiceId: v.Id, ct) is { } matchErr)
            return BadRequest(new ProblemDetails { Title = matchErr });
        // Off-PO extras share the PO's direct-purchase ceiling: lines without a PO line carry no requisition
        // trail, so together they may not exceed Procurement.DirectPoCeiling — bigger extras need their own
        // PO or change order (the same policy the PO itself passed at submit).
        var extras = v.Lines.Where(l => l.PoLineId == null).Sum(l => l.Amount);
        if (extras > 0)
        {
            var rawCeil = await _db.Set<AppSetting>().Where(s => s.Key == "Procurement.DirectPoCeiling").Select(s => s.Value).FirstOrDefaultAsync(ct);
            var ceil = decimal.TryParse(rawCeil, out var cv) ? cv : 1000m;
            if (ceil > 0 && extras > ceil)
                return BadRequest(new ProblemDetails { Title = $"The off-PO extra lines on this invoice total {extras:0.###} KD, above the direct-purchase limit of {ceil:0.###} KD — raise a purchase order or change order for the extra work instead." });
        }
        v.Status = DocumentStatus.Submitted; await _db.SaveChangesAsync(ct);
        await _approvals.RouteAsync(DocTypes.VendorInvoice, v.Id, v.ProjectId, v.Total, _current.UserId ?? v.CreatedById ?? 0, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/reject"), HasPermission("Procurement.Approve")]
    public async Task<IActionResult> Reject(long id, CancellationToken ct)
    {
        var v = await _db.Set<VendorInvoice>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return NotFound();
        if (v.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted invoice can be rejected" });
        var req = await _approvals.FindOpenAsync(DocTypes.VendorInvoice, id, ct);
        if (req is not null)
        {
            var rr = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Reject, null, null, ct);
            if (!rr.Success) return StatusCode(rr.Status, new ProblemDetails { Title = rr.Error, Status = rr.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(v.ProjectId)) return NotFound();
        v.Status = DocumentStatus.Rejected; await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    /// <summary>Approve → post Actual cost entries (idempotent) keyed to the spine, with commitment relief.</summary>
    [HttpPost("{id:long}/approve"), HasPermission("Procurement.Approve")]
    public async Task<IActionResult> Approve(long id, CancellationToken ct)
    {
        var v = await _db.Set<VendorInvoice>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return NotFound();
        if (v.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted invoice can be approved" });
        var req = await _approvals.FindOpenAsync(DocTypes.VendorInvoice, id, ct);
        if (req is not null)
        {
            var r = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Approve, null, null, ct);
            if (!r.Success) return StatusCode(r.Status, new ProblemDetails { Title = r.Error, Status = r.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(v.ProjectId)) return NotFound();
        if (Sod.BlocksSelfApproval(_current, v.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot approve a vendor invoice you created", Status = 403 });
        // Cost-Center budget gate for OFF-PO lines (PO-backed lines were gated at commitment + capped by the match).
        if (await _finalizer.PreApproveErrorAsync(DocTypes.VendorInvoice, id, _current.IsSuperAdmin, ct) is { } gateErr)
            return Conflict(new ProblemDetails { Title = gateErr, Status = 409 });
        await _finalizer.FinalizeAsync(DocTypes.VendorInvoice, id, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    public record VoidInput(string? Reason);

    /// <summary>Phase 5 — void an APPROVED vendor invoice: reverses ALL of its cost entries (negative
    /// reversals, append-only) and cancels the document. The PO's commitment reappears (relief drops) and
    /// the received quantities become invoiceable again. Blocked while any live vendor payment exists
    /// against it — reverse the payments first. SoD-blocked from the creator, reason mandatory.</summary>
    [HttpPost("{id:long}/void"), HasPermission("Procurement.Approve")]
    public async Task<IActionResult> Void(long id, [FromBody] VoidInput i, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(i?.Reason)) return BadRequest(new ProblemDetails { Title = "A reason is required to void a financial document" });
        var v = await _db.Set<VendorInvoice>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(v.ProjectId)) return NotFound();
        if (v.Status != DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = $"Only an approved vendor invoice can be voided (this one is {v.Status}) — drafts can simply be deleted." });
        if (Sod.BlocksSelfApproval(_current, v.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot void a vendor invoice you created (segregation of duties)", Status = 403 });
        var livePayments = await _db.Set<VendorPayment>().CountAsync(p => p.VendorInvoiceId == id
            && p.Status != DocumentStatus.Rejected && p.Status != DocumentStatus.Cancelled, ct);
        if (livePayments > 0)
            return StatusCode(409, new ProblemDetails { Status = 409, Title = $"Cannot void {v.VendorInvNo} — {livePayments} vendor payment(s) exist against it. Reject or reverse those first." });
        await CostReversal.ReverseAsync(_db, CostEntrySource.VendorInvoice, id, $"Vendor invoice {v.VendorInvNo} voided: {i!.Reason!.Trim()}", ct);
        v.Status = DocumentStatus.Cancelled;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }
}
