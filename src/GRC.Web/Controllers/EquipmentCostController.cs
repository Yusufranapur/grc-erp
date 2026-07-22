using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// THE canonical equipment-cost source: on approval it posts an Actual CostEntry (CostType = Equipment)
// to the project cost ledger, lighting up the Equipment row. Idempotent by (Source = Equipment, SourceId).
[ApiController]
[Route("api/v1/equipment-costs")]
public class EquipmentCostController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _current;
    private readonly IApprovalEngine _approvals;
    private readonly IApprovalFinalizer _finalizer;
    private readonly IProjectScope _scope;
    public EquipmentCostController(IAppDbContext db, ICurrentUser current, IApprovalEngine approvals, IApprovalFinalizer finalizer, IProjectScope scope)
    { _db = db; _current = current; _approvals = approvals; _finalizer = finalizer; _scope = scope; }

    public record CostDto(long Id, long EquipmentId, string? EquipmentName, long ProjectId, string? ProjectName, long CostCodeId, string? CostCodeName,
        EquipmentCostKind CostKind, decimal Amount, DateTime PeriodFrom, DateTime PeriodTo, DocumentStatus Status);
    public record CostInput(long EquipmentId, long ProjectId, long CostCodeId, EquipmentCostKind CostKind, decimal Amount, DateTime PeriodFrom, DateTime PeriodTo);

    private IQueryable<EquipmentCost> Q() => _db.Set<EquipmentCost>().Include(e => e.Equipment).Include(e => e.Project).Include(e => e.CostCode);
    private static CostDto Map(EquipmentCost e) => new(e.Id, e.EquipmentId, e.Equipment?.Name, e.ProjectId, e.Project?.Name, e.CostCodeId,
        e.CostCode == null ? null : e.CostCode.Code + " · " + e.CostCode.Name, e.CostKind, e.Amount, e.PeriodFrom, e.PeriodTo, e.Status);

    [HttpGet, HasPermission("Equipment.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] long? equipmentId,
        [FromQuery] string? status, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(e => e.ProjectId == projectId);
        if (equipmentId.HasValue) query = query.Where(e => e.EquipmentId == equipmentId);
        if (Enum.TryParse<DocumentStatus>(status, true, out var st)) query = query.Where(e => e.Status == st);
        if (createdById.HasValue) query = query.Where(e => e.CreatedById == createdById);
        if (from.HasValue) query = query.Where(e => e.CreatedAtUtc >= from.Value);
        if (to.HasValue)   query = query.Where(e => e.CreatedAtUtc < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => __ids.Contains(x.ProjectId)); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(e => e.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpGet("{id:long}"), HasPermission("Equipment.Read")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var e = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(e.ProjectId)) return NotFound();
        return Ok(Map(e));
    }

    public record FromUtilInput(long EquipmentId, long ProjectId, long CostCodeId, DateTime PeriodFrom, DateTime PeriodTo);
    /// <summary>Build a draft EquipmentCost from logged utilization: Σ WorkingHours in the period × the equipment's HourlyRate. Approve it (normal flow) to post to the ledger.</summary>
    [HttpPost("from-utilization"), HasPermission("Equipment.Create")]
    public async Task<IActionResult> FromUtilization([FromBody] FromUtilInput input, CancellationToken ct)
    {
        var eq = await _db.Set<Equipment>().FirstOrDefaultAsync(x => x.Id == input.EquipmentId, ct);
        if (eq is null) return BadRequest(new ProblemDetails { Title = "Select a valid equipment" });
        if (!await _db.Set<Project>().AnyAsync(p => p.Id == input.ProjectId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid project" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(input.ProjectId)) return NotFound();
        if (!await _db.Set<CostCode>().AnyAsync(c => c.Id == input.CostCodeId && (c.ProjectId == input.ProjectId || c.ProjectId == null), ct)) return BadRequest(new ProblemDetails { Title = "That cost code does not belong to this project" });
        if (eq.HourlyRate <= 0) return BadRequest(new ProblemDetails { Title = "Set an Hourly rate on the equipment first" });
        // Dedup: don't generate a second charge over a period already billed for this equipment (any live EquipmentCost),
        // or the same machine-hours post to the ledger twice.
        if (await _db.Set<EquipmentCost>().AnyAsync(x => x.EquipmentId == input.EquipmentId
                && x.Status != DocumentStatus.Cancelled && x.Status != DocumentStatus.Rejected
                && x.PeriodFrom <= input.PeriodTo && x.PeriodTo >= input.PeriodFrom, ct))
            return BadRequest(new ProblemDetails { Title = "This equipment already has a cost charge covering part of that period — cancel it first or pick a non-overlapping window." });
        // Only hours logged AGAINST THIS PROJECT count — null-project (unassigned) hours must not be billed to an
        // arbitrary project (previously they were billable to every project).
        var hours = await _db.Set<EquipmentUtilization>()
            .Where(u => u.EquipmentId == input.EquipmentId && u.LogDate >= input.PeriodFrom && u.LogDate <= input.PeriodTo
                     && u.ProjectId == input.ProjectId)
            .SumAsync(u => (decimal?)u.WorkingHours, ct) ?? 0;
        if (hours <= 0) return BadRequest(new ProblemDetails { Title = "No working hours logged for this equipment on this project in that period" });
        var e = new EquipmentCost
        {
            EquipmentId = input.EquipmentId, ProjectId = input.ProjectId, CostCodeId = input.CostCodeId, CostKind = EquipmentCostKind.Rental,
            Amount = hours * eq.HourlyRate, PeriodFrom = input.PeriodFrom, PeriodTo = input.PeriodTo, Status = DocumentStatus.Draft,
        };
        _db.Set<EquipmentCost>().Add(e); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == e.Id, ct)));
    }

    [HttpPost, HasPermission("Equipment.Create")]
    public async Task<IActionResult> Create([FromBody] CostInput input, CancellationToken ct)
    {
        if (!await _db.Set<Equipment>().AnyAsync(x => x.Id == input.EquipmentId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid equipment" });
        if (!await _db.Set<Project>().AnyAsync(p => p.Id == input.ProjectId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid project" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(input.ProjectId)) return NotFound();
        if (!await _db.Set<CostCode>().AnyAsync(c => c.Id == input.CostCodeId && (c.ProjectId == input.ProjectId || c.ProjectId == null), ct)) return BadRequest(new ProblemDetails { Title = "That cost code does not belong to this project" });
        if (InputGuards.First(InputGuards.NonNeg("Amount", input.Amount)) is { } g) return BadRequest(new ProblemDetails { Title = g });
        // Double-post guard: a manual Fuel/Maintenance roll-up must not overlap approved fuel logs / maintenance
        // orders for the same equipment (those already post their own Equipment cost entries for the period).
        if (input.CostKind == EquipmentCostKind.Fuel && await _db.Set<FuelLog>().AnyAsync(f => f.EquipmentId == input.EquipmentId
                && f.Status == DocumentStatus.Approved && f.ProjectId != null && f.CostCodeId != null && f.Date >= input.PeriodFrom && f.Date <= input.PeriodTo, ct))
            return BadRequest(new ProblemDetails { Title = "Approved fuel logs already cover this period for this equipment — they post their own cost. Remove this roll-up or pick a period with no fuel logs." });
        if (input.CostKind == EquipmentCostKind.Maintenance && await _db.Set<MaintenanceOrder>().AnyAsync(m => m.EquipmentId == input.EquipmentId
                && m.Status == DocumentStatus.Approved && m.ProjectId != null && m.CostCodeId != null && m.ServiceDate >= input.PeriodFrom && m.ServiceDate <= input.PeriodTo, ct))
            return BadRequest(new ProblemDetails { Title = "Approved maintenance orders already cover this period for this equipment — they post their own cost. Remove this roll-up or pick a period with no maintenance." });
        var e = new EquipmentCost
        {
            EquipmentId = input.EquipmentId, ProjectId = input.ProjectId, CostCodeId = input.CostCodeId, CostKind = input.CostKind,
            Amount = input.Amount, PeriodFrom = input.PeriodFrom, PeriodTo = input.PeriodTo, Status = DocumentStatus.Draft,
        };
        _db.Set<EquipmentCost>().Add(e); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == e.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Equipment.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] CostInput input, CancellationToken ct)
    {
        var e = await _db.Set<EquipmentCost>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (!_scope.IsAdmin)
        {
            var __ids = await _scope.VisibleProjectIdsAsync(ct);
            if (!__ids.Contains(e.ProjectId)) return NotFound();
            if (!__ids.Contains(input.ProjectId)) return NotFound();
        }
        if (e.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = "Only a draft or returned equipment cost can be edited — a submitted one is locked while it awaits approval (maker-checker)" });
        if (!await _db.Set<CostCode>().AnyAsync(c => c.Id == input.CostCodeId && (c.ProjectId == input.ProjectId || c.ProjectId == null), ct)) return BadRequest(new ProblemDetails { Title = "That cost code does not belong to this project" });
        if (InputGuards.First(InputGuards.NonNeg("Amount", input.Amount)) is { } g) return BadRequest(new ProblemDetails { Title = g });
        e.EquipmentId = input.EquipmentId; e.ProjectId = input.ProjectId; e.CostCodeId = input.CostCodeId; e.CostKind = input.CostKind;
        e.Amount = input.Amount; e.PeriodFrom = input.PeriodFrom; e.PeriodTo = input.PeriodTo;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Equipment.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var e = await _db.Set<EquipmentCost>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(e.ProjectId)) return NotFound();
        if (e.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "An approved equipment cost cannot be deleted" });
        _db.Set<EquipmentCost>().Remove(e); await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("{id:long}/submit"), HasPermission("Equipment.Edit")]
    public async Task<IActionResult> Submit(long id, CancellationToken ct)
    {
        var e = await _db.Set<EquipmentCost>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(e.ProjectId)) return NotFound();
        if (e.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = $"Cannot submit a {e.Status} equipment cost" });
        e.Status = DocumentStatus.Submitted; await _db.SaveChangesAsync(ct);
        await _approvals.RouteAsync(DocTypes.EquipmentCost, e.Id, e.ProjectId, e.Amount, _current.UserId ?? e.CreatedById ?? 0, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/reject"), HasPermission("Equipment.Approve")]
    public async Task<IActionResult> Reject(long id, CancellationToken ct)
    {
        var e = await _db.Set<EquipmentCost>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (e.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted equipment cost can be rejected" });
        var req = await _approvals.FindOpenAsync(DocTypes.EquipmentCost, id, ct);
        if (req is not null)
        {
            var rr = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Reject, null, null, ct);
            if (!rr.Success) return StatusCode(rr.Status, new ProblemDetails { Title = rr.Error, Status = rr.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(e.ProjectId)) return NotFound();
        e.Status = DocumentStatus.Rejected; await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    /// <summary>Approve → post an Actual Equipment CostEntry to the ledger (via the finalizer; idempotent).</summary>
    [HttpPost("{id:long}/approve"), HasPermission("Equipment.Approve")]
    public async Task<IActionResult> Approve(long id, CancellationToken ct)
    {
        var e = await _db.Set<EquipmentCost>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (e.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted equipment cost can be approved" });
        var req = await _approvals.FindOpenAsync(DocTypes.EquipmentCost, id, ct);
        if (req is not null)
        {
            var r = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Approve, null, null, ct);
            if (!r.Success) return StatusCode(r.Status, new ProblemDetails { Title = r.Error, Status = r.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(e.ProjectId)) return NotFound();
        if (Sod.BlocksSelfApproval(_current, e.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot approve an equipment cost you created", Status = 403 });
        // Cost-Center budget gate — mirrors the engine's finalize-time check.
        if (await _finalizer.PreApproveErrorAsync(DocTypes.EquipmentCost, id, _current.IsSuperAdmin, ct) is { } gateErr)
            return Conflict(new ProblemDetails { Title = gateErr, Status = 409 });
        await _finalizer.FinalizeAsync(DocTypes.EquipmentCost, id, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    public record VoidInput(string? Reason);

    /// <summary>Phase 5 — void an APPROVED equipment cost: reverses its ledger entry (negative reversal,
    /// append-only) and cancels the document. SoD-blocked from the creator, reason mandatory.</summary>
    [HttpPost("{id:long}/void"), HasPermission("Equipment.Approve")]
    public async Task<IActionResult> Void(long id, [FromBody] VoidInput i, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(i?.Reason)) return BadRequest(new ProblemDetails { Title = "A reason is required to void a financial document" });
        var e = await _db.Set<EquipmentCost>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(e.ProjectId)) return NotFound();
        if (e.Status != DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = $"Only an approved equipment cost can be voided (this one is {e.Status}) — drafts can simply be deleted." });
        if (Sod.BlocksSelfApproval(_current, e.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot void an equipment cost you created (segregation of duties)", Status = 403 });
        await CostReversal.ReverseAsync(_db, CostEntrySource.Equipment, id, $"Equipment cost EQC-{id} voided: {i!.Reason!.Trim()}", ct);
        e.Status = DocumentStatus.Cancelled;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }
}
