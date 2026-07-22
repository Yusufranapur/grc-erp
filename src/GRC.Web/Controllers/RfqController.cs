using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ───────────────────────── RFQ (Request for Quotation) ─────────────────────────
// Flow: raise an RFQ for a project (optionally from a Material Request) → invite vendors →
// vendors' quotes recorded as VendorQuotations → compare → award the winner → generate a draft PO.
[ApiController]
[Route("api/v1/rfqs")]
public class RfqController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly IProjectScope _scope;
    private readonly IBudgetGuard _guard;
    private readonly IApprovalEngine _approvals;
    private readonly ICurrentUser _current;
    public RfqController(IAppDbContext db, INumberGenerator numbers, IProjectScope scope, IBudgetGuard guard, IApprovalEngine approvals, ICurrentUser current)
    { _db = db; _numbers = numbers; _scope = scope; _guard = guard; _approvals = approvals; _current = current; }

    public record LineDto(long Id, long? ItemId, long? BoqLineId, long? MaterialRequestLineId, string Description, decimal Quantity, string? Unit, long? CostCodeId, string? CostCodeLabel, DateTime? RequiredDeliveryDate, decimal? EstimatedUnitCost, int SortOrder);
    public record LineInput(long? ItemId, long? BoqLineId, long? MaterialRequestLineId, string Description, decimal Quantity, string? Unit, long? CostCodeId, DateTime? RequiredDeliveryDate, decimal? EstimatedUnitCost);
    public record RfqDto(long Id, string RfqNo, long? ProjectId, string? ProjectName, long? BoqId, string? BoqNo, string Mode, long? MaterialRequestId, DateTime? DueDate, DocumentStatus Status,
        string Priority, DateTime? RequiredDeliveryDate, DateTime? AwardedAtUtc, int VendorCount, int QuotationCount, int LineCount, List<LineDto> Lines);
    public record RfqInput(long? ProjectId, long? BoqId, long? MaterialRequestId, DateTime? DueDate, string? Priority, DateTime? RequiredDeliveryDate, List<long>? VendorIds, List<LineInput>? Lines);

    private IQueryable<Rfq> Q() => _db.Set<Rfq>().Include(r => r.Project).Include(r => r.Boq).Include(r => r.Vendors).Include(r => r.Quotations)
        .Include(r => r.Lines).ThenInclude(l => l.CostCode);
    private static RfqDto Map(Rfq r) => new(r.Id, r.RfqNo, r.ProjectId, r.Project?.Name, r.BoqId, r.Boq?.BoqNo,
        r.ProjectId != null ? "Project" : "Tender", r.MaterialRequestId, r.DueDate, r.Status,
        r.Priority.ToString(), r.RequiredDeliveryDate, r.AwardedAtUtc, r.Vendors.Count, r.Quotations.Count, r.Lines.Count,
        r.Lines.OrderBy(l => l.SortOrder).Select(l => new LineDto(l.Id, l.ItemId, l.BoqLineId, l.MaterialRequestLineId, l.Description, l.Quantity, l.Unit,
            l.CostCodeId, l.CostCode == null ? null : l.CostCode.Code + " · " + l.CostCode.Name, l.RequiredDeliveryDate, l.EstimatedUnitCost, l.SortOrder)).ToList());

    private static RfqPriority ParsePriority(string? p) => Enum.TryParse<RfqPriority>(p, true, out var v) ? v : RfqPriority.Normal;

    // Dual-mode row security: a project RFQ follows project membership; a TENDER RFQ (no project yet) is a
    // pre-award sourcing document visible to any Procurement.Read holder (like the sales docs it derives from).
    private async Task<bool> CanSeeAsync(Rfq r, CancellationToken ct) =>
        _scope.IsAdmin || r.ProjectId is null || (await _scope.VisibleProjectIdsAsync(ct)).Contains(r.ProjectId.Value);

    // Replace RFQ lines (Restrict-safe: delete old rows explicitly, then re-add). Validates cost codes belong to the
    // project (Mode B) — a tender RFQ (Mode A) has no project cost centres yet, so only template codes are allowed.
    private async Task<string?> ApplyLinesAsync(Rfq r, List<LineInput>? lines, CancellationToken ct)
    {
        var list = lines ?? new();
        foreach (var l in list)
        {
            if (l.Quantity < 0) return "Line quantity cannot be negative.";
            if (l.CostCodeId is { } cc && !await _db.Set<CostCode>().AnyAsync(c => c.Id == cc && (c.ProjectId == r.ProjectId || c.ProjectId == null), ct))
                return "A line's cost code does not belong to this project.";
        }
        if (r.Lines.Count > 0) { _db.Set<RfqLine>().RemoveRange(r.Lines); r.Lines.Clear(); }
        var i = 0;
        foreach (var l in list)
            r.Lines.Add(new RfqLine { ItemId = l.ItemId, BoqLineId = l.BoqLineId, MaterialRequestLineId = l.MaterialRequestLineId,
                Description = l.Description?.Trim() ?? "", Quantity = l.Quantity, Unit = l.Unit?.Trim(), CostCodeId = l.CostCodeId,
                RequiredDeliveryDate = l.RequiredDeliveryDate, EstimatedUnitCost = l.EstimatedUnitCost, SortOrder = i++ });
        return null;
    }

    [HttpGet, HasPermission("Procurement.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] string? status, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(r => r.ProjectId == projectId);
        if (Enum.TryParse<DocumentStatus>(status, true, out var st)) query = query.Where(r => r.Status == st);
        if (createdById.HasValue) query = query.Where(r => r.CreatedById == createdById);
        if (from.HasValue) query = query.Where(r => r.CreatedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(r => r.CreatedAtUtc < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => x.ProjectId == null || __ids.Contains(x.ProjectId.Value)); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(r => r.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpGet("{id:long}"), HasPermission("Procurement.Read")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var r = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!await CanSeeAsync(r, ct)) return NotFound();
        return Ok(Map(r));
    }

    // Dual-mode creation: a PROJECT RFQ (Mode B) and/or a TENDER RFQ from an approved BOQ (Mode A).
    // At least one source is required; the BOQ must be approved before vendors can be asked to price it.
    private async Task<string?> ValidateSourceAsync(RfqInput i, CancellationToken ct)
    {
        if (i.ProjectId is null && i.BoqId is null) return "Pick a source: a project (procurement) or an approved BOQ (tender sourcing).";
        if (i.ProjectId is { } pid)
        {
            if (!await _db.Set<Project>().AnyAsync(p => p.Id == pid, ct)) return "Select a valid project";
            if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(pid)) return "Select a valid project";
        }
        if (i.BoqId is { } bid)
        {
            var boq = await _db.Set<Boq>().AsNoTracking().FirstOrDefaultAsync(b => b.Id == bid, ct);
            if (boq is null) return "Select a valid BOQ";
            if (boq.Status != DocumentStatus.Approved) return "Only an APPROVED BOQ can be sourced — approve the BOQ first.";
        }
        return null;
    }

    [HttpPost, HasPermission("Procurement.Create")]
    public async Task<IActionResult> Create([FromBody] RfqInput i, CancellationToken ct)
    {
        if (await ValidateSourceAsync(i, ct) is { } serr) return BadRequest(new ProblemDetails { Title = serr });
        var r = new Rfq { RfqNo = await _numbers.NextAsync("RFQ", null, ct), ProjectId = i.ProjectId, BoqId = i.BoqId, MaterialRequestId = i.MaterialRequestId,
            DueDate = i.DueDate, Priority = ParsePriority(i.Priority), RequiredDeliveryDate = i.RequiredDeliveryDate, Status = DocumentStatus.Draft };
        if (await ApplyLinesAsync(r, i.Lines, ct) is { } lerr) return BadRequest(new ProblemDetails { Title = lerr });
        foreach (var vid in (i.VendorIds ?? new()).Distinct())
            if (await _db.Set<Vendor>().AnyAsync(v => v.Id == vid, ct)) r.Vendors.Add(new RfqVendor { VendorId = vid });
        _db.Set<Rfq>().Add(r); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == r.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Procurement.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] RfqInput i, CancellationToken ct)
    {
        var r = await _db.Set<Rfq>().Include(x => x.Vendors).Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!await CanSeeAsync(r, ct)) return NotFound();
        if (r.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = "Only a draft or returned RFQ can be edited" });
        if (await ValidateSourceAsync(i, ct) is { } serr) return BadRequest(new ProblemDetails { Title = serr });
        r.ProjectId = i.ProjectId; r.BoqId = i.BoqId;
        r.MaterialRequestId = i.MaterialRequestId; r.DueDate = i.DueDate;
        r.Priority = ParsePriority(i.Priority); r.RequiredDeliveryDate = i.RequiredDeliveryDate;
        if (await ApplyLinesAsync(r, i.Lines, ct) is { } lerr) return BadRequest(new ProblemDetails { Title = lerr });
        _db.Set<RfqVendor>().RemoveRange(r.Vendors); r.Vendors.Clear();
        foreach (var vid in (i.VendorIds ?? new()).Distinct())
            if (await _db.Set<Vendor>().AnyAsync(v => v.Id == vid, ct)) r.Vendors.Add(new RfqVendor { VendorId = vid });
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    /// <summary>The project's APPROVED BOQ items, RFQ-ready (BOQ↔RFQ mapping): the project's winning quotation
    /// points at its BOQ; each approved BOQ line comes back with description/qty/unit/item, its cost code (only when
    /// valid for this project), and the quotation's internal UnitCost as the estimate baseline (drives savings).
    /// The RFQ form auto-offers these when a project is picked — no manual re-entry of BOQ items.</summary>
    [HttpGet("boq-items"), HasPermission("Procurement.Read")]
    public async Task<IActionResult> BoqItems([FromQuery] long? projectId, [FromQuery] long? boqId, CancellationToken ct)
    {
        Boq? boq = null;
        long? estQuotationId = null;
        if (projectId is { } pid)
        {
            // Mode B: the project's winning quotation points at its BOQ.
            if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(pid)) return NotFound();
            var proj = await _db.Set<Project>().AsNoTracking().Include(p => p.SourceQuotation).FirstOrDefaultAsync(p => p.Id == pid, ct);
            if (proj?.SourceQuotation is not null)
            {
                boq = await _db.Set<Boq>().AsNoTracking().Include(b => b.Lines)
                    .FirstOrDefaultAsync(b => b.Id == proj.SourceQuotation.BoqId && b.Status == DocumentStatus.Approved, ct);
                estQuotationId = proj.SourceQuotationId;
            }
        }
        else if (boqId is { } bid)
        {
            // Mode A (tender): source the approved BOQ directly; estimate baseline = its latest quotation's costing.
            boq = await _db.Set<Boq>().AsNoTracking().Include(b => b.Lines)
                .FirstOrDefaultAsync(b => b.Id == bid && b.Status == DocumentStatus.Approved, ct);
            if (boq is not null)
                estQuotationId = await _db.Set<Quotation>().AsNoTracking().Where(q => q.BoqId == bid)
                    .OrderByDescending(q => q.Id).Select(q => (long?)q.Id).FirstOrDefaultAsync(ct);
        }
        if (boq is null) return Ok(new { boqNo = (string?)null, data = Array.Empty<object>() });

        // Estimate baseline: the quotation's internal UnitCost per BOQ line (estimation-fed on from-boq).
        var qCosts = estQuotationId is null ? new Dictionary<long, decimal>() : await _db.Set<QuotationLine>().AsNoTracking()
            .Where(l => l.QuotationId == estQuotationId && l.BoqLineId != null)
            .GroupBy(l => l.BoqLineId!.Value).Select(g => new { g.Key, Cost = g.Max(x => x.UnitCost) })
            .ToDictionaryAsync(x => x.Key, x => x.Cost, ct);
        // Only pass cost codes usable in this mode (project's own + templates for Mode B; templates only for Mode A).
        var validCcs = (await _db.Set<CostCode>().AsNoTracking()
            .Where(c => c.ProjectId == projectId || c.ProjectId == null).Select(c => c.Id).ToListAsync(ct)).ToHashSet();

        var data = boq.Lines.OrderBy(l => l.ItemNo).Select(l => new
        {
            boqLineId = l.Id, itemNo = l.ItemNo, itemId = l.ItemId, description = l.Description,
            quantity = l.Quantity, unit = l.Unit,
            costCodeId = l.CostCodeId is { } cc && validCcs.Contains(cc) ? l.CostCodeId : null,
            estimatedUnitCost = qCosts.TryGetValue(l.Id, out var c) && c > 0 ? c : (decimal?)null,
        });
        return Ok(new { boqNo = boq.BoqNo, data });
    }

    /// <summary>Seed an RFQ's scope from a Material Request's lines (no re-entry). Copies description/qty/unit/cost-code
    /// and links each RFQ line back to its MR line. Only a draft/returned RFQ, and only from an MR on the same project.</summary>
    [HttpPost("{id:long}/seed-from-mr/{mrId:long}"), HasPermission("Procurement.Edit")]
    public async Task<IActionResult> SeedFromMr(long id, long mrId, CancellationToken ct)
    {
        var r = await _db.Set<Rfq>().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!await CanSeeAsync(r, ct)) return NotFound();
        if (r.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = "Only a draft or returned RFQ can be seeded" });
        if (r.ProjectId is null) return BadRequest(new ProblemDetails { Title = "A tender RFQ has no project — material requests can only seed a project RFQ." });
        var mr = await _db.Set<MaterialRequest>().Include(m => m.Lines).FirstOrDefaultAsync(m => m.Id == mrId, ct);
        if (mr is null) return BadRequest(new ProblemDetails { Title = "Select a valid material request" });
        if (mr.ProjectId != r.ProjectId) return BadRequest(new ProblemDetails { Title = "That material request belongs to a different project" });
        r.MaterialRequestId = mr.Id;
        var start = r.Lines.Count;
        var i = start;
        foreach (var l in mr.Lines.OrderBy(x => x.Id))
            r.Lines.Add(new RfqLine { ItemId = l.ItemId, MaterialRequestLineId = l.Id, Description = l.Description, Quantity = l.Quantity, Unit = l.Unit, CostCodeId = l.CostCodeId, SortOrder = i++ });
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Procurement.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var r = await _db.Set<Rfq>().Include(x => x.Vendors).Include(x => x.Quotations).Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!await CanSeeAsync(r, ct)) return NotFound();
        if (r.Quotations.Any()) return BadRequest(new ProblemDetails { Title = "Cannot delete an RFQ that already has vendor quotations" });
        _db.Set<RfqVendor>().RemoveRange(r.Vendors);
        _db.Set<Rfq>().Remove(r); await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Issue the RFQ to the invited vendors (Draft → Submitted). Stamps the comms trail (SentAtUtc)
    /// and notifies the creator's procurement circle via the bell (deep-linked).</summary>
    [HttpPost("{id:long}/submit"), HasPermission("Procurement.Edit")]
    public async Task<IActionResult> Submit(long id, CancellationToken ct)
    {
        var r = await _db.Set<Rfq>().Include(x => x.Vendors).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!await CanSeeAsync(r, ct)) return NotFound();
        if (r.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = $"Cannot issue a {r.Status} RFQ" });
        // Issue gates: an RFQ is a request TO vendors FOR items — both must exist before it can go out.
        if (r.Vendors.Count == 0) return BadRequest(new ProblemDetails { Title = "Invite at least one vendor before issuing this RFQ (edit it and tick vendors under \"Invite vendors\")." });
        if (!await _db.Set<RfqLine>().AnyAsync(l => l.RfqId == r.Id, ct)) return BadRequest(new ProblemDetails { Title = "Add at least one item to the RFQ scope before issuing it." });
        // Cost-centre mandate (V2): on a PROJECT RFQ every item must map to a cost code before vendors are asked —
        // the award will commit budget against those codes. Tender RFQs map codes later (they attach on win).
        if (r.ProjectId != null && await _db.Set<RfqLine>().AnyAsync(l => l.RfqId == r.Id && l.CostCodeId == null, ct))
            return BadRequest(new ProblemDetails { Title = "Every RFQ item needs a cost code before issuing (edit the RFQ and pick a cost code on each line)." });
        r.Status = DocumentStatus.Submitted;
        var now = DateTime.UtcNow;
        // Mint a per-vendor invitation token at issue (Phase 4 portal scaffolding — unused until the portal ships).
        foreach (var v in r.Vendors) { v.Sent = true; v.SentAtUtc ??= now; v.InvitationToken ??= Guid.NewGuid().ToString("N"); }
        NotifyRfq(r, "RFQ issued", $"RFQ {r.RfqNo} was issued to {r.Vendors.Count} vendor(s).");
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    // ── Phase 3: clarifications (the RFQ communication centre) ──
    public record ClarificationDto(long Id, long? VendorId, string? VendorName, string Question, string? Answer,
        string? AskedBy, DateTime AskedAtUtc, string? AnsweredBy, DateTime? AnsweredAtUtc);
    public record AskInput(string Question, long? VendorId);
    public record AnswerInput(string Answer);

    [HttpGet("{id:long}/clarifications"), HasPermission("Procurement.Read")]
    public async Task<IActionResult> Clarifications(long id, CancellationToken ct)
    {
        var r = await _db.Set<Rfq>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!await CanSeeAsync(r, ct)) return NotFound();
        var rows = await _db.Set<RfqClarification>().AsNoTracking().Include(c => c.Vendor)
            .Where(c => c.RfqId == id).OrderByDescending(c => c.Id).ToListAsync(ct);
        var userIds = rows.SelectMany(c => new[] { c.AskedById, c.AnsweredById }).Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
        var names = await _db.Set<User>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return Ok(new { data = rows.Select(c => new ClarificationDto(c.Id, c.VendorId, c.Vendor?.Name, c.Question, c.Answer,
            c.AskedById is { } a ? names.GetValueOrDefault(a) : null, c.AskedAtUtc,
            c.AnsweredById is { } b ? names.GetValueOrDefault(b) : null, c.AnsweredAtUtc)) });
    }

    [HttpPost("{id:long}/clarifications"), HasPermission("Procurement.Edit")]
    public async Task<IActionResult> Ask(long id, [FromBody] AskInput i, CancellationToken ct)
    {
        var r = await _db.Set<Rfq>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!await CanSeeAsync(r, ct)) return NotFound();
        if (string.IsNullOrWhiteSpace(i.Question)) return BadRequest(new ProblemDetails { Title = "Enter the question / note" });
        if (i.VendorId is { } vid && !await _db.Set<Vendor>().AnyAsync(v => v.Id == vid, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid vendor" });
        _db.Set<RfqClarification>().Add(new RfqClarification { RfqId = id, VendorId = i.VendorId, Question = i.Question.Trim(), AskedById = _current.UserId, AskedAtUtc = DateTime.UtcNow });
        // Tell the RFQ owner someone raised a question on their tender (unless they asked it themselves).
        if (r.CreatedById is { } owner && owner != _current.UserId)
            _db.Set<Notification>().Add(new Notification { UserId = owner, Title = "RFQ clarification raised", Body = $"A question was raised on RFQ {r.RfqNo}.", Link = DeepLinks.For("Rfq", r.Id), Type = NotificationType.Info, CreatedAtUtc = DateTime.UtcNow });
        await _db.SaveChangesAsync(ct);
        return await Clarifications(id, ct);
    }

    [HttpPost("{id:long}/clarifications/{cid:long}/answer"), HasPermission("Procurement.Edit")]
    public async Task<IActionResult> Answer(long id, long cid, [FromBody] AnswerInput i, CancellationToken ct)
    {
        var r = await _db.Set<Rfq>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!await CanSeeAsync(r, ct)) return NotFound();
        var c = await _db.Set<RfqClarification>().FirstOrDefaultAsync(x => x.Id == cid && x.RfqId == id, ct);
        if (c is null) return NotFound();
        if (string.IsNullOrWhiteSpace(i.Answer)) return BadRequest(new ProblemDetails { Title = "Enter the answer" });
        c.Answer = i.Answer.Trim(); c.AnsweredById = _current.UserId; c.AnsweredAtUtc = DateTime.UtcNow;
        // Close the loop with the asker (unless they answered their own question).
        if (c.AskedById is { } asker && asker != _current.UserId)
            _db.Set<Notification>().Add(new Notification { UserId = asker, Title = "RFQ clarification answered", Body = $"Your question on RFQ {r.RfqNo} was answered.", Link = DeepLinks.For("Rfq", r.Id), Type = NotificationType.Info, CreatedAtUtc = DateTime.UtcNow });
        await _db.SaveChangesAsync(ct);
        return await Clarifications(id, ct);
    }

    [HttpDelete("{id:long}/clarifications/{cid:long}"), HasPermission("Procurement.Delete")]
    public async Task<IActionResult> DeleteClarification(long id, long cid, CancellationToken ct)
    {
        var r = await _db.Set<Rfq>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!await CanSeeAsync(r, ct)) return NotFound();
        var c = await _db.Set<RfqClarification>().FirstOrDefaultAsync(x => x.Id == cid && x.RfqId == id, ct);
        if (c is null) return NotFound();
        _db.Set<RfqClarification>().Remove(c); await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    // In-app (bell-only) notice to the RFQ's owner about a lifecycle event — informational, so no email.
    private void NotifyRfq(Rfq r, string title, string body)
    {
        if (r.CreatedById is { } owner && owner != _current.UserId) // don't notify yourself for your own action
            _db.Set<Notification>().Add(new Notification { UserId = owner, Title = title, Body = body, Link = DeepLinks.For("Rfq", r.Id), Type = NotificationType.Info, CreatedAtUtc = DateTime.UtcNow });
    }

    /// <summary>Bid-levelling comparison matrix for this RFQ — the Phase 2 sourcing decision surface. Returns the shared
    /// RFQ scope lines down the side, each vendor quotation across the top, the matched unit price in every cell (lowest
    /// per line flagged), plus each bid's commercial terms and its landed grand total (lowest / fastest / recommended
    /// badges). Ranked by the true landed total, cheapest first.</summary>
    [HttpGet("{id:long}/comparison"), HasPermission("Procurement.Read")]
    public async Task<IActionResult> Comparison(long id, CancellationToken ct)
    {
        var r = await _db.Set<Rfq>().AsNoTracking().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!await CanSeeAsync(r, ct)) return NotFound();
        var quotes = await _db.Set<VendorQuotation>().AsNoTracking().Include(q => q.Vendor).Include(q => q.Lines).Where(q => q.RfqId == id).ToListAsync(ct);
        var priced = quotes.Where(q => q.GrandTotal > 0).ToList();
        var cheapest = priced.OrderBy(q => q.GrandTotal).FirstOrDefault();
        var fastest = priced.Where(q => q.DeliveryDays.HasValue).OrderBy(q => q.DeliveryDays).FirstOrDefault();
        var rec = await _db.Set<RfqRecommendation>().AsNoTracking().FirstOrDefaultAsync(x => x.RfqId == id && !x.IsSuperseded, ct);
        // V2 matrix upgrade: the decision screen shows WHO you're dealing with, not just their price —
        // manual rating + the live computed performance score (history: response %, price index, on-time).
        var perf = new Dictionary<long, VendorPerf>();
        foreach (var vid in quotes.Select(q => q.VendorId).Distinct())
            foreach (var p in await VendorPerformanceEngine.ComputeAsync(_db, vid, ct)) perf[p.VendorId] = p;
        var bestRated = quotes.Where(q => perf.ContainsKey(q.VendorId)).OrderByDescending(q => perf[q.VendorId].Score).FirstOrDefault();

        // Vendor columns, ranked by landed total (un-priced bids last).
        var vendors = quotes.OrderBy(q => q.GrandTotal <= 0 ? decimal.MaxValue : q.GrandTotal).Select(q => new
        {
            vendorQuotationId = q.Id, q.VendorQuoteNo, vendorId = q.VendorId, vendorName = q.Vendor?.Name,
            goodsTotal = q.Total, q.DiscountPct, q.Freight, q.TaxPct, grandTotal = q.GrandTotal,
            q.DeliveryDays, q.WarrantyMonths, q.PaymentTerms, q.TechnicalCompliance, q.ValidUntil, status = q.Status,
            rating = q.Vendor?.Rating ?? 0,
            perfScore = perf.TryGetValue(q.VendorId, out var pp) ? pp.Score : (decimal?)null,
            onTimePct = perf.TryGetValue(q.VendorId, out var pt) ? pt.OnTimePct : null,
            isLowest = cheapest != null && q.Id == cheapest.Id,
            isFastest = fastest != null && q.Id == fastest.Id,
            isBestRated = bestRated != null && q.Id == bestRated.Id,
            isRecommended = rec != null && q.Id == rec.VendorQuotationId,
        }).ToList();

        // One row per RFQ scope line; cell = the vendor's matched unit price (by RfqLineId), lowest-per-line flagged.
        var rows = r.Lines.OrderBy(l => l.SortOrder).Select(l =>
        {
            var cells = quotes.Select(q =>
            {
                var m = q.Lines.FirstOrDefault(x => x.RfqLineId == l.Id);
                return new { vendorQuotationId = q.Id, unitPrice = m?.UnitPrice, amount = m?.Amount, quantity = m?.Quantity };
            }).ToList();
            var min = cells.Where(c => c.unitPrice.HasValue && c.unitPrice > 0).OrderBy(c => c.unitPrice).FirstOrDefault();
            return new
            {
                rfqLineId = l.Id, l.Description, l.Quantity, l.Unit, l.EstimatedUnitCost,
                cells = cells.Select(c => new { c.vendorQuotationId, c.unitPrice, c.amount, c.quantity, isLowest = min != null && c.vendorQuotationId == min.vendorQuotationId }),
            };
        }).ToList();

        return Ok(new { rfqNo = r.RfqNo, status = r.Status, hasScope = r.Lines.Count > 0, vendors, rows,
            recommendation = rec == null ? null : new { rec.VendorQuotationId, rec.Justification, rec.PurchaseOrderId } });
    }

    /// <summary>Recommend & award (V2 — approval BEFORE any PO). Records the recommendation + justification and
    /// routes an <b>RfqAward</b> approval on the money bands. NOTHING is committed here: the PO is generated by the
    /// finalizer ONLY when the award approval completes (Mode B), and the budget gate runs at that approval (Block
    /// refuses it). A tender award (Mode A) never creates a PO — it prices the client quotation instead.
    /// Maker action (Procurement.Edit); SoD keeps the recommender from approving their own award.</summary>
    public record AwardInput(long? CostCodeId, CostType CostType, string? Justification);
    [HttpPost("{id:long}/award/{vendorQuotationId:long}"), HasPermission("Procurement.Edit")]
    public async Task<IActionResult> Award(long id, long vendorQuotationId, [FromBody] AwardInput input, CancellationToken ct)
    {
        var r = await _db.Set<Rfq>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!await CanSeeAsync(r, ct)) return NotFound();
        if (r.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "This RFQ has already been awarded" });
        // One award in flight at a time.
        if (await _approvals.FindOpenAsync(DocTypes.RfqAward, id, ct) is not null)
            return BadRequest(new ProblemDetails { Title = "This RFQ already has an award awaiting approval — decide or withdraw it in the Approval Center first." });
        // You can only award an RFQ that was actually ISSUED to vendors — a Draft/never-issued RFQ has no
        // competitive trail, and awarding it would bypass the issue gate (invited vendors, scope lines, cost codes).
        if (r.Status != DocumentStatus.Submitted)
            return BadRequest(new ProblemDetails { Title = "You can only award an RFQ that has been issued to vendors — issue it first." });
        if (string.IsNullOrWhiteSpace(input.Justification))
            return BadRequest(new ProblemDetails { Title = "Add a short justification for the award (price, delivery, quality, terms)." });

        var vq = await _db.Set<VendorQuotation>().Include(q => q.Lines).FirstOrDefaultAsync(q => q.Id == vendorQuotationId && q.RfqId == id, ct);
        if (vq is null) return BadRequest(new ProblemDetails { Title = "Select a valid vendor quotation for this RFQ" });

        var award = vq.GrandTotal > 0 ? vq.GrandTotal : vq.Total;   // landed total drives the band + commitment
        if (r.ProjectId is long projId)
        {
            // Mode B: cost code is MANDATORY (the PO will commit budget against it) + early budget feedback
            // (the hard gate re-runs inside the approval; Block refuses the approval itself).
            if (input.CostCodeId is not long ccId)
                return BadRequest(new ProblemDetails { Title = "Pick the cost code the purchase order will be billed to." });
            if (!await _db.Set<CostCode>().AnyAsync(c => c.Id == ccId && (c.ProjectId == projId || c.ProjectId == null), ct))
                return BadRequest(new ProblemDetails { Title = "That cost code does not belong to this project" });
            if (await _guard.CheckAsync(projId, new[] { (ccId, award) }, BudgetStage.Commitment, false, ct: ct) is { } gateErr)
                return Conflict(new ProblemDetails { Title = gateErr, Status = 409 });
        }

        // Supersede any prior recommendation, record the new one (the documented decision + justification).
        foreach (var prev in await _db.Set<RfqRecommendation>().Where(x => x.RfqId == id && !x.IsSuperseded).ToListAsync(ct)) prev.IsSuperseded = true;
        var submitterId = _current.UserId ?? r.CreatedById ?? 0;
        _db.Set<RfqRecommendation>().Add(new RfqRecommendation
        {
            RfqId = id, VendorQuotationId = vq.Id, Justification = input.Justification!.Trim(),
            RecommendedById = submitterId == 0 ? null : submitterId, CostCodeId = input.CostCodeId, CostType = input.CostType,
        });
        r.Status = DocumentStatus.UnderReview;   // awaiting award approval — finalizer awards + (Mode B) generates the PO
        await _db.SaveChangesAsync(ct);

        await _approvals.RouteAsync(DocTypes.RfqAward, r.Id, r.ProjectId, award, submitterId, ct);
        return Ok(new { rfq = Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)), routedForApproval = true });
    }
}

