using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ───────────────────────── Equipment Allocations ─────────────────────────
// Time-boxed assignment of equipment to a project. Guards against double-booking
// (unless explicitly allowed) and flips the equipment's own Status as it goes out / comes back.
[ApiController]
[Route("api/v1/equipment-allocations")]
public class EquipmentAllocationsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly IProjectScope _scope;
    public EquipmentAllocationsController(IAppDbContext db, IDateTimeProvider clock, IProjectScope scope) { _db = db; _clock = clock; _scope = scope; }

    public record AllocationDto(long Id, long EquipmentId, string? EquipmentCode, string? EquipmentName, long ProjectId, string? ProjectName,
        long? OperatorUserId, string? OperatorName, DateTime AllocationDate, DateTime? ExpectedReturnDate, DateTime? ActualReturnDate,
        decimal? RentalRate, bool AllowOverlap, DocumentStatus Status);
    public record AllocationInput(long EquipmentId, long ProjectId, long? OperatorUserId, DateTime AllocationDate,
        DateTime? ExpectedReturnDate, decimal? RentalRate, bool AllowOverlap);

    private IQueryable<EquipmentAllocation> Q() => _db.Set<EquipmentAllocation>().Include(a => a.Equipment).Include(a => a.Project).Include(a => a.Operator);
    private static AllocationDto Map(EquipmentAllocation a) => new(a.Id, a.EquipmentId, a.Equipment?.EquipmentCode, a.Equipment?.Name, a.ProjectId, a.Project?.Name,
        a.OperatorUserId, a.Operator?.FullName, a.AllocationDate, a.ExpectedReturnDate, a.ActualReturnDate,
        a.RentalRate, a.AllowOverlap, a.Status);

    [HttpGet, HasPermission("Equipment.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] long? equipmentId,
        [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(a => a.ProjectId == projectId);
        if (equipmentId.HasValue) query = query.Where(a => a.EquipmentId == equipmentId);
        if (createdById.HasValue) query = query.Where(a => a.CreatedById == createdById);
        if (from.HasValue) query = query.Where(a => a.CreatedAtUtc >= from.Value);
        if (to.HasValue)   query = query.Where(a => a.CreatedAtUtc < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => __ids.Contains(x.ProjectId)); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(a => a.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpPost, HasPermission("Equipment.Create")]
    public async Task<IActionResult> Create([FromBody] AllocationInput input, CancellationToken ct)
    {
        var equipment = await _db.Set<Equipment>().FirstOrDefaultAsync(e => e.Id == input.EquipmentId, ct);
        if (equipment is null) return BadRequest(new ProblemDetails { Title = "Select a valid equipment" });
        if (!await _db.Set<Project>().AnyAsync(p => p.Id == input.ProjectId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid project" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(input.ProjectId)) return NotFound();

        // No-double-book guard: unless overlap is explicitly allowed, reject if the same equipment is still out
        // or its existing booking window overlaps the requested [AllocationDate, ExpectedReturnDate] range.
        if (!input.AllowOverlap)
        {
            var newStart = input.AllocationDate;
            var newEnd = input.ExpectedReturnDate ?? DateTime.MaxValue;
            var clash = await _db.Set<EquipmentAllocation>().AnyAsync(a => a.EquipmentId == input.EquipmentId && (
                    a.ActualReturnDate == null ||
                    (a.AllocationDate <= newEnd && (a.ExpectedReturnDate ?? DateTime.MaxValue) >= newStart)), ct);
            if (clash) return Conflict(new ProblemDetails { Title = "This equipment is already allocated for an overlapping period", Status = StatusCodes.Status409Conflict });
        }

        var a = new EquipmentAllocation
        {
            EquipmentId = input.EquipmentId, ProjectId = input.ProjectId, OperatorUserId = input.OperatorUserId,
            AllocationDate = input.AllocationDate == default ? _clock.UtcNow : input.AllocationDate,
            ExpectedReturnDate = input.ExpectedReturnDate, RentalRate = input.RentalRate, AllowOverlap = input.AllowOverlap,
            Status = DocumentStatus.Approved,
        };
        _db.Set<EquipmentAllocation>().Add(a);
        equipment.Status = EquipmentStatus.Assigned;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == a.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Equipment.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] AllocationInput input, CancellationToken ct)
    {
        var a = await _db.Set<EquipmentAllocation>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (!_scope.IsAdmin)
        {
            var __ids = await _scope.VisibleProjectIdsAsync(ct);
            if (!__ids.Contains(a.ProjectId)) return NotFound();
            if (!__ids.Contains(input.ProjectId)) return NotFound();
        }
        if (a.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "An approved allocation cannot be edited" });
        a.EquipmentId = input.EquipmentId; a.ProjectId = input.ProjectId; a.OperatorUserId = input.OperatorUserId;
        a.AllocationDate = input.AllocationDate; a.ExpectedReturnDate = input.ExpectedReturnDate;
        a.RentalRate = input.RentalRate; a.AllowOverlap = input.AllowOverlap;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    /// <summary>Return the equipment: stamp the actual return date and free the asset.</summary>
    [HttpPost("{id:long}/return"), HasPermission("Equipment.Edit")]
    public async Task<IActionResult> Return(long id, CancellationToken ct)
    {
        var a = await _db.Set<EquipmentAllocation>().Include(x => x.Equipment).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(a.ProjectId)) return NotFound();
        // Guard a double-return: re-stamping would re-free equipment that may already have been re-allocated elsewhere.
        if (a.ActualReturnDate != null) return BadRequest(new ProblemDetails { Title = "This allocation has already been returned" });
        a.ActualReturnDate = _clock.UtcNow;
        if (a.Equipment is not null) a.Equipment.Status = EquipmentStatus.Available;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Equipment.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var a = await _db.Set<EquipmentAllocation>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(a.ProjectId)) return NotFound();
        if (a.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "An approved allocation cannot be deleted" });
        _db.Set<EquipmentAllocation>().Remove(a); await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}

// ───────────────────────── Equipment Utilization ─────────────────────────
// Daily working/idle/downtime/breakdown hours per equipment, with a computed utilization %.
[ApiController]
[Route("api/v1/equipment-utilization")]
public class EquipmentUtilizationController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly IProjectScope _scope;
    public EquipmentUtilizationController(IAppDbContext db, IProjectScope scope) { _db = db; _scope = scope; }

    public record UtilizationDto(long Id, long EquipmentId, string? EquipmentCode, string? EquipmentName, long? ProjectId, string? ProjectName,
        DateTime LogDate, decimal WorkingHours, decimal IdleHours, decimal DowntimeHours, decimal BreakdownHours,
        long? OperatorUserId, string? OperatorName, decimal UtilizationPct);
    public record UtilizationInput(long EquipmentId, long? ProjectId, DateTime LogDate, decimal WorkingHours,
        decimal IdleHours, decimal DowntimeHours, decimal BreakdownHours, long? OperatorUserId);

    private IQueryable<EquipmentUtilization> Q() => _db.Set<EquipmentUtilization>().Include(u => u.Equipment).Include(u => u.Project).Include(u => u.Operator);
    private static UtilizationDto Map(EquipmentUtilization u)
    {
        var totalHours = u.WorkingHours + u.IdleHours + u.DowntimeHours + u.BreakdownHours;
        var pct = totalHours == 0 ? 0m : u.WorkingHours / totalHours * 100m;
        return new(u.Id, u.EquipmentId, u.Equipment?.EquipmentCode, u.Equipment?.Name, u.ProjectId, u.Project?.Name,
            u.LogDate, u.WorkingHours, u.IdleHours, u.DowntimeHours, u.BreakdownHours,
            u.OperatorUserId, u.Operator?.FullName, pct);
    }

    [HttpGet, HasPermission("Equipment.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] long? equipmentId, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(u => u.ProjectId == projectId);
        if (equipmentId.HasValue) query = query.Where(u => u.EquipmentId == equipmentId);
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => x.ProjectId == null || __ids.Contains(x.ProjectId.Value)); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(u => u.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpPost, HasPermission("Equipment.Create")]
    public async Task<IActionResult> Create([FromBody] UtilizationInput input, CancellationToken ct)
    {
        if (!await _db.Set<Equipment>().AnyAsync(e => e.Id == input.EquipmentId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid equipment" });
        if (input.ProjectId != null && !_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(input.ProjectId.Value)) return NotFound();
        var u = new EquipmentUtilization
        {
            EquipmentId = input.EquipmentId, ProjectId = input.ProjectId, LogDate = input.LogDate,
            WorkingHours = input.WorkingHours, IdleHours = input.IdleHours, DowntimeHours = input.DowntimeHours,
            BreakdownHours = input.BreakdownHours, OperatorUserId = input.OperatorUserId,
        };
        _db.Set<EquipmentUtilization>().Add(u); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == u.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Equipment.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] UtilizationInput input, CancellationToken ct)
    {
        var u = await _db.Set<EquipmentUtilization>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (u is null) return NotFound();
        if (!_scope.IsAdmin)
        {
            var __ids = await _scope.VisibleProjectIdsAsync(ct);
            if (u.ProjectId != null && !__ids.Contains(u.ProjectId.Value)) return NotFound();
            if (input.ProjectId != null && !__ids.Contains(input.ProjectId.Value)) return NotFound();
        }
        u.EquipmentId = input.EquipmentId; u.ProjectId = input.ProjectId; u.LogDate = input.LogDate;
        u.WorkingHours = input.WorkingHours; u.IdleHours = input.IdleHours; u.DowntimeHours = input.DowntimeHours;
        u.BreakdownHours = input.BreakdownHours; u.OperatorUserId = input.OperatorUserId;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Equipment.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var u = await _db.Set<EquipmentUtilization>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (u is null) return NotFound();
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); if (u.ProjectId != null && !__ids.Contains(u.ProjectId.Value)) return NotFound(); }
        _db.Set<EquipmentUtilization>().Remove(u); await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}
