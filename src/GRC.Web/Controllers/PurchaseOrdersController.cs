using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// Approved PO lines become "Committed" in the project cost ledger.
[ApiController]
[Route("api/v1/purchase-orders")]
public class PurchaseOrdersController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly ICurrentUser _current;
    private readonly IApprovalEngine _approvals;
    private readonly IApprovalFinalizer _finalizer;
    private readonly IProjectScope _scope;
    public PurchaseOrdersController(IAppDbContext db, INumberGenerator numbers, ICurrentUser current, IApprovalEngine approvals, IApprovalFinalizer finalizer, IProjectScope scope)
    { _db = db; _numbers = numbers; _current = current; _approvals = approvals; _finalizer = finalizer; _scope = scope; }

    public record LineDto(long Id, long? MaterialId, string Description, decimal Quantity, string? Unit, decimal UnitPrice, decimal Amount, long CostCodeId, string? CostCodeName, CostType CostType, long? ItemId);
    public record LineInput(long? MaterialId, string Description, decimal Quantity, string? Unit, decimal UnitPrice, long CostCodeId, CostType CostType, long? ItemId = null);
    public record PoDto(long Id, string PoNo, long ProjectId, string? ProjectName, long VendorId, string? VendorName, CommitmentType CommitmentType,
        decimal SubTotal, decimal Vat, decimal Total, string? DeliveryLocation, string? EffectiveDeliveryLocation, string? DeliveryTerms, DocumentStatus Status, long? MaterialRequestId, List<LineDto> Lines, string? RowVersion);
    public record PoInput(long ProjectId, long VendorId, CommitmentType CommitmentType, decimal VatPct, string? DeliveryLocation, string? DeliveryTerms, List<LineInput> Lines, long? MaterialRequestId = null, string? RowVersion = null);

    // The address the PO actually delivers to: the per-PO override if one was typed, otherwise the project's CURRENT site
    // address (live — so editing the project updates every PO). Mirrors the PDF's deliver-to logic exactly.
    private static string? EffectiveDelivery(PurchaseOrder p) =>
        !string.IsNullOrWhiteSpace(p.DeliveryLocation) ? p.DeliveryLocation : (p.Project?.SiteAddress ?? p.Project?.Location);

    private IQueryable<PurchaseOrder> Q() => _db.Set<PurchaseOrder>().Include(p => p.Project).Include(p => p.Vendor).Include(p => p.Lines).ThenInclude(l => l.CostCode);
    private static PoDto Map(PurchaseOrder p) => new(p.Id, p.PoNo, p.ProjectId, p.Project?.Name, p.VendorId, p.Vendor?.Name, p.CommitmentType,
        p.SubTotal, p.Vat, p.Total, p.DeliveryLocation, EffectiveDelivery(p), p.DeliveryTerms, p.Status, p.MaterialRequestId,
        p.Lines.Select(l => new LineDto(l.Id, l.MaterialId, l.Description, l.Quantity, l.Unit, l.UnitPrice, l.Amount, l.CostCodeId, l.CostCode == null ? null : l.CostCode.Code + " · " + l.CostCode.Name, l.CostType, l.ItemId)).ToList(), Concurrency.Token(p));

    private void Recalc(PurchaseOrder p, List<LineInput> lines, decimal vatPct)
    {
        if (p.Lines.Count > 0) { _db.Set<PoLine>().RemoveRange(p.Lines); p.Lines.Clear(); }
        foreach (var l in lines ?? new())
            p.Lines.Add(new PoLine { MaterialId = l.MaterialId, ItemId = l.ItemId, Description = l.Description?.Trim() ?? "", Quantity = l.Quantity, Unit = l.Unit?.Trim(), UnitPrice = l.UnitPrice, Amount = l.Quantity * l.UnitPrice, CostCodeId = l.CostCodeId, CostType = l.CostType });
        p.SubTotal = p.Lines.Sum(l => l.Amount);
        p.Vat = p.SubTotal * vatPct / 100m;
        p.Total = p.SubTotal + p.Vat;
    }

    [HttpGet, HasPermission("Procurement.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] long? vendorId, [FromQuery] string? status,
        [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(p => p.ProjectId == projectId);
        if (vendorId.HasValue) query = query.Where(p => p.VendorId == vendorId);
        if (createdById.HasValue) query = query.Where(p => p.CreatedById == createdById);
        if (Enum.TryParse<DocumentStatus>(status, true, out var st)) query = query.Where(p => p.Status == st);
        if (from.HasValue) query = query.Where(p => p.CreatedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(p => p.CreatedAtUtc < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => __ids.Contains(x.ProjectId)); }
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(p => p.PoNo.Contains(q));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(p => p.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpGet("{id:long}"), HasPermission("Procurement.Read")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var p = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(p.ProjectId)) return NotFound();
        return Ok(Map(p));
    }

    /// <summary>Branded PDF via the centralized document engine.</summary>
    [HttpGet("{id:long}/pdf"), HasPermission("Procurement.Read")]
    public async Task<IActionResult> Pdf(long id, [FromQuery] string? copy, [FromServices] IDocumentEngine engine, CancellationToken ct)
    {
        var audience = DocumentAudience.Parse(copy);
        if (DocumentAudience.Profiles[audience].InternalPermRequired && !DocumentAudience.CanInternal(User)) return Forbid();
        var p = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(p.ProjectId)) return NotFound();
        var dto = Map(p);
        var f = (decimal? d) => DocumentSupport.F(d);
        var meta = new List<KeyValuePair<string, string>>
        {
            new("Vendor", dto.VendorName ?? ""), new("Project", dto.ProjectName ?? ""),
            new("Date", GRC.Web.Services.AppTime.Fmt(p.CreatedAtUtc, "dd-MMM-yyyy")), new("Status", p.Status.ToString()),
        };
        if (!string.IsNullOrWhiteSpace(p.DeliveryTerms)) meta.Add(new("Delivery Terms", p.DeliveryTerms!));
        var deliverTo = EffectiveDelivery(p);
        var model = new DocumentModel
        {
            DocType = "Purchase Order", Title = "PURCHASE ORDER", DocNo = dto.PoNo, Revision = 1, Status = p.Status.ToString(),
            Meta = meta,
            ShipTo = DocumentSupport.ShipTo(dto.ProjectName, deliverTo),   // deliver-to = project site / delivery location
            Table = new DocTable
            {
                Columns = new() { new("#", 0.5f), new("Description", 4f), new("Unit", 1f), new("Qty", 1f, true), new("Unit price", 1.3f, true), new("Amount", 1.4f, true) },
                Rows = dto.Lines.Select((l, i) => new[] { (i + 1).ToString(), l.Description, l.Unit ?? "", f(l.Quantity), f(l.UnitPrice), f(l.Amount) }).ToList(),
            },
            Totals = new() { new("Sub-total", f(p.SubTotal)), new("VAT", f(p.Vat)), new("Total (KD)", f(p.Total)) },
            VerifyUrl = DocumentSupport.VerifyUrl(Request, "PurchaseOrder", id, 1),
            Stamp = p.Status == DocumentStatus.Approved ? await DocumentSupport.StampAsync(_db, "PurchaseOrder", id, ct) : null,
        };
        await DocumentAudience.ApplyAsync(_db, model, audience, "PurchaseOrder", id, p, ct);
        return File(engine.Render(model), "application/pdf", $"{dto.PoNo}{DocumentAudience.Profiles[audience].FileSuffix}.pdf");
    }

    /// <summary>Reject a negative VAT % (would post a negative commitment) or negative line qty/price.</summary>
    private static string? PoInputError(PoInput input)
    {
        if (InputGuards.First(InputGuards.Pct("VAT %", input.VatPct)) is { } e) return e;
        foreach (var l in input.Lines ?? new())
            if (InputGuards.First(InputGuards.NonNeg("Quantity", l.Quantity), InputGuards.NonNeg("Unit price", l.UnitPrice)) is { } le) return le;
        return null;
    }

    [HttpPost, HasPermission("Procurement.Create")]
    public async Task<IActionResult> Create([FromBody] PoInput input, CancellationToken ct)
    {
        var project = await _db.Set<Project>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == input.ProjectId, ct);
        if (project is null) return BadRequest(new ProblemDetails { Title = "Select a valid project" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(input.ProjectId)) return NotFound();
        if (!await _db.Set<Vendor>().AnyAsync(v => v.Id == input.VendorId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid vendor" });
        if (PoInputError(input) is { } verr) return BadRequest(new ProblemDetails { Title = verr });
        if (await MrLinkErrorAsync(input.MaterialRequestId, input.ProjectId, ct) is { } mrErr) return BadRequest(new ProblemDetails { Title = mrErr });
        if (await CostCodesValidAsync(input.ProjectId, input.Lines, ct) is { } ccErr) return BadRequest(new ProblemDetails { Title = ccErr });
        var p = new PurchaseOrder { PoNo = await _numbers.NextAsync("PO", null, ct), ProjectId = input.ProjectId, VendorId = input.VendorId, CommitmentType = input.CommitmentType, Status = DocumentStatus.Draft,
            MaterialRequestId = input.MaterialRequestId,
            // Store ONLY an explicit override; blank means "deliver to the project's site address" (resolved live at render).
            DeliveryLocation = string.IsNullOrWhiteSpace(input.DeliveryLocation) ? null : input.DeliveryLocation.Trim(),
            DeliveryTerms = input.DeliveryTerms?.Trim() };
        Recalc(p, input.Lines, input.VatPct);
        _db.Set<PurchaseOrder>().Add(p); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == p.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Procurement.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] PoInput input, CancellationToken ct)
    {
        var p = await _db.Set<PurchaseOrder>().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (!_scope.IsAdmin)
        {
            var __ids = await _scope.VisibleProjectIdsAsync(ct);
            if (!__ids.Contains(p.ProjectId)) return NotFound();
            if (!__ids.Contains(input.ProjectId)) return NotFound();
        }
        if (p.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = "Only a draft or returned PO can be edited — a submitted PO is locked while it awaits approval (maker-checker)" });
        if (PoInputError(input) is { } verr) return BadRequest(new ProblemDetails { Title = verr });
        if (await MrLinkErrorAsync(input.MaterialRequestId, input.ProjectId, ct) is { } mrErr) return BadRequest(new ProblemDetails { Title = mrErr });
        if (await CostCodesValidAsync(input.ProjectId, input.Lines, ct) is { } ccErr) return BadRequest(new ProblemDetails { Title = ccErr });
        p.ProjectId = input.ProjectId; p.VendorId = input.VendorId; p.CommitmentType = input.CommitmentType;
        p.MaterialRequestId = input.MaterialRequestId;
        // Store ONLY an explicit override; blank means "deliver to the project's site address" (resolved live at render).
        p.DeliveryLocation = string.IsNullOrWhiteSpace(input.DeliveryLocation) ? null : input.DeliveryLocation.Trim();
        p.DeliveryTerms = input.DeliveryTerms?.Trim();
        Recalc(p, input.Lines, input.VatPct);
        Concurrency.Stamp(_db, p, input.RowVersion);   // stale edit → 409 via DbExceptionMiddleware
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Procurement.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var p = await _db.Set<PurchaseOrder>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(p.ProjectId)) return NotFound();
        if (p.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "An approved PO cannot be deleted — cancel it instead to release its commitment" });
        _db.Set<PurchaseOrder>().Remove(p); await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    public record CancelInput(string? Reason);

    /// <summary>Cancel/close an APPROVED purchase order — releases its open commitment so an abandoned or duplicate
    /// PO stops inflating Committed / EAC and stops consuming cost-center availability (QA finding H-7). A PO that
    /// already carries vendor invoices must have those voided first (they hold real actuals + payments).</summary>
    [HttpPost("{id:long}/cancel"), HasPermission("Procurement.Approve")]
    public async Task<IActionResult> Cancel(long id, [FromBody] CancelInput i, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(i?.Reason)) return BadRequest(new ProblemDetails { Title = "A reason is required to cancel a purchase order" });
        var p = await _db.Set<PurchaseOrder>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(p.ProjectId)) return NotFound();
        if (p.Status != DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = $"Only an approved PO can be cancelled (this one is {p.Status})." });
        if (Sod.BlocksSelfApproval(_current, p.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot cancel a PO you created (segregation of duties)", Status = 403 });
        if (await _db.Set<VendorInvoice>().AnyAsync(v => v.PurchaseOrderId == id && v.Status != DocumentStatus.Cancelled && v.Status != DocumentStatus.Rejected, ct))
            return BadRequest(new ProblemDetails { Title = "This PO has vendor invoices against it — void those first, then cancel the PO." });
        p.Status = DocumentStatus.Cancelled;   // excluded from Committed/EAC → releases the open commitment
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    // Validates an optional Material Request link: must exist, belong to the same project, and be Approved.
    // Every PO line's cost code must belong to THIS project (or be a reusable template) — otherwise the commitment
    // posts to the wrong project's spine and the wrong project's budget is gated. Templates (ProjectId null) allowed.
    private async Task<string?> CostCodesValidAsync(long projectId, List<LineInput>? lines, CancellationToken ct)
    {
        var ids = (lines ?? new()).Select(l => l.CostCodeId).Distinct().ToList();
        if (ids.Count == 0) return null;
        var ok = await _db.Set<CostCode>().AsNoTracking()
            .Where(c => ids.Contains(c.Id) && (c.ProjectId == projectId || c.ProjectId == null))
            .Select(c => c.Id).ToListAsync(ct);
        return ids.All(ok.Contains) ? null : "A purchase-order line's cost code does not belong to this project.";
    }

    private async Task<string?> MrLinkErrorAsync(long? mrId, long projectId, CancellationToken ct)
    {
        if (mrId is null) return null;
        var mr = await _db.Set<MaterialRequest>().AsNoTracking().FirstOrDefaultAsync(m => m.Id == mrId, ct);
        if (mr is null) return "Select a valid material request";
        if (mr.ProjectId != projectId) return "The material request belongs to a different project";
        if (mr.Status != DocumentStatus.Approved) return "The material request must be approved before a PO can reference it";
        return null;
    }

    /// <summary>Direct-PO ceiling (Phase 3): above the configured limit a PO must trace to an approved Material
    /// Request or an awarded vendor quotation — competitive/requisition trail for anything that isn't petty.</summary>
    private async Task<string?> RequisitionTrailErrorAsync(PurchaseOrder p, CancellationToken ct)
    {
        var raw = await _db.Set<AppSetting>().Where(s => s.Key == "Procurement.DirectPoCeiling").Select(s => s.Value).FirstOrDefaultAsync(ct);
        var ceiling = decimal.TryParse(raw, out var v) ? v : 1000m;   // standard default: 1,000 KD
        if (ceiling <= 0) return null;                                 // 0/negative = policy disabled
        if (p.Total <= ceiling) return null;
        if (p.MaterialRequestId != null || p.VendorQuotationId != null) return null;
        return $"This PO ({p.Total:0.###} KD) exceeds the direct-purchase limit of {ceiling:0.###} KD — link an approved Material Request or award it from an RFQ/vendor quotation first.";
    }

    [HttpPost("{id:long}/submit"), HasPermission("Procurement.Edit")]
    public async Task<IActionResult> Submit(long id, CancellationToken ct)
    {
        var p = await _db.Set<PurchaseOrder>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(p.ProjectId)) return NotFound();
        if (p.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = $"Cannot submit a {p.Status} PO" });
        if (await RequisitionTrailErrorAsync(p, ct) is { } reqErr) return BadRequest(new ProblemDetails { Title = reqErr });
        p.Status = DocumentStatus.Submitted; await _db.SaveChangesAsync(ct);
        await _approvals.RouteAsync(DocTypes.PurchaseOrder, p.Id, p.ProjectId, p.Total, _current.UserId ?? p.CreatedById ?? 0, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/approve"), HasPermission("Procurement.Approve")]
    public async Task<IActionResult> Approve(long id, CancellationToken ct)
    {
        var p = await _db.Set<PurchaseOrder>().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        // Scope gate FIRST — before any budget query — so an out-of-scope caller can't probe another project's
        // budget via the over-budget 409 message (approvers need Projects.FullControl or membership).
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(p.ProjectId)) return NotFound();
        if (p.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted PO can be approved" });

        // Commitment-stage budget gate (Cost-Center level THEN per-cost-code) via the shared finalizer check —
        // identical to what the Approval Center enforces at finalize time. Super Admin may override.
        if (await _finalizer.PreApproveErrorAsync(DocTypes.PurchaseOrder, id, _current.IsSuperAdmin, ct) is { } gateErr)
            return StatusCode(409, new ProblemDetails { Status = 409, Title = gateErr });

        var req = await _approvals.FindOpenAsync(DocTypes.PurchaseOrder, id, ct);
        if (req is not null)
        {
            var r = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Approve, null, null, ct);
            if (!r.Success) return StatusCode(r.Status, new ProblemDetails { Title = r.Error, Status = r.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        if (Sod.BlocksSelfApproval(_current, p.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot approve a PO you created", Status = 403 });
        await _finalizer.FinalizeAsync(DocTypes.PurchaseOrder, id, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/reject"), HasPermission("Procurement.Approve")]
    public async Task<IActionResult> Reject(long id, CancellationToken ct)
    {
        var p = await _db.Set<PurchaseOrder>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(p.ProjectId)) return NotFound();
        if (p.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted PO can be rejected" });
        var req = await _approvals.FindOpenAsync(DocTypes.PurchaseOrder, id, ct);
        if (req is not null)
        {
            var rr = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Reject, null, null, ct);
            if (!rr.Success) return StatusCode(rr.Status, new ProblemDetails { Title = rr.Error, Status = rr.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        p.Status = DocumentStatus.Rejected; await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    // NOTE: the per-cost-code commitment check moved to ApprovalFinalizer.PoBudgetErrorAsync (shared with the
    // Approval Center) and is now preceded by the Cost-Center-level BudgetGuard check — see PreApproveErrorAsync.
}
