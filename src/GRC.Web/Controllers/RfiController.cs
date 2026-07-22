using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ───────────────────────── RFIs (Requests for Information) ─────────────────────────
[ApiController]
[Route("api/v1/rfis")]
public class RfiController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly ICurrentUser _current;
    private readonly IProjectScope _scope;
    public RfiController(IAppDbContext db, INumberGenerator numbers, ICurrentUser current, IProjectScope scope)
    { _db = db; _numbers = numbers; _current = current; _scope = scope; }

    public record RfiDto(long Id, string RfiNo, long ProjectId, string? ProjectName, string Subject, string Question,
        long? AssignedToId, string? AssignedToName, DateTime? DueDate, RfiStatus Status, string? Answer, string? AnsweredByName, DateTime? AnsweredDate);
    public record RfiInput(long ProjectId, string Subject, string Question, long? AssignedToId, DateTime? DueDate);
    public record AnswerInput(string Answer);

    private IQueryable<Rfi> Q() => _db.Set<Rfi>().Include(r => r.Project).Include(r => r.AssignedTo).Include(r => r.AnsweredBy);
    private static RfiDto Map(Rfi r) => new(r.Id, r.RfiNo, r.ProjectId, r.Project?.Name, r.Subject, r.Question, r.AssignedToId, r.AssignedTo?.FullName, r.DueDate, r.Status, r.Answer, r.AnsweredBy?.FullName, r.AnsweredDate);

    [HttpGet, HasPermission("Rfi.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(r => r.ProjectId == projectId);
        if (createdById.HasValue) query = query.Where(r => r.CreatedById == createdById);
        if (from.HasValue) query = query.Where(r => r.CreatedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(r => r.CreatedAtUtc < to.Value.AddDays(1));
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(r => r.RfiNo.Contains(q) || r.Subject.Contains(q));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => __ids.Contains(x.ProjectId)); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(r => r.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpGet("{id:long}"), HasPermission("Rfi.Read")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var r = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(r.ProjectId)) return NotFound();
        return Ok(Map(r));
    }

    [HttpPost, HasPermission("Rfi.Create")]
    public async Task<IActionResult> Create([FromBody] RfiInput i, CancellationToken ct)
    {
        if (!await _db.Set<Project>().AnyAsync(p => p.Id == i.ProjectId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid project" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(i.ProjectId)) return NotFound();
        var r = new Rfi { RfiNo = await _numbers.NextAsync("RFI", null, ct), ProjectId = i.ProjectId, Subject = i.Subject, Question = i.Question, AssignedToId = i.AssignedToId, DueDate = i.DueDate, Status = RfiStatus.Open };
        _db.Set<Rfi>().Add(r); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == r.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Rfi.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] RfiInput i, CancellationToken ct)
    {
        var r = await _db.Set<Rfi>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); if (!__ids.Contains(r.ProjectId) || !__ids.Contains(i.ProjectId)) return NotFound(); }
        r.ProjectId = i.ProjectId; r.Subject = i.Subject; r.Question = i.Question; r.AssignedToId = i.AssignedToId; r.DueDate = i.DueDate;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Rfi.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var r = await _db.Set<Rfi>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(r.ProjectId)) return NotFound();
        _db.Set<Rfi>().Remove(r); await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("{id:long}/answer"), HasPermission("Rfi.Edit")]
    public async Task<IActionResult> Answer(long id, [FromBody] AnswerInput i, CancellationToken ct)
    {
        var r = await _db.Set<Rfi>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(r.ProjectId)) return NotFound();
        r.Answer = i.Answer; r.AnsweredById = _current.UserId; r.AnsweredDate = DateTime.UtcNow; r.Status = RfiStatus.Answered;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/close"), HasPermission("Rfi.Edit")]
    public async Task<IActionResult> Close(long id, CancellationToken ct)
    {
        var r = await _db.Set<Rfi>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(r.ProjectId)) return NotFound();
        r.Status = RfiStatus.Closed;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }
}
