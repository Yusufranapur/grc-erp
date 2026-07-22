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
[Route("api/v1/boqs")]
public class BoqController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly ICurrentUser _current;
    private readonly IApprovalEngine _approvals;
    private readonly IApprovalFinalizer _finalizer;
    private readonly ISalesScope _scope;
    public BoqController(IAppDbContext db, INumberGenerator numbers, ICurrentUser current, IApprovalEngine approvals, IApprovalFinalizer finalizer, ISalesScope scope)
    { _db = db; _numbers = numbers; _current = current; _approvals = approvals; _finalizer = finalizer; _scope = scope; }

    public record LineDto(long Id, int ItemNo, string Description, string? Unit, decimal Quantity, decimal? Rate, decimal? Amount, long? CostCodeId, CostType? CostType, long? ItemId);
    public record LineInput(string Description, string? Unit, decimal Quantity, decimal? Rate, long? CostCodeId, CostType? CostType, long? ItemId = null);
    public record BoqDto(long Id, string BoqNo, long InquiryId, string? InquiryName, long ClientId, string? ClientName, string? ClientRefNo,
        int Revision, DocumentStatus Status, decimal Total, List<LineDto> Lines, string? RowVersion);
    public record BoqInput(long InquiryId, List<LineInput> Lines, string? RowVersion = null);
    public record ReviseInput(string? Reason);
    public record RevisionDto(long Id, int Revision, string? Reason, DateTime CreatedAtUtc, string? SnapshotJson);

    private IQueryable<Boq> Q() => _db.Set<Boq>().Include(b => b.Inquiry).Include(b => b.Client).Include(b => b.Lines);

    private static BoqDto Map(Boq b) => new(b.Id, b.BoqNo, b.InquiryId, b.Inquiry?.ProjectName, b.ClientId, b.Client?.Name, b.Client?.ClientCode,
        b.Revision, b.Status, b.Total,
        b.Lines.OrderBy(l => l.ItemNo).Select(l => new LineDto(l.Id, l.ItemNo, l.Description, l.Unit, l.Quantity, l.Rate, l.Amount, l.CostCodeId, l.CostType, l.ItemId)).ToList(),
        Concurrency.Token(b));

    private static string? LinesError(List<LineInput>? lines)
    {
        if (lines is null || lines.Count == 0) return "Add at least one BOQ line.";
        foreach (var l in lines)
        {
            if (string.IsNullOrWhiteSpace(l.Description)) return "Every BOQ line needs a description.";
            if (l.Quantity <= 0) return "Every BOQ line quantity must be greater than zero.";
            if (l.Rate is < 0) return "A BOQ line rate cannot be negative.";
        }
        return null;
    }

    private void ApplyLines(Boq b, List<LineInput> lines)
    {
        // Replace lines: explicitly delete the old rows first (FK is Restrict → a plain Clear() would try to null
        // the required BoqLine.BoqId and throw "association severed"). RemoveRange marks them Deleted instead.
        if (b.Lines.Count > 0) { _db.Set<BoqLine>().RemoveRange(b.Lines); b.Lines.Clear(); }
        var i = 1;
        foreach (var l in lines ?? new())
        {
            var amount = (l.Rate ?? 0) * l.Quantity;
            b.Lines.Add(new BoqLine { ItemNo = i++, ItemId = l.ItemId, Description = l.Description?.Trim() ?? "", Unit = l.Unit?.Trim(), Quantity = l.Quantity, Rate = l.Rate, Amount = l.Rate.HasValue ? amount : null, CostCodeId = l.CostCodeId, CostType = l.CostType });
        }
        b.Total = b.Lines.Sum(x => x.Amount ?? 0);
    }

    [HttpGet, HasPermission("Boq.Read")]
    public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] long? inquiryId, [FromQuery] string? status, [FromQuery] long? clientId, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (inquiryId.HasValue) query = query.Where(b => b.InquiryId == inquiryId);
        if (Enum.TryParse<DocumentStatus>(status, true, out var st)) query = query.Where(b => b.Status == st);
        if (clientId.HasValue) query = query.Where(b => b.ClientId == clientId);
        if (createdById.HasValue) query = query.Where(b => b.CreatedById == createdById);
        if (from.HasValue) query = query.Where(b => b.CreatedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(b => b.CreatedAtUtc < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var uid = _current.UserId ?? 0; var vis = await _scope.VisibleInquiryIdsAsync(ct); query = query.Where(b => b.CreatedById == uid || vis.Contains(b.InquiryId)); }
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(b => b.BoqNo.Contains(q));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(b => b.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpGet("{id:long}"), HasPermission("Boq.Read")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var b = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (b is null || !await _scope.CanSeeBoqAsync(id, ct)) return NotFound();
        return Ok(Map(b));
    }

    /// <summary>Branded PDF via the centralized document engine.</summary>
    [HttpGet("{id:long}/pdf"), HasPermission("Boq.Read")]
    public async Task<IActionResult> Pdf(long id, [FromQuery] string? copy, [FromServices] IDocumentEngine engine, CancellationToken ct)
    {
        var audience = DocumentAudience.Parse(copy);
        if (DocumentAudience.Profiles[audience].InternalPermRequired && !DocumentAudience.CanInternal(User)) return Forbid();
        var b = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (b is null || !await _scope.CanSeeBoqAsync(id, ct)) return NotFound();
        var dto = Map(b);
        var f = (decimal? d) => DocumentSupport.F(d);
        var model = new DocumentModel
        {
            DocType = "Bill of Quantities", Title = "BILL OF QUANTITIES", DocNo = dto.BoqNo, Revision = dto.Revision,
            Status = b.Status.ToString(),
            Meta = new() { new("Client", dto.ClientName ?? ""), new("Project", dto.InquiryName ?? ""), new("Date", GRC.Web.Services.AppTime.Fmt(b.CreatedAtUtc, "dd-MMM-yyyy")), new("Status", b.Status.ToString()) },
            Table = new DocTable
            {
                // BOQ is a scope & quantities document — pricing (cost + client rate) lives on the quotation.
                Columns = new() { new("#", 0.5f), new("Description", 5f), new("Unit", 1.2f), new("Qty", 1.2f, true) },
                Rows = dto.Lines.Select((l, i) => new[] { (i + 1).ToString(), l.Description, l.Unit ?? "", f(l.Quantity) }).ToList(),
            },
            VerifyUrl = DocumentSupport.VerifyUrl(Request, "Boq", id, dto.Revision),
            Stamp = b.Status == DocumentStatus.Approved ? await DocumentSupport.StampAsync(_db, "Boq", id, ct) : null,
        };
        await DocumentAudience.ApplyAsync(_db, model, audience, "Boq", id, b, ct);
        return File(engine.Render(model), "application/pdf", $"{dto.BoqNo}{DocumentAudience.Profiles[audience].FileSuffix}.pdf");
    }

    [HttpPost, HasPermission("Boq.Create")]
    public async Task<IActionResult> Create([FromBody] BoqInput input, CancellationToken ct)
    {
        var inq = await _db.Set<Inquiry>().FirstOrDefaultAsync(i => i.Id == input.InquiryId, ct);
        if (inq is null) return BadRequest(new ProblemDetails { Title = "Select a valid inquiry" });
        if (LinesError(input.Lines) is { } le) return BadRequest(new ProblemDetails { Title = le });
        var b = new Boq { BoqNo = await _numbers.NextAsync("BOQ", null, ct), InquiryId = inq.Id, ClientId = inq.ClientId, Revision = 1, Status = DocumentStatus.Draft };
        ApplyLines(b, input.Lines);
        _db.Set<Boq>().Add(b);
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == b.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Boq.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] BoqInput input, CancellationToken ct)
    {
        var b = await _db.Set<Boq>().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (b is null) return NotFound();
        if (!await _scope.CanSeeBoqAsync(id, ct)) return NotFound();
        if (b.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = "Only a draft or returned BOQ can be edited — a submitted BOQ is locked while it awaits approval (maker-checker); an approved BOQ needs a revision." });
        if (LinesError(input.Lines) is { } le) return BadRequest(new ProblemDetails { Title = le });
        // Re-lining a BOQ whose lines a quotation/estimation still references would orphan those FK'd lines (Restrict → crash).
        // Revise() severs those soft links (after snapshotting the prior revision), so a revised draft edits cleanly.
        var refIds = await _db.Set<BoqLine>().Where(l => l.BoqId == id).Select(l => l.Id).ToListAsync(ct);
        if (refIds.Count > 0 && (await _db.Set<QuotationLine>().AnyAsync(ql => ql.BoqLineId != null && refIds.Contains(ql.BoqLineId.Value), ct)
                              || await _db.Set<EstimationLine>().AnyAsync(el => el.BoqLineId != null && refIds.Contains(el.BoqLineId.Value), ct)))
            return BadRequest(new ProblemDetails { Title = "This BOQ's lines are referenced by a quotation/estimation — create a revision instead of editing it" });
        var inq = await _db.Set<Inquiry>().FirstOrDefaultAsync(i => i.Id == input.InquiryId, ct);
        if (inq is null) return BadRequest(new ProblemDetails { Title = "Select a valid inquiry" });
        b.InquiryId = inq.Id; b.ClientId = inq.ClientId;
        ApplyLines(b, input.Lines);
        Concurrency.Stamp(_db, b, input.RowVersion);   // stale edit → 409 via DbExceptionMiddleware
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Boq.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var b = await _db.Set<Boq>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (b is null) return NotFound();
        if (!await _scope.CanSeeBoqAsync(id, ct)) return NotFound();
        if (b.Status == DocumentStatus.Approved)
            return BadRequest(new ProblemDetails { Title = "An approved BOQ cannot be deleted." });
        await ApprovalCleanup.CancelOpenAsync(_db, DocTypes.Boq, id, ct);   // don't orphan an open approval request
        _db.Set<Boq>().Remove(b);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Open a new revision of a locked BOQ: snapshot the current version to history, bump Revision, return it to Draft so it can be edited.</summary>
    [HttpPost("{id:long}/revise"), HasPermission("Boq.Edit")]
    public async Task<IActionResult> Revise(long id, [FromBody] ReviseInput? input, CancellationToken ct)
    {
        var b = await _db.Set<Boq>().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (b is null) return NotFound();
        var hasDownstream = await _db.Set<Quotation>().AnyAsync(q => q.BoqId == id, ct) || await _db.Set<Estimation>().AnyAsync(e => e.BoqId == id, ct);
        if (b.Status != DocumentStatus.Approved && !hasDownstream)
            return BadRequest(new ProblemDetails { Title = "Only an approved BOQ (or one that already has a quotation/estimation) needs a revision — a draft can be edited directly" });

        // 1) Snapshot the current revision to immutable history.
        var snapshot = JsonSerializer.Serialize(new
        {
            b.Revision, b.Status, b.Total,
            Lines = b.Lines.OrderBy(l => l.ItemNo).Select(l => new { l.ItemNo, l.Description, l.Unit, l.Quantity, l.Rate, l.Amount, l.CostCodeId, l.CostType }),
        });
        _db.Set<BoqRevision>().Add(new BoqRevision { BoqId = b.Id, Revision = b.Revision, SnapshotJson = snapshot, Reason = input?.Reason?.Trim(), CreatedAtUtc = DateTime.UtcNow });

        // 2) Sever the soft links from downstream lines to this revision's BOQ lines, so re-lining the draft won't
        //    orphan FK'd rows — but ONLY for lines whose parent is not APPROVED. An approved/won quotation's lineage
        //    is historical truth; severing it would silently break RFQ↔quotation cost sync and BOQ-vs-actual for that
        //    project (QA M-8). Approved lines keep their BoqLineId.
        var lineIds = b.Lines.Select(l => l.Id).ToList();
        if (lineIds.Count > 0)
        {
            foreach (var ql in await _db.Set<QuotationLine>().Where(x => x.BoqLineId != null && lineIds.Contains(x.BoqLineId.Value) && x.Quotation!.Status != DocumentStatus.Approved).ToListAsync(ct)) ql.BoqLineId = null;
            foreach (var el in await _db.Set<EstimationLine>().Where(x => x.BoqLineId != null && lineIds.Contains(x.BoqLineId.Value) && x.Estimation!.Status != DocumentStatus.Approved).ToListAsync(ct)) el.BoqLineId = null;
        }

        // 3) Advance the live record to the new revision, editable again.
        b.Revision += 1;
        b.Status = DocumentStatus.Draft;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    /// <summary>Revision history (prior versions snapshotted on each /revise), newest first.</summary>
    [HttpGet("{id:long}/revisions"), HasPermission("Boq.Read")]
    public async Task<IActionResult> Revisions(long id, CancellationToken ct)
    {
        // Scope guard (M-2): revision snapshots carry full line pricing — gate like the record itself, not just existence.
        if (!await _scope.CanSeeBoqAsync(id, ct)) return NotFound();
        var data = await _db.Set<BoqRevision>().AsNoTracking().Where(r => r.BoqId == id)
            .OrderByDescending(r => r.Revision)
            .Select(r => new RevisionDto(r.Id, r.Revision, r.Reason, r.CreatedAtUtc, r.SnapshotJson)).ToListAsync(ct);
        return Ok(new { data, page = 1, pageSize = data.Count, total = data.Count });
    }

    // ── Document workflow — routed through the central approval engine (matrix + SoD + Super-Admin bypass). ──
    [HttpPost("{id:long}/submit"), HasPermission("Boq.Edit")]
    public async Task<IActionResult> Submit(long id, CancellationToken ct)
    {
        var b = await _db.Set<Boq>().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (b is null) return NotFound();
        if (!await _scope.CanSeeBoqAsync(id, ct)) return NotFound();
        if (b.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = $"Cannot submit a {b.Status} BOQ" });
        if (b.Lines.Count == 0) return BadRequest(new ProblemDetails { Title = "Add at least one line before submitting the BOQ" });
        // NOTE: BOQ lines do NOT need cost codes here — a BOQ is pre-project scope/quantities; cost codes are
        // assigned automatically downstream when the budget is generated from the quotation's line costs.
        b.Status = DocumentStatus.Submitted;
        await _db.SaveChangesAsync(ct);
        await _approvals.RouteAsync(DocTypes.Boq, b.Id, null, b.Total, _current.UserId ?? b.CreatedById ?? 0, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/approve"), HasPermission("Boq.Approve")]
    public async Task<IActionResult> Approve(long id, CancellationToken ct)
    {
        var b = await _db.Set<Boq>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (b is null) return NotFound();
        if (b.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted BOQ can be approved" });
        // Routed multi-step approval drives the engine (SoD + steps + Super-Admin bypass enforced there).
        var req = await _approvals.FindOpenAsync(DocTypes.Boq, id, ct);
        if (req is not null)
        {
            var r = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Approve, null, null, ct);
            if (!r.Success) return StatusCode(r.Status, new ProblemDetails { Title = r.Error, Status = r.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        // Legacy single-step (no matrix rule matched at submit) — Sod exempts Super Admin.
        if (Sod.BlocksSelfApproval(_current, b.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot approve a BOQ you created", Status = 403 });
        await _finalizer.FinalizeAsync(DocTypes.Boq, id, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/reject"), HasPermission("Boq.Approve")]
    public async Task<IActionResult> Reject(long id, CancellationToken ct)
    {
        var b = await _db.Set<Boq>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (b is null) return NotFound();
        if (b.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted BOQ can be rejected" });
        var req = await _approvals.FindOpenAsync(DocTypes.Boq, id, ct);
        if (req is not null)
        {
            var r = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Reject, null, null, ct);
            if (!r.Success) return StatusCode(r.Status, new ProblemDetails { Title = r.Error, Status = r.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        b.Status = DocumentStatus.Rejected;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/return"), HasPermission("Boq.Approve")]
    public async Task<IActionResult> Return(long id, CancellationToken ct)
    {
        var b = await _db.Set<Boq>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (b is null) return NotFound();
        if (b.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted BOQ can be returned" });
        var req = await _approvals.FindOpenAsync(DocTypes.Boq, id, ct);
        if (req is not null)
        {
            var r = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Return, null, null, ct);
            if (!r.Success) return StatusCode(r.Status, new ProblemDetails { Title = r.Error, Status = r.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        b.Status = DocumentStatus.Returned;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }
}