// ───────────────────────── Vendor Quotations (responses to an RFQ) ─────────────────────────
[ApiController]
[Route("api/v1/vendor-quotations")]
public class VendorQuotationsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly IProjectScope _scope;
    private readonly ICurrentUser _current;
    private readonly IApprovalEngine _approvals;
    public VendorQuotationsController(IAppDbContext db, INumberGenerator numbers, IProjectScope scope, ICurrentUser current, IApprovalEngine approvals) { _db = db; _numbers = numbers; _scope = scope; _current = current; _approvals = approvals; }

    public record LineDto(long Id, string Description, decimal Quantity, string? Unit, decimal UnitPrice, decimal Amount, long? ItemId, long? RfqLineId);
    public record LineInput(string Description, decimal Quantity, string? Unit, decimal UnitPrice, long? ItemId = null, long? RfqLineId = null);
    public record VqDto(long Id, string VendorQuoteNo, long RfqId, string? RfqNo, long VendorId, string? VendorName, DateTime? ValidUntil, decimal Total, decimal GrandTotal, DocumentStatus Status,
        int? DeliveryDays, int? WarrantyMonths, string? PaymentTerms, string? TechnicalCompliance, string? Notes, decimal DiscountPct, decimal Freight, decimal TaxPct, List<LineDto> Lines);
    public record VqInput(long RfqId, long VendorId, DateTime? ValidUntil, int? DeliveryDays, int? WarrantyMonths, string? PaymentTerms,
        string? TechnicalCompliance, string? Notes, decimal DiscountPct, decimal Freight, decimal TaxPct, List<LineInput> Lines);

    private IQueryable<VendorQuotation> Q() => _db.Set<VendorQuotation>().Include(q => q.Rfq).Include(q => q.Vendor).Include(q => q.Lines);
    private static VqDto Map(VendorQuotation q) => new(q.Id, q.VendorQuoteNo, q.RfqId, q.Rfq?.RfqNo, q.VendorId, q.Vendor?.Name, q.ValidUntil, q.Total, q.GrandTotal, q.Status,
        q.DeliveryDays, q.WarrantyMonths, q.PaymentTerms, q.TechnicalCompliance, q.Notes, q.DiscountPct, q.Freight, q.TaxPct,
        q.Lines.Select(l => new LineDto(l.Id, l.Description, l.Quantity, l.Unit, l.UnitPrice, l.Amount, l.ItemId, l.RfqLineId)).ToList());

    // The vendor quotation inherits its scope from the parent RFQ. A TENDER RFQ has no project (V2 Mode A) —
    // "no project" must not be mistaken for "no RFQ", so existence and project id come back separately.
    private async Task<(bool Exists, long? ProjectId)> RfqProjectAsync(long rfqId, CancellationToken ct)
    {
        var r = await _db.Set<Rfq>().AsNoTracking().Where(x => x.Id == rfqId).Select(x => new { x.ProjectId }).FirstOrDefaultAsync(ct);
        return (r != null, r?.ProjectId);
    }

    // Landed (grand) total = ((goods − discount%) + freight) × (1 + tax%). The TRUE bid used for comparison + award.
    internal static decimal Landed(decimal goods, decimal discountPct, decimal freight, decimal taxPct)
    {
        var afterDisc = goods * (1 - (discountPct <= 0 ? 0 : discountPct) / 100m);
        var taxable = afterDisc + (freight < 0 ? 0 : freight);
        return Math.Round(taxable * (1 + (taxPct <= 0 ? 0 : taxPct) / 100m), 3);
    }

    private void Recalc(VendorQuotation q, List<LineInput> lines)
    {
        if (q.Lines.Count > 0) { _db.Set<VendorQuotationLine>().RemoveRange(q.Lines); q.Lines.Clear(); }
        foreach (var l in lines ?? new())
            q.Lines.Add(new VendorQuotationLine { ItemId = l.ItemId, RfqLineId = l.RfqLineId, Description = l.Description?.Trim() ?? "", Quantity = l.Quantity, Unit = l.Unit?.Trim(), UnitPrice = l.UnitPrice, Amount = l.Quantity * l.UnitPrice });
        q.Total = q.Lines.Sum(l => l.Amount);
        q.GrandTotal = Landed(q.Total, q.DiscountPct, q.Freight, q.TaxPct);
    }

    [HttpGet, HasPermission("Procurement.Read")]
    public async Task<IActionResult> List([FromQuery] long? rfqId, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (rfqId.HasValue) query = query.Where(q => q.RfqId == rfqId);
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(q => q.Rfq!.ProjectId == null || __ids.Contains(q.Rfq.ProjectId.Value)); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(q => q.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpGet("{id:long}"), HasPermission("Procurement.Read")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var q = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (q is null) return NotFound();
        if (!_scope.IsAdmin && q.Rfq!.ProjectId is long __pid && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(__pid)) return NotFound();
        return Ok(Map(q));
    }

    [HttpPost, HasPermission("Procurement.Create")]
    public async Task<IActionResult> Create([FromBody] VqInput i, CancellationToken ct)
    {
        var (rfqExists, proj) = await RfqProjectAsync(i.RfqId, ct);
        if (!rfqExists) return BadRequest(new ProblemDetails { Title = "Select a valid RFQ" });
        if (!_scope.IsAdmin && proj is long __pv && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(__pv)) return NotFound();
        if (!await _db.Set<Vendor>().AnyAsync(v => v.Id == i.VendorId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid vendor" });
        // A bid can only be recorded against an RFQ that has been ISSUED to vendors and is still open — never a
        // Draft (would let a never-issued RFQ be awarded) nor a closed/awarded one.
        var rfqStatus = await _db.Set<Rfq>().Where(x => x.Id == i.RfqId).Select(x => x.Status).FirstAsync(ct);
        if (rfqStatus is not (DocumentStatus.Submitted or DocumentStatus.UnderReview))
            return BadRequest(new ProblemDetails { Title = "You can only record a vendor quotation on an RFQ that has been issued to vendors and is still open." });
        var q = new VendorQuotation { VendorQuoteNo = await _numbers.NextAsync("VENDORQUOTE", null, ct), RfqId = i.RfqId, VendorId = i.VendorId, ValidUntil = i.ValidUntil, Status = DocumentStatus.Submitted,
            DeliveryDays = i.DeliveryDays, WarrantyMonths = i.WarrantyMonths, PaymentTerms = i.PaymentTerms?.Trim(), TechnicalCompliance = i.TechnicalCompliance?.Trim(),
            Notes = i.Notes?.Trim(), DiscountPct = i.DiscountPct, Freight = i.Freight, TaxPct = i.TaxPct };
        Recalc(q, i.Lines);
        _db.Set<VendorQuotation>().Add(q);
        // Phase 3 comms trail: the invited vendor has now responded (stamps response-rate + cycle-time KPIs),
        // and the RFQ's owner hears about it on the bell (deep-linked, no email — informational).
        var rv = await _db.Set<RfqVendor>().FirstOrDefaultAsync(x => x.RfqId == i.RfqId && x.VendorId == i.VendorId, ct);
        if (rv is not null) { rv.Responded = true; rv.RespondedAtUtc ??= DateTime.UtcNow; }
        var rfqOwner = await _db.Set<Rfq>().AsNoTracking().Where(x => x.Id == i.RfqId).Select(x => new { x.RfqNo, x.CreatedById }).FirstAsync(ct);
        if (rfqOwner.CreatedById is { } owner && owner != _current.UserId)
            _db.Set<Notification>().Add(new Notification { UserId = owner, Title = "Vendor quote received", Body = $"A vendor quotation was recorded on RFQ {rfqOwner.RfqNo}.", Link = DeepLinks.For("Rfq", i.RfqId), Type = NotificationType.Info, CreatedAtUtc = DateTime.UtcNow });
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == q.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Procurement.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] VqInput i, CancellationToken ct)
    {
        var q = await _db.Set<VendorQuotation>().Include(x => x.Lines).Include(x => x.Rfq).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (q is null) return NotFound();
        if (!_scope.IsAdmin && q.Rfq!.ProjectId is long __pid && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(__pid)) return NotFound();
        if (q.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "An awarded quotation cannot be edited" });
        // Freeze the quote once its RFQ has an award awaiting approval — otherwise the routed award amount (which
        // set the approval band + approver's limit) could be edited up after routing, evading the authority band.
        if (await _approvals.FindOpenAsync(DocTypes.RfqAward, q.RfqId, ct) is not null)
            return BadRequest(new ProblemDetails { Title = "This quotation's RFQ has an award awaiting approval — it can't be edited until that award is decided or withdrawn." });
        q.VendorId = i.VendorId; q.ValidUntil = i.ValidUntil;
        q.DeliveryDays = i.DeliveryDays; q.WarrantyMonths = i.WarrantyMonths; q.PaymentTerms = i.PaymentTerms?.Trim();
        q.TechnicalCompliance = i.TechnicalCompliance?.Trim(); q.Notes = i.Notes?.Trim();
        q.DiscountPct = i.DiscountPct; q.Freight = i.Freight; q.TaxPct = i.TaxPct;
        Recalc(q, i.Lines);
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Procurement.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var q = await _db.Set<VendorQuotation>().Include(x => x.Lines).Include(x => x.Rfq).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (q is null) return NotFound();
        if (!_scope.IsAdmin && q.Rfq!.ProjectId is long __pid && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(__pid)) return NotFound();
        if (q.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "An awarded quotation cannot be deleted" });
        _db.Set<VendorQuotationLine>().RemoveRange(q.Lines);
        _db.Set<VendorQuotation>().Remove(q); await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}
