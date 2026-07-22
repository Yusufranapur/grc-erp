using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// Internal costing — not visible to the client.
[ApiController]
[Route("api/v1/estimations")]
public class EstimationsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly ICurrentUser _current;
    private readonly ISalesScope _scope;
    public EstimationsController(IAppDbContext db, INumberGenerator numbers, ICurrentUser current, ISalesScope scope) { _db = db; _numbers = numbers; _current = current; _scope = scope; }

    public record LineDto(long Id, long? BoqLineId, CostType CostType, string Description, decimal Quantity, decimal UnitCost, decimal Total, long? ItemId);
    public record LineInput(long? BoqLineId, CostType CostType, string Description, decimal Quantity, decimal UnitCost, long? ItemId = null);
    public record EstimationDto(long Id, string EstimationNo, long BoqId, string? BoqNo, DocumentStatus Status, decimal Total, List<LineDto> Lines, string? RowVersion);
    public record EstimationInput(long BoqId, List<LineInput> Lines, string? RowVersion = null);

    private IQueryable<Estimation> Q() => _db.Set<Estimation>().Include(e => e.Boq).Include(e => e.Lines);
    private static EstimationDto Map(Estimation e) => new(e.Id, e.EstimationNo, e.BoqId, e.Boq?.BoqNo, e.Status, e.Total,
        e.Lines.Select(l => new LineDto(l.Id, l.BoqLineId, l.CostType, l.Description, l.Quantity, l.UnitCost, l.Total, l.ItemId)).ToList(),
        Concurrency.Token(e));

    // Reject negative quantities/unit costs — a negative line would understate the estimate total, then flow
    // into quotation UnitCost prefill and the auto-seeded project budget (overstated margin / undersized budget).
    private static string? LineErr(List<LineInput>? lines)
    {
        foreach (var l in lines ?? new())
            if (l.Quantity < 0 || l.UnitCost < 0) return "Estimation quantities and unit costs cannot be negative.";
        return null;
    }

    private void ApplyLines(Estimation e, List<LineInput> lines)
    {
        if (e.Lines.Count > 0) { _db.Set<EstimationLine>().RemoveRange(e.Lines); e.Lines.Clear(); }
        foreach (var l in lines ?? new())
            e.Lines.Add(new EstimationLine { BoqLineId = l.BoqLineId, ItemId = l.ItemId, CostType = l.CostType, Description = l.Description?.Trim() ?? "", Quantity = l.Quantity, UnitCost = l.UnitCost, Total = l.Quantity * l.UnitCost });
        e.Total = e.Lines.Sum(x => x.Total);
    }

    [HttpGet, HasPermission("Estimation.Read")]
    public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] long? boqId, [FromQuery] string? status, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (boqId.HasValue) query = query.Where(e => e.BoqId == boqId);
        if (Enum.TryParse<DocumentStatus>(status, true, out var st)) query = query.Where(e => e.Status == st);
        if (createdById.HasValue) query = query.Where(e => e.CreatedById == createdById);
        if (from.HasValue) query = query.Where(e => e.CreatedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(e => e.CreatedAtUtc < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var uid = _current.UserId ?? 0; var vis = await _scope.VisibleBoqIdsAsync(ct); query = query.Where(e => e.CreatedById == uid || vis.Contains(e.BoqId)); }
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(e => e.EstimationNo.Contains(q));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(e => e.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpGet("{id:long}"), HasPermission("Estimation.Read")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var e = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (!_scope.IsAdmin && e.CreatedById != (_current.UserId ?? 0) && !await _scope.CanSeeBoqAsync(e.BoqId, ct)) return NotFound();
        return Ok(Map(e));
    }

    [HttpPost, HasPermission("Estimation.Create")]
    public async Task<IActionResult> Create([FromBody] EstimationInput input, CancellationToken ct)
    {
        if (!await _db.Set<Boq>().AnyAsync(b => b.Id == input.BoqId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid BOQ" });
        if (LineErr(input.Lines) is { } ce) return BadRequest(new ProblemDetails { Title = ce });
        var e = new Estimation { EstimationNo = await _numbers.NextAsync("ESTIMATION", null, ct), BoqId = input.BoqId, Status = DocumentStatus.Draft };
        ApplyLines(e, input.Lines);
        _db.Set<Estimation>().Add(e);
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == e.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Estimation.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] EstimationInput input, CancellationToken ct)
    {
        var e = await _db.Set<Estimation>().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (!_scope.IsAdmin && e.CreatedById != (_current.UserId ?? 0) && !await _scope.CanSeeBoqAsync(e.BoqId, ct)) return NotFound();   // scope guard (IDOR)
        if (e.Status is not (DocumentStatus.Draft or DocumentStatus.Returned))
            return BadRequest(new ProblemDetails { Title = $"A {e.Status} estimation is locked — only a draft or returned estimation can be edited" });
        if (LineErr(input.Lines) is { } ue) return BadRequest(new ProblemDetails { Title = ue });
        e.BoqId = input.BoqId;
        ApplyLines(e, input.Lines);
        Concurrency.Stamp(_db, e, input.RowVersion);   // stale edit → 409 via DbExceptionMiddleware
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Estimation.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var e = await _db.Set<Estimation>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (!_scope.IsAdmin && e.CreatedById != (_current.UserId ?? 0) && !await _scope.CanSeeBoqAsync(e.BoqId, ct)) return NotFound();   // scope guard (IDOR)
        if (e.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "An approved estimation cannot be deleted" });
        _db.Set<Estimation>().Remove(e);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    // ── Optional maker-checker (G2/D6): formalizes WHICH estimate is authoritative for quotation costing.
    //    Direct approve like GRNs (no matrix routing — internal worksheet, not a money document); the save
    //    interceptor stamps the DocumentApproval and notifies the owner on Status→Approved/Rejected/Returned. ──

    [HttpPost("{id:long}/submit"), HasPermission("Estimation.Edit")]
    public async Task<IActionResult> Submit(long id, CancellationToken ct)
    {
        var e = await _db.Set<Estimation>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (!_scope.IsAdmin && e.CreatedById != (_current.UserId ?? 0) && !await _scope.CanSeeBoqAsync(e.BoqId, ct)) return NotFound();   // scope guard (IDOR)
        if (e.Status is not (DocumentStatus.Draft or DocumentStatus.Returned))
            return BadRequest(new ProblemDetails { Title = $"Cannot submit a {e.Status} estimation" });
        e.Status = DocumentStatus.Submitted;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/approve"), HasPermission("Estimation.Approve")]
    public async Task<IActionResult> Approve(long id, CancellationToken ct)
    {
        var e = await _db.Set<Estimation>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (e.Status != DocumentStatus.Submitted) return BadRequest(new ProblemDetails { Title = $"Only a submitted estimation can be approved (this one is {e.Status})" });
        if (Sod.BlocksSelfApproval(_current, e.CreatedById))
            return StatusCode(403, new ProblemDetails { Title = "You cannot approve an estimation you created (segregation of duties)", Status = 403 });
        e.Status = DocumentStatus.Approved;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/return"), HasPermission("Estimation.Approve")]
    public async Task<IActionResult> Return(long id, CancellationToken ct)
    {
        var e = await _db.Set<Estimation>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (e.Status != DocumentStatus.Submitted) return BadRequest(new ProblemDetails { Title = $"Only a submitted estimation can be returned (this one is {e.Status})" });
        e.Status = DocumentStatus.Returned;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }
}
