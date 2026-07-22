using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ───────────────────────── Progress ─────────────────────────
[ApiController]
[Route("api/v1/progress-updates")]
public class ProgressController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly IProjectScope _scope;
    public ProgressController(IAppDbContext db, INumberGenerator numbers, IProjectScope scope) { _db = db; _numbers = numbers; _scope = scope; }

    public record ProgressDto(long Id, string ProgressNo, long ProjectId, string? ProjectName, DateTime AsOfDate,
        decimal PhysicalPct, decimal FinancialPct, decimal PlannedValue, decimal EarnedValue, decimal ActualCost, string? Notes);
    public record ProgressInput(long ProjectId, DateTime AsOfDate, decimal PhysicalPct, decimal FinancialPct, decimal PlannedValue, decimal EarnedValue, decimal ActualCost, string? Notes);

    private IQueryable<ProgressUpdate> Q() => _db.Set<ProgressUpdate>().Include(p => p.Project);
    private static ProgressDto Map(ProgressUpdate p) => new(p.Id, p.ProgressNo, p.ProjectId, p.Project?.Name, p.AsOfDate, p.PhysicalPct, p.FinancialPct, p.PlannedValue, p.EarnedValue, p.ActualCost, p.Notes);

    // SINGLE-WRITER POLICY (Phase 5): when the project has a WBS, the weighted task roll-up OWNS the
    // physical % (ProjectTasksController.RecomputeProgressAsync) and a progress update only drives the
    // financial % — the two writers no longer clobber each other. Without a WBS, the latest progress
    // update drives both figures (as before).
    private async Task SyncProject(long projectId, CancellationToken ct)
    {
        var latest = await _db.Set<ProgressUpdate>().Where(p => p.ProjectId == projectId).OrderByDescending(p => p.AsOfDate).ThenByDescending(p => p.Id).FirstOrDefaultAsync(ct);
        var project = await _db.Set<Project>().FirstOrDefaultAsync(p => p.Id == projectId, ct);
        if (project is null) return;
        var hasWbs = await _db.Set<ProjectTask>().AnyAsync(t => t.ProjectId == projectId, ct);
        if (latest is null) { project.FinancialProgressPct = 0; if (!hasWbs) project.PhysicalProgressPct = 0; return; } // last update deleted
        if (!hasWbs) project.PhysicalProgressPct = latest.PhysicalPct;
        project.FinancialProgressPct = latest.FinancialPct;
    }

    [HttpGet, HasPermission("Progress.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(p => p.ProjectId == projectId);
        if (createdById.HasValue) query = query.Where(p => p.CreatedById == createdById);
        if (from.HasValue) query = query.Where(p => p.CreatedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(p => p.CreatedAtUtc < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(p => __ids.Contains(p.ProjectId)); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(p => p.AsOfDate).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpPost, HasPermission("Progress.Create")]
    public async Task<IActionResult> Create([FromBody] ProgressInput input, CancellationToken ct)
    {
        if (!await _db.Set<Project>().AnyAsync(p => p.Id == input.ProjectId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid project" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(input.ProjectId)) return NotFound();
        var p = new ProgressUpdate { ProgressNo = await _numbers.NextAsync("PROGRESS", null, ct), ProjectId = input.ProjectId, AsOfDate = input.AsOfDate == default ? DateTime.UtcNow : input.AsOfDate, PhysicalPct = input.PhysicalPct, FinancialPct = input.FinancialPct, PlannedValue = input.PlannedValue, EarnedValue = input.EarnedValue, ActualCost = input.ActualCost, Notes = input.Notes };
        _db.Set<ProgressUpdate>().Add(p);
        await _db.SaveChangesAsync(ct);
        await SyncProject(input.ProjectId, ct);
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == p.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Progress.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] ProgressInput input, CancellationToken ct)
    {
        var p = await _db.Set<ProgressUpdate>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(p.ProjectId)) return NotFound();
        p.AsOfDate = input.AsOfDate; p.PhysicalPct = input.PhysicalPct; p.FinancialPct = input.FinancialPct; p.PlannedValue = input.PlannedValue; p.EarnedValue = input.EarnedValue; p.ActualCost = input.ActualCost; p.Notes = input.Notes;
        await _db.SaveChangesAsync(ct);
        await SyncProject(p.ProjectId, ct);
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Progress.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var p = await _db.Set<ProgressUpdate>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(p.ProjectId)) return NotFound();
        var projectId = p.ProjectId;
        _db.Set<ProgressUpdate>().Remove(p);
        await _db.SaveChangesAsync(ct);
        await SyncProject(projectId, ct);   // deleting an update must re-sync the project figures too
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}

// ───────────────────────── WBS / Tasks (hierarchy + weighted progress roll-up) ─────────────────────────
[ApiController]
[Route("api/v1/project-tasks")]
public class ProjectTasksController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly IProjectScope _scope;
    public ProjectTasksController(IAppDbContext db, IProjectScope scope) { _db = db; _scope = scope; }

    public record TaskDto(long Id, long ProjectId, string? ProjectName, long? ParentTaskId, string? WbsCode, string Name,
        decimal Weightage, DateTime? PlannedStart, DateTime? PlannedEnd, decimal PercentComplete, long? AssignedToId, string? AssignedToName);
    public record TaskInput(long ProjectId, long? ParentTaskId, string? WbsCode, string Name, decimal Weightage,
        DateTime? PlannedStart, DateTime? PlannedEnd, decimal PercentComplete, long? AssignedToId);

    private IQueryable<ProjectTask> Q() => _db.Set<ProjectTask>().Include(t => t.Project).Include(t => t.AssignedTo);
    private static TaskDto Map(ProjectTask t) => new(t.Id, t.ProjectId, t.Project?.Name, t.ParentTaskId, t.WbsCode, t.Name,
        t.Weightage, t.PlannedStart, t.PlannedEnd, t.PercentComplete, t.AssignedToId, t.AssignedTo?.FullName);

    // A leaf's progress is its entered %; a parent's is the weightage-weighted average of its children's roll-up
    // (equal weights when no weightage is set). This is the Primavera weighted-progress model.
    private static decimal RolledUp(ProjectTask t, ILookup<long?, ProjectTask> byParent)
    {
        var kids = byParent[t.Id].ToList();
        if (kids.Count == 0) return Math.Clamp(t.PercentComplete, 0m, 100m);
        var w = kids.Sum(c => c.Weightage);
        return w > 0 ? kids.Sum(c => c.Weightage * RolledUp(c, byParent)) / w : kids.Average(c => RolledUp(c, byParent));
    }
    private static decimal ProjectProgress(List<ProjectTask> tasks)
    {
        if (tasks.Count == 0) return 0;
        var byParent = tasks.ToLookup(t => t.ParentTaskId);
        var roots = byParent[(long?)null].ToList();
        if (roots.Count == 0) return 0;
        var w = roots.Sum(r => r.Weightage);
        return w > 0 ? roots.Sum(r => r.Weightage * RolledUp(r, byParent)) / w : roots.Average(r => RolledUp(r, byParent));
    }
    // Persist the project's physical progress from its WBS — this is what drives EV on the S-curve.
    // Single-writer policy (Phase 5): while tasks exist, the roll-up is the ONLY physical-% writer;
    // when the last task is deleted, ownership falls back to the latest progress update.
    private async Task RecomputeProgressAsync(long projectId, CancellationToken ct)
    {
        var tasks = await _db.Set<ProjectTask>().Where(t => t.ProjectId == projectId).ToListAsync(ct);
        var project = await _db.Set<Project>().FirstOrDefaultAsync(p => p.Id == projectId, ct);
        if (project is null) return;
        if (tasks.Count > 0) { project.PhysicalProgressPct = Math.Round(ProjectProgress(tasks), 2); return; }
        var latest = await _db.Set<ProgressUpdate>().Where(p => p.ProjectId == projectId)
            .OrderByDescending(p => p.AsOfDate).ThenByDescending(p => p.Id).FirstOrDefaultAsync(ct);
        project.PhysicalProgressPct = latest?.PhysicalPct ?? 0;
    }

    [HttpGet, HasPermission("Projects.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] int page = 1, [FromQuery] int pageSize = 200, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(t => __ids.Contains(t.ProjectId)); }
        if (projectId.HasValue) query = query.Where(t => t.ProjectId == projectId);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(t => t.WbsCode).ThenBy(t => t.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    /// <summary>Full WBS tree with weighted rolled-up progress per node and the project roll-up.</summary>
    [HttpGet("wbs"), HasPermission("Projects.Read")]
    public async Task<IActionResult> Wbs([FromQuery] long projectId, CancellationToken ct)
    {
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(projectId)) return NotFound();
        var tasks = await Q().AsNoTracking().Where(t => t.ProjectId == projectId).ToListAsync(ct);
        var byParent = tasks.ToLookup(t => t.ParentTaskId);
        List<object> Build(long? parentId) => byParent[parentId].OrderBy(t => t.WbsCode).ThenBy(t => t.Id).Select(t => (object)new
        {
            t.Id, t.Name, t.WbsCode, t.Weightage, t.ParentTaskId,
            ownPct = Math.Round(t.PercentComplete, 2),
            rolledUpPct = Math.Round(RolledUp(t, byParent), 2),
            isLeaf = !byParent[t.Id].Any(),
            plannedStart = t.PlannedStart, plannedEnd = t.PlannedEnd, assignedToName = t.AssignedTo?.FullName,
            children = Build(t.Id),
        }).ToList();
        return Ok(new { projectId, physicalProgressPct = Math.Round(ProjectProgress(tasks), 2), tree = Build(null) });
    }

    [HttpPost, HasPermission("Projects.Edit")]
    public async Task<IActionResult> Create([FromBody] TaskInput input, CancellationToken ct)
    {
        if (!await _db.Set<Project>().AnyAsync(p => p.Id == input.ProjectId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid project" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(input.ProjectId)) return NotFound();
        if (input.ParentTaskId is { } pid && !await _db.Set<ProjectTask>().AnyAsync(t => t.Id == pid && t.ProjectId == input.ProjectId, ct))
            return BadRequest(new ProblemDetails { Title = "Parent task must belong to the same project" });
        var t = new ProjectTask { ProjectId = input.ProjectId, ParentTaskId = input.ParentTaskId, WbsCode = input.WbsCode?.Trim(), Name = input.Name?.Trim() ?? "", Weightage = Math.Max(0, input.Weightage), PlannedStart = input.PlannedStart, PlannedEnd = input.PlannedEnd, PercentComplete = Math.Clamp(input.PercentComplete, 0m, 100m), AssignedToId = input.AssignedToId };
        _db.Set<ProjectTask>().Add(t);
        await _db.SaveChangesAsync(ct);
        await RecomputeProgressAsync(input.ProjectId, ct);
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == t.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Projects.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] TaskInput input, CancellationToken ct)
    {
        var t = await _db.Set<ProjectTask>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(t.ProjectId)) return NotFound();
        if (input.ParentTaskId == id) return BadRequest(new ProblemDetails { Title = "A task cannot be its own parent" });
        if (input.ParentTaskId is { } pid)
        {
            if (!await _db.Set<ProjectTask>().AnyAsync(x => x.Id == pid && x.ProjectId == t.ProjectId, ct))
                return BadRequest(new ProblemDetails { Title = "Parent task must belong to the same project" });
            if (await IsDescendantAsync(pid, id, ct)) return BadRequest(new ProblemDetails { Title = "Cannot move a task under its own descendant" });
        }
        t.ParentTaskId = input.ParentTaskId; t.WbsCode = input.WbsCode?.Trim(); t.Name = input.Name?.Trim() ?? ""; t.Weightage = Math.Max(0, input.Weightage);
        t.PlannedStart = input.PlannedStart; t.PlannedEnd = input.PlannedEnd; t.PercentComplete = Math.Clamp(input.PercentComplete, 0m, 100m); t.AssignedToId = input.AssignedToId;
        await _db.SaveChangesAsync(ct);
        await RecomputeProgressAsync(t.ProjectId, ct);
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    // Walk up from the candidate parent; if we reach the task being moved, the candidate is its descendant.
    private async Task<bool> IsDescendantAsync(long candidateParentId, long ofTaskId, CancellationToken ct)
    {
        long? cur = candidateParentId; var guard = 0;
        while (cur is { } c && guard++ < 1000)
        {
            if (c == ofTaskId) return true;
            cur = await _db.Set<ProjectTask>().Where(x => x.Id == c).Select(x => x.ParentTaskId).FirstOrDefaultAsync(ct);
        }
        return false;
    }

    [HttpDelete("{id:long}"), HasPermission("Projects.Edit")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var t = await _db.Set<ProjectTask>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(t.ProjectId)) return NotFound();
        if (await _db.Set<ProjectTask>().AnyAsync(x => x.ParentTaskId == id, ct)) return BadRequest(new ProblemDetails { Title = "Delete or move the sub-tasks first" });
        var projectId = t.ProjectId;
        _db.Set<ProjectTask>().Remove(t);
        await _db.SaveChangesAsync(ct);
        await RecomputeProgressAsync(projectId, ct);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}

// ───────────────────────── Milestones ─────────────────────────
[ApiController]
[Route("api/v1/milestones")]
public class MilestonesController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly IProjectScope _scope;
    public MilestonesController(IAppDbContext db, IProjectScope scope) { _db = db; _scope = scope; }

    public record MsDto(long Id, long ProjectId, string? ProjectName, string Name, DateTime PlannedDate, DateTime? ActualDate, decimal Weightage, MilestoneStatus Status);
    public record MsInput(long ProjectId, string Name, DateTime PlannedDate, DateTime? ActualDate, decimal Weightage, MilestoneStatus Status);

    private IQueryable<Milestone> Q() => _db.Set<Milestone>().Include(m => m.Project);
    private static MsDto Map(Milestone m) => new(m.Id, m.ProjectId, m.Project?.Name, m.Name, m.PlannedDate, m.ActualDate, m.Weightage, m.Status);

    [HttpGet, HasPermission("Milestones.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(m => m.ProjectId == projectId);
        if (createdById.HasValue) query = query.Where(m => m.CreatedById == createdById);
        if (from.HasValue) query = query.Where(m => m.CreatedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(m => m.CreatedAtUtc < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(m => __ids.Contains(m.ProjectId)); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(m => m.PlannedDate).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpPost, HasPermission("Milestones.Create")]
    public async Task<IActionResult> Create([FromBody] MsInput input, CancellationToken ct)
    {
        if (!await _db.Set<Project>().AnyAsync(p => p.Id == input.ProjectId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid project" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(input.ProjectId)) return NotFound();
        var m = new Milestone { ProjectId = input.ProjectId, Name = input.Name?.Trim() ?? "", PlannedDate = input.PlannedDate, ActualDate = input.ActualDate, Weightage = input.Weightage, Status = input.Status };
        _db.Set<Milestone>().Add(m);
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == m.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Milestones.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] MsInput input, CancellationToken ct)
    {
        var m = await _db.Set<Milestone>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (m is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(m.ProjectId)) return NotFound();
        m.Name = input.Name?.Trim() ?? ""; m.PlannedDate = input.PlannedDate; m.ActualDate = input.ActualDate; m.Weightage = input.Weightage; m.Status = input.Status;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Milestones.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var m = await _db.Set<Milestone>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (m is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(m.ProjectId)) return NotFound();
        _db.Set<Milestone>().Remove(m);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}
