using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ───────────────────────── Vendor Payments ─────────────────────────
[ApiController]
[Route("api/v1/vendor-payments")]
public class VendorPaymentsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly IProjectScope _scope;
    private readonly ICurrentUser _current;
    private readonly IApprovalEngine _approvals;
    private readonly IApprovalFinalizer _finalizer;
    public VendorPaymentsController(IAppDbContext db, INumberGenerator numbers, IProjectScope scope, ICurrentUser current, IApprovalEngine approvals, IApprovalFinalizer finalizer)
    { _db = db; _numbers = numbers; _scope = scope; _current = current; _approvals = approvals; _finalizer = finalizer; }

    private async Task<long?> ProjectIdOfAsync(VendorPayment p, CancellationToken ct) =>
        await _db.Set<VendorInvoice>().Where(x => x.Id == p.VendorInvoiceId).Select(x => (long?)x.ProjectId).FirstOrDefaultAsync(ct);

    public record PayDto(long Id, string PaymentNo, long VendorInvoiceId, string? VendorInvNo, decimal Amount, string? Method, DateTime PaidDate, DocumentStatus Status);
    public record PayInput(long VendorInvoiceId, decimal Amount, string? Method, DateTime PaidDate);

    private IQueryable<VendorPayment> Q() => _db.Set<VendorPayment>().Include(p => p.VendorInvoice);
    private static PayDto Map(VendorPayment p) => new(p.Id, p.PaymentNo, p.VendorInvoiceId, p.VendorInvoice?.VendorInvNo, p.Amount, p.Method, p.PaidDate, p.Status);

    [HttpGet, HasPermission("Procurement.Read")]
    public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] long? projectId, [FromQuery] string? status,
        [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(p => p.PaymentNo.Contains(q));
        if (projectId.HasValue) query = query.Where(p => p.VendorInvoice!.ProjectId == projectId);
        if (createdById.HasValue) query = query.Where(p => p.CreatedById == createdById);
        if (Enum.TryParse<DocumentStatus>(status, true, out var st)) query = query.Where(p => p.Status == st);
        if (from.HasValue) query = query.Where(p => p.PaidDate >= from.Value);
        if (to.HasValue) query = query.Where(p => p.PaidDate < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(p => __ids.Contains(p.VendorInvoice!.ProjectId)); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(p => p.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    /// <summary>A vendor payment must be positive, target an APPROVED invoice, and not push the invoice's paid total
    /// past its amount (mirrors the client-payment cap). Excludes the payment being edited from the prior-paid sum.</summary>
    private async Task<string?> VendorPayGuardAsync(long vendorInvoiceId, decimal amount, long? excludeId, CancellationToken ct)
    {
        if (amount <= 0) return "Payment amount must be greater than zero.";
        var inv = await _db.Set<VendorInvoice>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == vendorInvoiceId, ct);
        if (inv is null) return "Select a valid vendor invoice.";
        if (inv.Status != DocumentStatus.Approved) return "The vendor invoice must be approved before a payment can be recorded against it.";
        var priorPaid = await _db.Set<VendorPayment>().Where(x => x.VendorInvoiceId == vendorInvoiceId && x.Status == DocumentStatus.Approved && (excludeId == null || x.Id != excludeId))
            .SumAsync(x => (decimal?)x.Amount, ct) ?? 0;
        var remaining = inv.Total - priorPaid;
        if (amount > remaining + 0.001m) return $"This payment exceeds the invoice balance — only {(remaining < 0 ? 0 : remaining):0.###} KD remaining.";
        return null;
    }

    [HttpPost, HasPermission("Procurement.Create")]
    public async Task<IActionResult> Create([FromBody] PayInput i, CancellationToken ct)
    {
        var inv = await _db.Set<VendorInvoice>().FirstOrDefaultAsync(x => x.Id == i.VendorInvoiceId, ct);
        if (inv is null) return BadRequest(new ProblemDetails { Title = "Select a valid vendor invoice" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(inv.ProjectId)) return NotFound();
        if (await VendorPayGuardAsync(i.VendorInvoiceId, i.Amount, null, ct) is { } gErr) return BadRequest(new ProblemDetails { Title = gErr });
        var p = new VendorPayment { PaymentNo = await _numbers.NextAsync("VENDORPAYMENT", null, ct), VendorInvoiceId = i.VendorInvoiceId, Amount = i.Amount, Method = i.Method?.Trim(), PaidDate = i.PaidDate == default ? DateTime.UtcNow : i.PaidDate, Status = DocumentStatus.Draft };
        _db.Set<VendorPayment>().Add(p); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == p.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Procurement.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] PayInput i, CancellationToken ct)
    {
        var p = await _db.Set<VendorPayment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (!_scope.IsAdmin)
        {
            var __ids = await _scope.VisibleProjectIdsAsync(ct);
            var __curProj = await _db.Set<VendorInvoice>().Where(x => x.Id == p.VendorInvoiceId).Select(x => (long?)x.ProjectId).FirstOrDefaultAsync(ct);
            if (__curProj is null || !__ids.Contains(__curProj.Value)) return NotFound();
            var __tgtProj = await _db.Set<VendorInvoice>().Where(x => x.Id == i.VendorInvoiceId).Select(x => (long?)x.ProjectId).FirstOrDefaultAsync(ct);
            if (__tgtProj is null || !__ids.Contains(__tgtProj.Value)) return NotFound();
        }
        if (p.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = "Only a draft or returned payment can be edited — a submitted one is locked while it awaits approval (maker-checker)" });
        if (await VendorPayGuardAsync(i.VendorInvoiceId, i.Amount, id, ct) is { } gErr) return BadRequest(new ProblemDetails { Title = gErr });
        p.VendorInvoiceId = i.VendorInvoiceId; p.Amount = i.Amount; p.Method = i.Method?.Trim(); p.PaidDate = i.PaidDate;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Procurement.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var p = await _db.Set<VendorPayment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        // A dual-approved money-out record can't be erased by a single actor (its own Update already blocks Approved).
        if (p.Status == DocumentStatus.Approved)
            return BadRequest(new ProblemDetails { Title = "An approved payment cannot be deleted — a super administrator must reverse it." });
        if (!_scope.IsAdmin)
        {
            var __ids = await _scope.VisibleProjectIdsAsync(ct);
            var __proj = await _db.Set<VendorInvoice>().Where(x => x.Id == p.VendorInvoiceId).Select(x => (long?)x.ProjectId).FirstOrDefaultAsync(ct);
            if (__proj is null || !__ids.Contains(__proj.Value)) return NotFound();
        }
        _db.Set<VendorPayment>().Remove(p); await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    // ── Workflow — routed through the engine with DUAL approval (Finance Manager → Admin) for money-out. ──
    [HttpPost("{id:long}/submit"), HasPermission("Procurement.Edit")]
    public async Task<IActionResult> Submit(long id, CancellationToken ct)
    {
        var p = await _db.Set<VendorPayment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        var projId = await ProjectIdOfAsync(p, ct);
        if (!_scope.IsAdmin && (projId is null || !(await _scope.VisibleProjectIdsAsync(ct)).Contains(projId.Value))) return NotFound();
        if (p.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = $"Cannot submit a {p.Status} payment" });
        p.Status = DocumentStatus.Submitted; await _db.SaveChangesAsync(ct);
        await _approvals.RouteAsync(DocTypes.VendorPayment, p.Id, projId, p.Amount, _current.UserId ?? p.CreatedById ?? 0, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/approve"), HasPermission("Procurement.Approve")]
    public async Task<IActionResult> Approve(long id, CancellationToken ct)
    {
        var p = await _db.Set<VendorPayment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (p.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted payment can be approved" });
        var req = await _approvals.FindOpenAsync(DocTypes.VendorPayment, id, ct);
        if (req is not null)
        {
            var r = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Approve, null, null, ct);
            if (!r.Success) return StatusCode(r.Status, new ProblemDetails { Title = r.Error, Status = r.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        var projId = await ProjectIdOfAsync(p, ct);
        if (!_scope.IsAdmin && (projId is null || !(await _scope.VisibleProjectIdsAsync(ct)).Contains(projId.Value))) return NotFound();
        if (Sod.BlocksSelfApproval(_current, p.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot approve a payment you created", Status = 403 });
        // Re-run the payment cap on the no-matrix fallback too (parity with PO/VendorInvoice) — otherwise two draft
        // payments each for the full invoice could both approve here and overpay the vendor.
        if (await _finalizer.PreApproveErrorAsync(DocTypes.VendorPayment, id, _current.IsSuperAdmin, ct) is { } capErr)
            return BadRequest(new ProblemDetails { Title = capErr });
        await _finalizer.FinalizeAsync(DocTypes.VendorPayment, id, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/reject"), HasPermission("Procurement.Approve")]
    public async Task<IActionResult> Reject(long id, CancellationToken ct)
    {
        var p = await _db.Set<VendorPayment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (p.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted payment can be rejected" });
        var req = await _approvals.FindOpenAsync(DocTypes.VendorPayment, id, ct);
        if (req is not null)
        {
            var rr = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Reject, null, null, ct);
            if (!rr.Success) return StatusCode(rr.Status, new ProblemDetails { Title = rr.Error, Status = rr.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        var projId = await ProjectIdOfAsync(p, ct);
        if (!_scope.IsAdmin && (projId is null || !(await _scope.VisibleProjectIdsAsync(ct)).Contains(projId.Value))) return NotFound();
        p.Status = DocumentStatus.Rejected; await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }
}

// ───────────────────────── Goods Receipts ─────────────────────────
[ApiController]
[Route("api/v1/goods-receipts")]
public class GoodsReceiptsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly IProjectScope _scope;
    private readonly ICurrentUser _current;
    public GoodsReceiptsController(IAppDbContext db, INumberGenerator numbers, IProjectScope scope, ICurrentUser current) { _db = db; _numbers = numbers; _scope = scope; _current = current; }

    public record LineDto(long Id, long PoLineId, decimal QtyReceived, decimal QtyAccepted, decimal QtyRejected);
    public record LineInput(long PoLineId, decimal QtyReceived, decimal QtyAccepted, decimal QtyRejected);
    public record GrnDto(long Id, string GrnNo, long PurchaseOrderId, string? PoNo, long ProjectId, string? ProjectName, DateTime ReceivedDate, long? WarehouseId, DocumentStatus Status, List<LineDto> Lines);
    public record GrnInput(long PurchaseOrderId, long? WarehouseId, DateTime ReceivedDate, List<LineInput> Lines);

    private IQueryable<GoodsReceipt> Q() => _db.Set<GoodsReceipt>().Include(g => g.PurchaseOrder).Include(g => g.Project).Include(g => g.Lines);
    private static GrnDto Map(GoodsReceipt g) => new(g.Id, g.GrnNo, g.PurchaseOrderId, g.PurchaseOrder?.PoNo, g.ProjectId, g.Project?.Name, g.ReceivedDate, g.WarehouseId, g.Status,
        g.Lines.Select(l => new LineDto(l.Id, l.PoLineId, l.QtyReceived, l.QtyAccepted, l.QtyRejected)).ToList());

    [HttpGet, HasPermission("Procurement.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(g => g.ProjectId == projectId);
        if (createdById.HasValue) query = query.Where(g => g.CreatedById == createdById);
        if (from.HasValue) query = query.Where(g => g.CreatedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(g => g.CreatedAtUtc < to.Value.AddDays(1));
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(g => g.GrnNo.Contains(q));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => __ids.Contains(x.ProjectId)); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(g => g.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    /// <summary>Enter-once: receive a PO in full (all lines accepted), optionally into a warehouse.</summary>
    [HttpPost("receive-po/{poId:long}"), HasPermission("Procurement.Create")]
    public async Task<IActionResult> ReceivePo(long poId, [FromQuery] long? warehouseId, CancellationToken ct)
    {
        var po = await _db.Set<PurchaseOrder>().Include(p => p.Lines).FirstOrDefaultAsync(p => p.Id == poId, ct);
        if (po is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(po.ProjectId)) return NotFound();
        var input = new GrnInput(poId, warehouseId, DateTime.UtcNow, po.Lines.Select(l => new LineInput(l.Id, l.Quantity, l.Quantity, 0)).ToList());
        return await Create(input, ct);
    }

    [HttpPost, HasPermission("Procurement.Create")]
    public async Task<IActionResult> Create([FromBody] GrnInput input, CancellationToken ct)
    {
        var po = await _db.Set<PurchaseOrder>().Include(p => p.Lines).FirstOrDefaultAsync(p => p.Id == input.PurchaseOrderId, ct);
        if (po is null) return BadRequest(new ProblemDetails { Title = "Select a valid purchase order" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(po.ProjectId)) return BadRequest(new ProblemDetails { Title = "Select a valid purchase order" });
        if (po.Status != DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "Goods can only be received against an approved purchase order." });
        if (input.WarehouseId is { } wh0 && !await _db.Set<Warehouse>().AnyAsync(x => x.Id == wh0, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid warehouse" });
        // Phase 3: GRNs are MAKER-CHECKER now — recorded as Draft/Submitted by the receiver, approved by a second
        // person. Stock-in and 3-way-match eligibility only happen at APPROVAL (an unconfirmed receipt unlocks nothing).
        var g = new GoodsReceipt { GrnNo = await _numbers.NextAsync("GRN", null, ct), PurchaseOrderId = po.Id, ProjectId = po.ProjectId, ReceivedDate = input.ReceivedDate == default ? DateTime.UtcNow : input.ReceivedDate, WarehouseId = input.WarehouseId, Status = DocumentStatus.Submitted };
        var receivedInReq = new Dictionary<long, decimal>();   // accumulate per PO line WITHIN this request (dup-line guard)
        foreach (var l in input.Lines ?? new())
        {
            var poLine = po.Lines.FirstOrDefault(x => x.Id == l.PoLineId);
            if (poLine is null) return BadRequest(new ProblemDetails { Title = "Receipt line references an invalid PO line" });
            // Quantities must be non-negative and internally consistent (can't accept/reject more than received).
            if (InputGuards.First(InputGuards.NonNeg("Received qty", l.QtyReceived), InputGuards.NonNeg("Accepted qty", l.QtyAccepted), InputGuards.NonNeg("Rejected qty", l.QtyRejected)) is { } qg)
                return BadRequest(new ProblemDetails { Title = qg });
            if (l.QtyAccepted + l.QtyRejected > l.QtyReceived + 0.001m)
                return BadRequest(new ProblemDetails { Title = "Accepted + rejected quantity cannot exceed the received quantity." });
            // Over-receipt guard: cumulative received (non-rejected GRNs in DB + earlier lines of THIS request)
            // must not exceed the PO ordered quantity.
            var priorDb = await _db.Set<GrnLine>().Where(x => x.PoLineId == l.PoLineId
                    && _db.Set<GoodsReceipt>().Any(r => r.Id == x.GoodsReceiptId && r.Status != DocumentStatus.Rejected && r.Status != DocumentStatus.Cancelled))
                .SumAsync(x => (decimal?)x.QtyReceived, ct) ?? 0;
            var priorReq = receivedInReq.GetValueOrDefault(l.PoLineId);
            if (priorDb + priorReq + l.QtyReceived > poLine.Quantity + 0.001m)
                return BadRequest(new ProblemDetails { Title = $"Over-receipt: PO line ordered {poLine.Quantity:0.###}, already received {priorDb + priorReq:0.###}, receiving {l.QtyReceived:0.###}" });
            receivedInReq[l.PoLineId] = priorReq + l.QtyReceived;

            g.Lines.Add(new GrnLine { PoLineId = l.PoLineId, QtyReceived = l.QtyReceived, QtyAccepted = l.QtyAccepted, QtyRejected = l.QtyRejected });
        }
        _db.Set<GoodsReceipt>().Add(g); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == g.Id, ct)));
    }

    /// <summary>Checker step: a SECOND person confirms the receipt — only then does stock enter the warehouse
    /// and the received quantity become invoiceable (3-way match counts only APPROVED GRNs).</summary>
    [HttpPost("{id:long}/approve"), HasPermission("Procurement.Approve")]
    public async Task<IActionResult> Approve(long id, CancellationToken ct)
    {
        var g = await Q().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (g is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(g.ProjectId)) return NotFound();
        if (g.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = $"Cannot approve a {g.Status} goods receipt" });
        if (Sod.BlocksSelfApproval(_current, g.CreatedById)) return StatusCode(403, new ProblemDetails { Status = 403, Title = "You cannot approve a goods receipt you recorded (segregation of duties)" });
        g.Status = DocumentStatus.Approved;
        // Stock-in for accepted quantities (idempotent: skip if this GRN already posted).
        if (g.WarehouseId is { } wh && !await _db.Set<StockTxn>().AnyAsync(s => s.RefType == "GoodsReceipt" && s.RefId == g.Id, ct))
        {
            var po = await _db.Set<PurchaseOrder>().Include(p => p.Lines).AsNoTracking().FirstOrDefaultAsync(p => p.Id == g.PurchaseOrderId, ct);
            foreach (var l in g.Lines.Where(x => x.QtyAccepted > 0))
            {
                var poLine = po?.Lines.FirstOrDefault(x => x.Id == l.PoLineId);
                if (poLine?.MaterialId is { } mat)
                    _db.Set<StockTxn>().Add(new StockTxn { MaterialId = mat, WarehouseId = wh, ProjectId = g.ProjectId, Type = StockTxnType.In, Quantity = l.QtyAccepted, UnitCost = poLine.UnitPrice, RefType = "GoodsReceipt", RefId = g.Id, TxnDate = g.ReceivedDate });
            }
        }
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/reject"), HasPermission("Procurement.Approve")]
    public async Task<IActionResult> Reject(long id, CancellationToken ct)
    {
        var g = await _db.Set<GoodsReceipt>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (g is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(g.ProjectId)) return NotFound();
        if (g.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = $"Cannot reject a {g.Status} goods receipt" });
        g.Status = DocumentStatus.Rejected;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Procurement.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var g = await _db.Set<GoodsReceipt>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (g is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(g.ProjectId)) return NotFound();
        if (g.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "An approved goods receipt cannot be deleted — its stock and invoice eligibility are already in effect." });
        _db.Set<GoodsReceipt>().Remove(g); await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}
