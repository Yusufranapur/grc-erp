using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// Site diary: one log per project per day, with labour headcount and equipment hours on site.
[ApiController]
[Route("api/v1/daily-logs")]
public class DailyLogsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly IProjectScope _scope;
    private readonly ICurrentUser _current;
    public DailyLogsController(IAppDbContext db, INumberGenerator numbers, IProjectScope scope, ICurrentUser current) { _db = db; _numbers = numbers; _scope = scope; _current = current; }

    public record LabourDto(long Id, string Trade, int HeadCount, decimal Hours);
    public record LabourInput(string Trade, int HeadCount, decimal Hours);
    public record EquipDto(long Id, long EquipmentId, string? EquipmentName, decimal Hours);
    public record EquipInput(long EquipmentId, decimal Hours);
    public record LogDto(long Id, string LogNo, long ProjectId, string? ProjectName, DateTime LogDate, string? Weather, string? Notes, List<LabourDto> Labour, List<EquipDto> Equipment);
    public record LogInput(long ProjectId, DateTime LogDate, string? Weather, string? Notes, List<LabourInput> Labour, List<EquipInput> Equipment, string? ClientRequestId = null);

    private IQueryable<DailyLog> Q() => _db.Set<DailyLog>().Include(l => l.Project).Include(l => l.Labour).Include(l => l.Equipment).ThenInclude(e => e.Equipment);
    private static LogDto Map(DailyLog l) => new(l.Id, l.LogNo, l.ProjectId, l.Project?.Name, l.LogDate, l.Weather, l.Notes,
        l.Labour.Select(x => new LabourDto(x.Id, x.Trade, x.HeadCount, x.Hours)).ToList(),
        l.Equipment.Select(x => new EquipDto(x.Id, x.EquipmentId, x.Equipment?.Name, x.Hours)).ToList());

    private static void ApplyLines(DailyLog l, LogInput i)
    {
        l.Labour.Clear();
        foreach (var x in i.Labour ?? new()) l.Labour.Add(new DailyLogLabour { Trade = x.Trade?.Trim() ?? "", HeadCount = x.HeadCount, Hours = x.Hours });
        l.Equipment.Clear();
        foreach (var x in i.Equipment ?? new()) l.Equipment.Add(new DailyLogEquipment { EquipmentId = x.EquipmentId, Hours = x.Hours });
    }

    [HttpGet, HasPermission("DailyLogs.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(l => l.ProjectId == projectId);
        if (createdById.HasValue) query = query.Where(l => l.CreatedById == createdById);
        if (from.HasValue) query = query.Where(l => l.CreatedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(l => l.CreatedAtUtc < to.Value.AddDays(1));
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(l => l.LogNo.Contains(q));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => __ids.Contains(x.ProjectId)); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(l => l.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpGet("{id:long}"), HasPermission("DailyLogs.Read")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var l = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (l is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(l.ProjectId)) return NotFound();
        return Ok(Map(l));
    }

    [HttpPost, HasPermission("DailyLogs.Create")]
    public async Task<IActionResult> Create([FromBody] LogInput i, CancellationToken ct)
    {
        // Offline-replay idempotency (Mobile P3, same contract as Expenses M1): the outbox retrying
        // after a lost response must not double-create — same client GUID from the same creator
        // returns the already-created row.
        var reqId = string.IsNullOrWhiteSpace(i.ClientRequestId) ? null : i.ClientRequestId!.Trim();
        if (reqId is { Length: > 64 }) return BadRequest(new ProblemDetails { Title = "clientRequestId is too long (max 64)." });
        if (reqId is not null)
        {
            var dup = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.ClientRequestId == reqId && x.CreatedById == _current.UserId, ct);
            if (dup is not null) return Ok(Map(dup));
        }
        if (!await _db.Set<Project>().AnyAsync(p => p.Id == i.ProjectId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid project" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(i.ProjectId)) return NotFound();
        var l = new DailyLog { LogNo = await _numbers.NextAsync("DAILYLOG", null, ct), ProjectId = i.ProjectId, LogDate = i.LogDate == default ? DateTime.UtcNow : i.LogDate, Weather = i.Weather?.Trim(), Notes = i.Notes?.Trim(), ClientRequestId = reqId };
        ApplyLines(l, i);
        _db.Set<DailyLog>().Add(l); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == l.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("DailyLogs.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] LogInput i, CancellationToken ct)
    {
        var l = await _db.Set<DailyLog>().Include(x => x.Labour).Include(x => x.Equipment).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (l is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(l.ProjectId)) return NotFound();
        l.LogDate = i.LogDate; l.Weather = i.Weather?.Trim(); l.Notes = i.Notes?.Trim();
        ApplyLines(l, i);
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("DailyLogs.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var l = await _db.Set<DailyLog>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (l is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(l.ProjectId)) return NotFound();
        _db.Set<DailyLog>().Remove(l); await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}
