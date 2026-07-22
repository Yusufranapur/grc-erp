using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ───────────────────────── Punch List ─────────────────────────
[ApiController]
[Route("api/v1/punch-items")]
public class PunchItemsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly IProjectScope _scope;
    public PunchItemsController(IAppDbContext db, IProjectScope scope) { _db = db; _scope = scope; }

    public record PunchItemDto(long Id, long ProjectId, string? ProjectName, string Description, string? Location,
        long? AssignedToId, string? AssignedToName, PunchStatus Status, string? Photo);
    public record PunchItemInput(long ProjectId, string Description, string? Location, long? AssignedToId, string? Photo);

    private IQueryable<PunchItem> Q() => _db.Set<PunchItem>().Include(p => p.Project).Include(p => p.AssignedTo);
    private static PunchItemDto Map(PunchItem p) => new(p.Id, p.ProjectId, p.Project?.Name, p.Description, p.Location, p.AssignedToId, p.AssignedTo?.FullName, p.Status, p.Photo);

    [HttpGet, HasPermission("PunchList.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(p => p.ProjectId == projectId);
        if (createdById.HasValue) query = query.Where(p => p.CreatedById == createdById);
        if (from.HasValue) query = query.Where(p => p.CreatedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(p => p.CreatedAtUtc < to.Value.AddDays(1));
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(p => p.Description.Contains(q));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => __ids.Contains(x.ProjectId)); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(p => p.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpPost, HasPermission("PunchList.Create")]
    public async Task<IActionResult> Create([FromBody] PunchItemInput i, CancellationToken ct)
    {
        if (!await _db.Set<Project>().AnyAsync(p => p.Id == i.ProjectId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid project" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(i.ProjectId)) return NotFound();
        var p = new PunchItem { ProjectId = i.ProjectId, Description = i.Description, Location = i.Location, AssignedToId = i.AssignedToId, Photo = i.Photo, Status = PunchStatus.Open };
        _db.Set<PunchItem>().Add(p); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == p.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("PunchList.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] PunchItemInput i, CancellationToken ct)
    {
        var p = await _db.Set<PunchItem>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); if (!__ids.Contains(p.ProjectId) || !__ids.Contains(i.ProjectId)) return NotFound(); }
        p.ProjectId = i.ProjectId; p.Description = i.Description; p.Location = i.Location; p.AssignedToId = i.AssignedToId; p.Photo = i.Photo;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("PunchList.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var p = await _db.Set<PunchItem>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(p.ProjectId)) return NotFound();
        _db.Set<PunchItem>().Remove(p); await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("{id:long}/done"), HasPermission("PunchList.Edit")]
    public async Task<IActionResult> Done(long id, CancellationToken ct)
    {
        var p = await _db.Set<PunchItem>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(p.ProjectId)) return NotFound();
        p.Status = PunchStatus.Done; await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }
}
