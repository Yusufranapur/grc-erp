using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ───────────────────────── Delivery Terms master ─────────────────────────
// Reusable commercial-term lists for quotations (manual entry OR pick from these). Gated on the
// Quotations module — whoever prepares/edits quotations can read + curate the lists.
[ApiController]
[Route("api/v1/delivery-terms")]
public class DeliveryTermsController : ControllerBase
{
    private readonly IAppDbContext _db;
    public DeliveryTermsController(IAppDbContext db) => _db = db;

    public record Dto(long Id, string Value, bool IsActive, int SortOrder);
    public record Input(string Value, bool IsActive, int SortOrder);

    [HttpGet, HasPermission("Quotations.Read")]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var data = await _db.Set<DeliveryTerm>().AsNoTracking().OrderBy(x => x.SortOrder).ThenBy(x => x.Value)
            .Select(x => new Dto(x.Id, x.Value, x.IsActive, x.SortOrder)).ToListAsync(ct);
        return Ok(new { data, page = 1, pageSize = data.Count, total = data.Count });
    }

    [HttpPost, HasPermission("Quotations.Edit")]
    public async Task<IActionResult> Create([FromBody] Input i, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(i.Value)) return BadRequest(new ProblemDetails { Title = "Value is required" });
        var x = new DeliveryTerm { Value = i.Value.Trim(), IsActive = i.IsActive, SortOrder = i.SortOrder };
        _db.Set<DeliveryTerm>().Add(x); await _db.SaveChangesAsync(ct);
        return Ok(new Dto(x.Id, x.Value, x.IsActive, x.SortOrder));
    }

    [HttpPut("{id:long}"), HasPermission("Quotations.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] Input i, CancellationToken ct)
    {
        var x = await _db.Set<DeliveryTerm>().FirstOrDefaultAsync(e => e.Id == id, ct);
        if (x is null) return NotFound();
        x.Value = i.Value.Trim(); x.IsActive = i.IsActive; x.SortOrder = i.SortOrder;
        await _db.SaveChangesAsync(ct);
        return Ok(new Dto(x.Id, x.Value, x.IsActive, x.SortOrder));
    }

    [HttpDelete("{id:long}"), HasPermission("Quotations.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var x = await _db.Set<DeliveryTerm>().FirstOrDefaultAsync(e => e.Id == id, ct);
        if (x is null) return NotFound();
        _db.Set<DeliveryTerm>().Remove(x); await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}

// ───────────────────────── Delivery Period master ─────────────────────────
[ApiController]
[Route("api/v1/delivery-periods")]
public class DeliveryPeriodsController : ControllerBase
{
    private readonly IAppDbContext _db;
    public DeliveryPeriodsController(IAppDbContext db) => _db = db;

    public record Dto(long Id, string Value, bool IsActive, int SortOrder);
    public record Input(string Value, bool IsActive, int SortOrder);

    [HttpGet, HasPermission("Quotations.Read")]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var data = await _db.Set<DeliveryPeriod>().AsNoTracking().OrderBy(x => x.SortOrder).ThenBy(x => x.Value)
            .Select(x => new Dto(x.Id, x.Value, x.IsActive, x.SortOrder)).ToListAsync(ct);
        return Ok(new { data, page = 1, pageSize = data.Count, total = data.Count });
    }

    [HttpPost, HasPermission("Quotations.Edit")]
    public async Task<IActionResult> Create([FromBody] Input i, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(i.Value)) return BadRequest(new ProblemDetails { Title = "Value is required" });
        var x = new DeliveryPeriod { Value = i.Value.Trim(), IsActive = i.IsActive, SortOrder = i.SortOrder };
        _db.Set<DeliveryPeriod>().Add(x); await _db.SaveChangesAsync(ct);
        return Ok(new Dto(x.Id, x.Value, x.IsActive, x.SortOrder));
    }

    [HttpPut("{id:long}"), HasPermission("Quotations.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] Input i, CancellationToken ct)
    {
        var x = await _db.Set<DeliveryPeriod>().FirstOrDefaultAsync(e => e.Id == id, ct);
        if (x is null) return NotFound();
        x.Value = i.Value.Trim(); x.IsActive = i.IsActive; x.SortOrder = i.SortOrder;
        await _db.SaveChangesAsync(ct);
        return Ok(new Dto(x.Id, x.Value, x.IsActive, x.SortOrder));
    }

    [HttpDelete("{id:long}"), HasPermission("Quotations.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var x = await _db.Set<DeliveryPeriod>().FirstOrDefaultAsync(e => e.Id == id, ct);
        if (x is null) return NotFound();
        _db.Set<DeliveryPeriod>().Remove(x); await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}
