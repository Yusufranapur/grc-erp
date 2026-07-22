using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// Project risk register. Severity = Likelihood × Impact (both 1–5) drives the heat ranking.
[ApiController]
[Route("api/v1/risks")]
public class RisksController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly IProjectScope _scope;
    public RisksController(IAppDbContext db, INumberGenerator numbers, IProjectScope scope) { _db = db; _numbers = numbers; _scope = scope; }

    public record ActionDto(long Id, string Description, long? AssignedToId, string? AssignedToName, DateTime? DueDate, bool IsDone);
    public record ActionInput(string Description, long? AssignedToId, DateTime? DueDate, bool IsDone);
    public record RiskDto(long Id, string RiskNo, long ProjectId, string? ProjectName, string Description, int Likelihood, int Impact, int Severity,
        string? MitigationPlan, long? OwnerId, string? OwnerName, RiskStatus Status, List<ActionDto> Actions);
    public record RiskInput(long ProjectId, string Description, int Likelihood, int Impact, string? MitigationPlan, long? OwnerId, RiskStatus Status, List<ActionInput> Actions);

    private IQueryable<Risk> Q() => _db.Set<Risk>().Include(r => r.Project).Include(r => r.Owner).Include(r => r.Actions).ThenInclude(a => a.AssignedTo);
    private static RiskDto Map(Risk r) => new(r.Id, r.RiskNo, r.ProjectId, r.Project?.Name, r.Description, r.Likelihood, r.Impact, r.Severity,
        r.MitigationPlan, r.OwnerId, r.Owner?.FullName, r.Status,
        r.Actions.Select(a => new ActionDto(a.Id, a.Description, a.AssignedToId, a.AssignedTo?.FullName, a.DueDate, a.IsDone)).ToList());

    private static void Apply(Risk r, RiskInput i)
    {
        r.Description = i.Description?.Trim() ?? "";
        r.Likelihood = Math.Clamp(i.Likelihood <= 0 ? 1 : i.Likelihood, 1, 5);
        r.Impact = Math.Clamp(i.Impact <= 0 ? 1 : i.Impact, 1, 5);
        r.Severity = r.Likelihood * r.Impact;                  // auto heat score
        r.MitigationPlan = i.MitigationPlan?.Trim();
        r.OwnerId = i.OwnerId;
        r.Status = i.Status;
        r.Actions.Clear();
        foreach (var a in i.Actions ?? new())
            r.Actions.Add(new RiskAction { Description = a.Description?.Trim() ?? "", AssignedToId = a.AssignedToId, DueDate = a.DueDate, IsDone = a.IsDone });
    }

    [HttpGet, HasPermission("Risk.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(r => r.ProjectId == projectId);
        if (createdById.HasValue) query = query.Where(r => r.CreatedById == createdById);
        if (from.HasValue) query = query.Where(r => r.CreatedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(r => r.CreatedAtUtc < to.Value.AddDays(1));
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(r => r.RiskNo.Contains(q) || r.Description.Contains(q));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => __ids.Contains(x.ProjectId)); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(r => r.Severity).ThenByDescending(r => r.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpGet("{id:long}"), HasPermission("Risk.Read")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var r = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(r.ProjectId)) return NotFound();
        return Ok(Map(r));
    }

    [HttpPost, HasPermission("Risk.Create")]
    public async Task<IActionResult> Create([FromBody] RiskInput i, CancellationToken ct)
    {
        if (!await _db.Set<Project>().AnyAsync(p => p.Id == i.ProjectId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid project" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(i.ProjectId)) return NotFound();
        var r = new Risk { RiskNo = await _numbers.NextAsync("RISK", null, ct), ProjectId = i.ProjectId, Status = RiskStatus.Open };
        Apply(r, i);
        _db.Set<Risk>().Add(r); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == r.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Risk.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] RiskInput i, CancellationToken ct)
    {
        var r = await _db.Set<Risk>().Include(x => x.Actions).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(r.ProjectId)) return NotFound();
        Apply(r, i);
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Risk.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var r = await _db.Set<Risk>().Include(x => x.Actions).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(r.ProjectId)) return NotFound();
        _db.Set<RiskAction>().RemoveRange(r.Actions);   // clear children first (Restrict FK)
        _db.Set<Risk>().Remove(r); await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}
