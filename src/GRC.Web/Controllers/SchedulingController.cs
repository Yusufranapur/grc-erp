using System.Text.Json;
using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ───────────────────────── Scheduling: task dependencies + baselines ─────────────────────────
// Builds on the WBS (ProjectTask). Dependencies drive Gantt/critical-path; a baseline snapshots the
// planned dates so Schedule Variance can be tracked against them.
[ApiController]
[Route("api/v1")]
public class SchedulingController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly IProjectScope _scope;
    public SchedulingController(IAppDbContext db, IProjectScope scope) { _db = db; _scope = scope; }

    private async Task<bool> CanProjectAsync(long projectId, CancellationToken ct) =>
        _scope.IsAdmin || (await _scope.VisibleProjectIdsAsync(ct)).Contains(projectId);

    public record DepDto(long Id, long PredecessorTaskId, string? PredecessorName, long SuccessorTaskId, string? SuccessorName, TaskDependencyType Type, int LagDays);
    public record DepInput(long ProjectId, long PredecessorTaskId, long SuccessorTaskId, TaskDependencyType Type, int LagDays);

    [HttpGet("projects/{projectId:long}/task-dependencies"), HasPermission("Wbs.Read")]
    public async Task<IActionResult> ListDeps(long projectId, CancellationToken ct)
    {
        if (!await CanProjectAsync(projectId, ct)) return NotFound();
        var data = await _db.Set<TaskDependency>().AsNoTracking()
            .Include(d => d.PredecessorTask).Include(d => d.SuccessorTask)
            .Where(d => d.ProjectId == projectId)
            .Select(d => new DepDto(d.Id, d.PredecessorTaskId, d.PredecessorTask!.Name, d.SuccessorTaskId, d.SuccessorTask!.Name, d.Type, d.LagDays))
            .ToListAsync(ct);
        return Ok(new { data, page = 1, pageSize = data.Count, total = data.Count });
    }

    [HttpPost("task-dependencies"), HasPermission("Wbs.Edit")]
    public async Task<IActionResult> CreateDep([FromBody] DepInput i, CancellationToken ct)
    {
        if (!await CanProjectAsync(i.ProjectId, ct)) return NotFound();
        if (i.PredecessorTaskId == i.SuccessorTaskId) return BadRequest(new ProblemDetails { Title = "A task cannot depend on itself" });
        // both tasks must belong to this project
        var n = await _db.Set<ProjectTask>().CountAsync(t => t.ProjectId == i.ProjectId && (t.Id == i.PredecessorTaskId || t.Id == i.SuccessorTaskId), ct);
        if (n != 2) return BadRequest(new ProblemDetails { Title = "Both tasks must belong to this project" });
        // reject duplicates and the obvious reverse (2-cycle)
        if (await _db.Set<TaskDependency>().AnyAsync(d => d.ProjectId == i.ProjectId &&
                ((d.PredecessorTaskId == i.PredecessorTaskId && d.SuccessorTaskId == i.SuccessorTaskId) ||
                 (d.PredecessorTaskId == i.SuccessorTaskId && d.SuccessorTaskId == i.PredecessorTaskId)), ct))
            return BadRequest(new ProblemDetails { Title = "That dependency (or its reverse) already exists" });
        var dep = new TaskDependency { ProjectId = i.ProjectId, PredecessorTaskId = i.PredecessorTaskId, SuccessorTaskId = i.SuccessorTaskId, Type = i.Type, LagDays = i.LagDays };
        _db.Set<TaskDependency>().Add(dep); await _db.SaveChangesAsync(ct);
        return Ok(new { dep.Id });
    }

    [HttpDelete("task-dependencies/{id:long}"), HasPermission("Wbs.Edit")]
    public async Task<IActionResult> DeleteDep(long id, CancellationToken ct)
    {
        var dep = await _db.Set<TaskDependency>().FirstOrDefaultAsync(d => d.Id == id, ct);
        if (dep is null) return NotFound();
        if (!await CanProjectAsync(dep.ProjectId, ct)) return NotFound();
        _db.Set<TaskDependency>().Remove(dep); await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    // ── Gantt + critical path (CPM) ──
    public record ScheduleTask(long Id, string? WbsCode, string Name, long? ParentTaskId, DateTime? PlannedStart, DateTime? PlannedEnd,
        DateTime? BaselineStart, DateTime? BaselineFinish, int DurationDays, decimal PercentComplete, string? AssignedToName,
        bool IsCritical, int TotalFloatDays);
    public record ScheduleDep(long PredecessorTaskId, long SuccessorTaskId, TaskDependencyType Type, int LagDays);

    /// <summary>Everything the Gantt needs in one call: WBS tasks + dependencies + a Critical-Path-Method pass
    /// (early/late start-finish over the dependency graph) marking each task's total float and whether it is critical.</summary>
    [HttpGet("projects/{projectId:long}/schedule"), HasPermission("Wbs.Read")]
    public async Task<IActionResult> Schedule(long projectId, CancellationToken ct)
    {
        if (!await CanProjectAsync(projectId, ct)) return NotFound();
        var tasks = await _db.Set<ProjectTask>().AsNoTracking().Include(t => t.AssignedTo)
            .Where(t => t.ProjectId == projectId).ToListAsync(ct);
        var deps = await _db.Set<TaskDependency>().AsNoTracking().Where(d => d.ProjectId == projectId).ToListAsync(ct);

        var dur = tasks.ToDictionary(t => t.Id, t =>
            Math.Max(1, t.DurationDays is > 0 ? t.DurationDays!.Value
                : (t.PlannedStart is { } s && t.PlannedEnd is { } e && e > s ? (int)Math.Ceiling((e - s).TotalDays) : 1)));
        var preds = tasks.ToDictionary(t => t.Id, _ => new List<TaskDependency>());
        var succs = tasks.ToDictionary(t => t.Id, _ => new List<TaskDependency>());
        foreach (var d in deps)
            if (preds.ContainsKey(d.SuccessorTaskId) && succs.ContainsKey(d.PredecessorTaskId))
            { preds[d.SuccessorTaskId].Add(d); succs[d.PredecessorTaskId].Add(d); }

        // Forward pass (early start/finish) — memoized DFS with a cycle guard.
        var es = new Dictionary<long, int>(); var ef = new Dictionary<long, int>();
        var inProgress = new HashSet<long>();
        int EF(long id)
        {
            if (ef.TryGetValue(id, out var v)) return v;
            if (!inProgress.Add(id)) return 0; // cycle guard
            var start = 0;
            foreach (var d in preds[id])
            {
                var pe = EF(d.PredecessorTaskId); var ps = es.TryGetValue(d.PredecessorTaskId, out var x) ? x : 0;
                var cand = d.Type switch
                {
                    TaskDependencyType.StartStart => ps + d.LagDays,
                    TaskDependencyType.FinishFinish => pe + d.LagDays - dur[id],
                    TaskDependencyType.StartFinish => ps + d.LagDays - dur[id],
                    _ => pe + d.LagDays, // FinishStart
                };
                if (cand > start) start = cand;
            }
            inProgress.Remove(id);
            es[id] = Math.Max(0, start); ef[id] = es[id] + dur[id];
            return ef[id];
        }
        foreach (var t in tasks) EF(t.Id);
        var projectFinish = ef.Count > 0 ? ef.Values.Max() : 0;

        // Backward pass (late start/finish).
        var lf = new Dictionary<long, int>(); var ls = new Dictionary<long, int>();
        var inProg2 = new HashSet<long>();
        int LS(long id)
        {
            if (ls.TryGetValue(id, out var v)) return v;
            if (!inProg2.Add(id)) return ls.TryGetValue(id, out var x2) ? x2 : 0;
            var finish = projectFinish;
            if (succs[id].Count > 0)
            {
                finish = int.MaxValue;
                foreach (var d in succs[id])
                {
                    var sls = LS(d.SuccessorTaskId); var slf = lf.TryGetValue(d.SuccessorTaskId, out var x) ? x : projectFinish;
                    var cand = d.Type switch
                    {
                        TaskDependencyType.StartStart => sls + dur[id] - d.LagDays,
                        TaskDependencyType.FinishFinish => slf - d.LagDays,
                        TaskDependencyType.StartFinish => slf - d.LagDays,
                        _ => sls - d.LagDays, // FinishStart: successor's LS bounds this finish
                    };
                    if (cand < finish) finish = cand;
                }
                if (finish == int.MaxValue) finish = projectFinish;
            }
            inProg2.Remove(id);
            lf[id] = finish; ls[id] = finish - dur[id];
            return ls[id];
        }
        foreach (var t in tasks) LS(t.Id);

        var hasDeps = deps.Count > 0;
        var result = tasks.OrderBy(t => t.WbsCode ?? "").ThenBy(t => t.PlannedStart ?? DateTime.MaxValue).Select(t =>
        {
            var floatDays = (ls.TryGetValue(t.Id, out var l) ? l : 0) - (es.TryGetValue(t.Id, out var e) ? e : 0);
            return new ScheduleTask(t.Id, t.WbsCode, t.Name, t.ParentTaskId, t.PlannedStart, t.PlannedEnd, t.BaselineStart, t.BaselineFinish,
                dur[t.Id], t.PercentComplete, t.AssignedTo?.FullName, hasDeps && floatDays <= 0, floatDays);
        }).ToList();

        var depDtos = deps.Select(d => new ScheduleDep(d.PredecessorTaskId, d.SuccessorTaskId, d.Type, d.LagDays)).ToList();
        return Ok(new
        {
            tasks = result,
            dependencies = depDtos,
            hasDependencies = hasDeps,
            projectFinishDays = projectFinish,
            minDate = tasks.Where(t => t.PlannedStart != null).Select(t => t.PlannedStart).DefaultIfEmpty(null).Min(),
            maxDate = tasks.Where(t => t.PlannedEnd != null).Select(t => t.PlannedEnd).DefaultIfEmpty(null).Max(),
        });
    }

    // ── Baselines ──
    public record BaselineDto(long Id, int Version, DateTime LockedAtUtc, int TaskCount);

    [HttpGet("projects/{projectId:long}/baselines"), HasPermission("Wbs.Read")]
    public async Task<IActionResult> ListBaselines(long projectId, CancellationToken ct)
    {
        if (!await CanProjectAsync(projectId, ct)) return NotFound();
        var rows = await _db.Set<Baseline>().AsNoTracking().Where(b => b.ProjectId == projectId).OrderByDescending(b => b.Version).ToListAsync(ct);
        var data = rows.Select(b => new BaselineDto(b.Id, b.Version, b.LockedAtUtc,
            string.IsNullOrEmpty(b.SnapshotJson) ? 0 : (JsonDocument.Parse(b.SnapshotJson!).RootElement.TryGetProperty("tasks", out var t) ? t.GetArrayLength() : 0)));
        return Ok(new { data, page = 1, pageSize = rows.Count, total = rows.Count });
    }

    /// <summary>Capture a baseline: snapshot the WBS tasks to JSON and copy each task's planned dates into its baseline dates.</summary>
    [HttpPost("projects/{projectId:long}/baselines"), HasPermission("Wbs.Edit")]
    public async Task<IActionResult> CaptureBaseline(long projectId, CancellationToken ct)
    {
        if (!await CanProjectAsync(projectId, ct)) return NotFound();
        var tasks = await _db.Set<ProjectTask>().Where(t => t.ProjectId == projectId).ToListAsync(ct);
        if (tasks.Count == 0) return BadRequest(new ProblemDetails { Title = "Add WBS tasks before capturing a baseline" });
        foreach (var t in tasks) { t.BaselineStart = t.PlannedStart; t.BaselineFinish = t.PlannedEnd; }
        var snapshot = JsonSerializer.Serialize(new
        {
            capturedUtc = DateTime.UtcNow,
            tasks = tasks.OrderBy(t => t.WbsCode).Select(t => new { t.Id, t.WbsCode, t.Name, t.PlannedStart, t.PlannedEnd, t.Weightage, t.PercentComplete }),
        });
        var version = (await _db.Set<Baseline>().Where(b => b.ProjectId == projectId).MaxAsync(b => (int?)b.Version, ct) ?? 0) + 1;
        _db.Set<Baseline>().Add(new Baseline { ProjectId = projectId, Version = version, SnapshotJson = snapshot, LockedAtUtc = DateTime.UtcNow });
        await _db.SaveChangesAsync(ct);
        return Ok(new { version, taskCount = tasks.Count });
    }
}
