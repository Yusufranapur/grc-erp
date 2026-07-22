using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ───────────────────────── Fuel Logs ─────────────────────────
// Operational fuel records; TotalCost is always Quantity*UnitCost (input is not trusted).
// Approving a fuel log attributed to a project (ProjectId + CostCodeId set) rolls its cost into the
// project ledger as an Equipment CostEntry (Source=Fuel, idempotent).
[ApiController]
[Route("api/v1/fuel-logs")]
public class FuelLogsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly IProjectScope _scope;
    private readonly ICurrentUser _current;
    private readonly IBudgetGuard _guard;
    public FuelLogsController(IAppDbContext db, INumberGenerator numbers, IProjectScope scope, ICurrentUser current, IBudgetGuard guard) { _db = db; _numbers = numbers; _scope = scope; _current = current; _guard = guard; }

    public record FuelLogDto(long Id, string FuelNo, long EquipmentId, string? EquipmentName, long? ProjectId, DateTime Date,
        decimal Quantity, decimal UnitCost, decimal TotalCost, long? SupplierVendorId, long? CostCodeId, string? CostCodeName, DocumentStatus Status);
    public record FuelLogInput(long EquipmentId, long? ProjectId, DateTime Date, decimal Quantity, decimal UnitCost, long? SupplierVendorId, long? CostCodeId, string? ClientRequestId = null);

    private IQueryable<FuelLog> Q() => _db.Set<FuelLog>().Include(f => f.Equipment).Include(f => f.CostCode);
    private static FuelLogDto Map(FuelLog f) => new(f.Id, f.FuelNo, f.EquipmentId, f.Equipment?.Name, f.ProjectId, f.Date,
        f.Quantity, f.UnitCost, f.TotalCost, f.SupplierVendorId, f.CostCodeId, f.CostCode == null ? null : f.CostCode.Code + " · " + f.CostCode.Name, f.Status);

    private async Task<bool> CostCodeOkAsync(long? projectId, long? costCodeId, CancellationToken ct) =>
        !(projectId is long pid && costCodeId is long ccid) || await _db.Set<CostCode>().AnyAsync(c => c.Id == ccid && (c.ProjectId == pid || c.ProjectId == null), ct);

    [HttpGet, HasPermission("Equipment.Read")]
    public async Task<IActionResult> List([FromQuery] long? equipmentId, [FromQuery] long? projectId,
        [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (equipmentId.HasValue) query = query.Where(f => f.EquipmentId == equipmentId);
        if (projectId.HasValue) query = query.Where(f => f.ProjectId == projectId);
        if (createdById.HasValue) query = query.Where(f => f.CreatedById == createdById);
        if (from.HasValue) query = query.Where(f => f.CreatedAtUtc >= from.Value);
        if (to.HasValue)   query = query.Where(f => f.CreatedAtUtc < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => x.ProjectId == null || __ids.Contains(x.ProjectId.Value)); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(f => f.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpGet("{id:long}"), HasPermission("Equipment.Read")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var f = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (f is null) return NotFound();
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); if (f.ProjectId != null && !__ids.Contains(f.ProjectId.Value)) return NotFound(); }
        return Ok(Map(f));
    }

    [HttpPost, HasPermission("Equipment.Create")]
    public async Task<IActionResult> Create([FromBody] FuelLogInput i, CancellationToken ct)
    {
        // Offline-replay idempotency (Mobile P3, same contract as Expenses M1).
        var reqId = string.IsNullOrWhiteSpace(i.ClientRequestId) ? null : i.ClientRequestId!.Trim();
        if (reqId is { Length: > 64 }) return BadRequest(new ProblemDetails { Title = "clientRequestId is too long (max 64)." });
        if (reqId is not null)
        {
            var dup = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.ClientRequestId == reqId && x.CreatedById == _current.UserId, ct);
            if (dup is not null) return Ok(Map(dup));
        }
        if (!await _db.Set<Equipment>().AnyAsync(e => e.Id == i.EquipmentId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid equipment" });
        if (i.ProjectId != null && !_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(i.ProjectId.Value)) return NotFound();
        if (!await CostCodeOkAsync(i.ProjectId, i.CostCodeId, ct)) return BadRequest(new ProblemDetails { Title = "That cost code does not belong to this project" });
        if (InputGuards.First(InputGuards.NonNeg("Quantity", i.Quantity), InputGuards.NonNeg("Unit cost", i.UnitCost)) is { } g) return BadRequest(new ProblemDetails { Title = g });
        var f = new FuelLog { FuelNo = await _numbers.NextAsync("FUEL", null, ct), EquipmentId = i.EquipmentId, ProjectId = i.ProjectId, Date = i.Date, Quantity = i.Quantity, UnitCost = i.UnitCost, TotalCost = i.Quantity * i.UnitCost, SupplierVendorId = i.SupplierVendorId, CostCodeId = i.CostCodeId, Status = DocumentStatus.Draft, ClientRequestId = reqId };
        _db.Set<FuelLog>().Add(f); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == f.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Equipment.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] FuelLogInput i, CancellationToken ct)
    {
        var f = await _db.Set<FuelLog>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (f is null) return NotFound();
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); if (f.ProjectId != null && !__ids.Contains(f.ProjectId.Value)) return NotFound(); }
        if (f.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = "Only a draft or returned fuel log can be edited — a submitted one is locked while it awaits approval" });
        if (i.ProjectId != null && !_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(i.ProjectId.Value)) return NotFound();
        if (!await CostCodeOkAsync(i.ProjectId, i.CostCodeId, ct)) return BadRequest(new ProblemDetails { Title = "That cost code does not belong to this project" });
        if (InputGuards.First(InputGuards.NonNeg("Quantity", i.Quantity), InputGuards.NonNeg("Unit cost", i.UnitCost)) is { } g) return BadRequest(new ProblemDetails { Title = g });
        f.EquipmentId = i.EquipmentId; f.ProjectId = i.ProjectId; f.Date = i.Date; f.Quantity = i.Quantity; f.UnitCost = i.UnitCost; f.TotalCost = i.Quantity * i.UnitCost; f.SupplierVendorId = i.SupplierVendorId; f.CostCodeId = i.CostCodeId;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Equipment.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var f = await _db.Set<FuelLog>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (f is null) return NotFound();
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); if (f.ProjectId != null && !__ids.Contains(f.ProjectId.Value)) return NotFound(); }
        if (f.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "An approved fuel log cannot be deleted" });
        _db.Set<FuelLog>().Remove(f); await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("{id:long}/submit"), HasPermission("Equipment.Edit")]
    public Task<IActionResult> Submit(long id, CancellationToken ct) => Move(id, DocumentStatus.Submitted, new[] { DocumentStatus.Draft, DocumentStatus.Returned }, ct);
    [HttpPost("{id:long}/approve"), HasPermission("Equipment.Approve")]
    public Task<IActionResult> Approve(long id, CancellationToken ct) => Move(id, DocumentStatus.Approved, new[] { DocumentStatus.Submitted, DocumentStatus.UnderReview }, ct);
    [HttpPost("{id:long}/reject"), HasPermission("Equipment.Approve")]
    public Task<IActionResult> Reject(long id, CancellationToken ct) => Move(id, DocumentStatus.Rejected, new[] { DocumentStatus.Submitted, DocumentStatus.UnderReview }, ct);

    private async Task<IActionResult> Move(long id, DocumentStatus to, DocumentStatus[] from, CancellationToken ct)
    {
        var f = await _db.Set<FuelLog>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (f is null) return NotFound();
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); if (f.ProjectId != null && !__ids.Contains(f.ProjectId.Value)) return NotFound(); }
        if (!from.Contains(f.Status)) return BadRequest(new ProblemDetails { Title = $"Cannot move a {f.Status} fuel log to {to}" });
        if (to == DocumentStatus.Approved && Sod.BlocksSelfApproval(_current, f.CreatedById)) return StatusCode(403, new ProblemDetails { Status = 403, Title = "You cannot approve a fuel log you created (segregation of duties)" });
        // Phase 5 — attribution required: a fuel log WITH cost used to approve silently without ever landing
        // in any project ledger when project/cost-code were blank (the cost simply vanished). Now it must be
        // attributed before approval so every dinar of fuel reaches a cost center.
        if (to == DocumentStatus.Approved && f.TotalCost > 0 && (f.ProjectId is null || f.CostCodeId is null))
            return BadRequest(new ProblemDetails { Title = $"Fuel log {f.FuelNo} has a cost of {f.TotalCost:0.###} KD but no project/cost-code attribution — set both before approving so the cost lands in the project ledger." });
        // Cost-Center budget gate — project-attributed fuel posts Actual cost, so it must fit the center's allocation.
        if (to == DocumentStatus.Approved && f.ProjectId is long gpid && f.CostCodeId is long gccid && f.TotalCost > 0
            && await _guard.CheckAsync(gpid, new[] { (gccid, f.TotalCost) }, BudgetStage.Actual, _current.IsSuperAdmin, ct: ct) is { } gateErr)
            return Conflict(new ProblemDetails { Title = gateErr, Status = 409 });
        f.Status = to;
        // Roll the fuel cost into the project ledger on approval (idempotent), when attributed to a project + cost code.
        if (to == DocumentStatus.Approved && f.ProjectId is long pid && f.CostCodeId is long ccid && f.TotalCost > 0
            && !await _db.Set<CostEntry>().AnyAsync(e => e.Source == CostEntrySource.Fuel && e.SourceId == f.Id, ct))
            _db.Set<CostEntry>().Add(new CostEntry { ProjectId = pid, CostCodeId = ccid, CostType = CostType.Equipment, EntryDate = f.Date, Amount = f.TotalCost, Source = CostEntrySource.Fuel, SourceId = f.Id, Description = "Fuel " + f.FuelNo });
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    public record VoidInput(string? Reason);

    /// <summary>Phase 5 — void an APPROVED fuel log: reverses its ledger entry and cancels the document.</summary>
    [HttpPost("{id:long}/void"), HasPermission("Equipment.Approve")]
    public async Task<IActionResult> Void(long id, [FromBody] VoidInput i, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(i?.Reason)) return BadRequest(new ProblemDetails { Title = "A reason is required to void a financial document" });
        var f = await _db.Set<FuelLog>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (f is null) return NotFound();
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); if (f.ProjectId != null && !__ids.Contains(f.ProjectId.Value)) return NotFound(); }
        if (f.Status != DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = $"Only an approved fuel log can be voided (this one is {f.Status}) — drafts can simply be deleted." });
        if (Sod.BlocksSelfApproval(_current, f.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot void a fuel log you created (segregation of duties)", Status = 403 });
        await CostReversal.ReverseAsync(_db, CostEntrySource.Fuel, id, $"Fuel {f.FuelNo} voided: {i!.Reason!.Trim()}", ct);
        f.Status = DocumentStatus.Cancelled;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }
}

// ───────────────────────── Maintenance Orders ─────────────────────────
// Approving a maintenance order attributed to a project (ProjectId + CostCodeId set) rolls its cost into
// the project ledger as an Equipment CostEntry (Source=Maintenance, idempotent).
[ApiController]
[Route("api/v1/maintenance-orders")]
public class MaintenanceOrdersController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly IProjectScope _scope;
    private readonly ICurrentUser _current;
    private readonly IBudgetGuard _guard;
    public MaintenanceOrdersController(IAppDbContext db, INumberGenerator numbers, IProjectScope scope, ICurrentUser current, IBudgetGuard guard) { _db = db; _numbers = numbers; _scope = scope; _current = current; _guard = guard; }

    public record MaintenanceOrderDto(long Id, string MaintNo, long EquipmentId, string? EquipmentName, long? ProjectId, MaintenanceType Type,
        DateTime ServiceDate, string? ServiceProvider, decimal Cost, DateTime? NextServiceDate, long? CostCodeId, string? CostCodeName, DocumentStatus Status);
    public record MaintenanceOrderInput(long EquipmentId, long? ProjectId, MaintenanceType Type, DateTime ServiceDate, string? ServiceProvider, decimal Cost, DateTime? NextServiceDate, long? CostCodeId);

    private IQueryable<MaintenanceOrder> Q() => _db.Set<MaintenanceOrder>().Include(m => m.Equipment).Include(m => m.CostCode);
    private static MaintenanceOrderDto Map(MaintenanceOrder m) => new(m.Id, m.MaintNo, m.EquipmentId, m.Equipment?.Name, m.ProjectId, m.Type,
        m.ServiceDate, m.ServiceProvider, m.Cost, m.NextServiceDate, m.CostCodeId, m.CostCode == null ? null : m.CostCode.Code + " · " + m.CostCode.Name, m.Status);

    private async Task<bool> CostCodeOkAsync(long? projectId, long? costCodeId, CancellationToken ct) =>
        !(projectId is long pid && costCodeId is long ccid) || await _db.Set<CostCode>().AnyAsync(c => c.Id == ccid && (c.ProjectId == pid || c.ProjectId == null), ct);

    [HttpGet, HasPermission("Equipment.Read")]
    public async Task<IActionResult> List([FromQuery] long? equipmentId, [FromQuery] long? projectId,
        [FromQuery] string? status, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (equipmentId.HasValue) query = query.Where(m => m.EquipmentId == equipmentId);
        if (projectId.HasValue) query = query.Where(m => m.ProjectId == projectId);
        if (Enum.TryParse<DocumentStatus>(status, true, out var st)) query = query.Where(m => m.Status == st);
        if (createdById.HasValue) query = query.Where(m => m.CreatedById == createdById);
        if (from.HasValue) query = query.Where(m => m.CreatedAtUtc >= from.Value);
        if (to.HasValue)   query = query.Where(m => m.CreatedAtUtc < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => x.ProjectId == null || __ids.Contains(x.ProjectId.Value)); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(m => m.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpGet("{id:long}"), HasPermission("Equipment.Read")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var m = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (m is null) return NotFound();
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); if (m.ProjectId != null && !__ids.Contains(m.ProjectId.Value)) return NotFound(); }
        return Ok(Map(m));
    }

    // Maintenance-centre overview: KPIs, cost roll-up, breakdown-by-type/status, cost-by-month, and the
    // preventive-maintenance SERVICE SCHEDULE (per equipment = the next-service date of its most-recent
    // approved order). Project-scoped exactly like List, so a user only sees maintenance for their projects.
    [HttpGet("overview"), HasPermission("Equipment.Read")]
    public async Task<IActionResult> Overview([FromQuery] int dueWindowDays = 30, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => x.ProjectId == null || __ids.Contains(x.ProjectId.Value)); }
        var all = await query.ToListAsync(ct);

        var today = DateTime.UtcNow.Date;
        var monthStart = new DateTime(today.Year, today.Month, 1);
        var yearStart = new DateTime(today.Year, 1, 1);
        if (dueWindowDays < 1) dueWindowDays = 30;

        var approved = all.Where(m => m.Status == DocumentStatus.Approved).ToList();

        var totalOrders = all.Count;
        var pendingApproval = all.Count(m => m.Status == DocumentStatus.Submitted || m.Status == DocumentStatus.UnderReview);
        var openOrders = all.Count(m => m.Status is DocumentStatus.Draft or DocumentStatus.Submitted or DocumentStatus.UnderReview or DocumentStatus.Returned);

        var costThisMonth = approved.Where(m => m.ServiceDate >= monthStart).Sum(m => m.Cost);
        var costYtd = approved.Where(m => m.ServiceDate >= yearStart).Sum(m => m.Cost);
        var costTotal = approved.Sum(m => m.Cost);

        var byType = Enum.GetValues<MaintenanceType>().Select(t => new {
            type = t.ToString(),
            count = all.Count(m => m.Type == t),
            cost = approved.Where(m => m.Type == t).Sum(m => m.Cost)
        }).ToList();

        var byStatus = all.GroupBy(m => m.Status)
            .Select(g => new { status = g.Key.ToString(), count = g.Count() })
            .OrderByDescending(x => x.count).ToList();

        var costByMonth = Enumerable.Range(0, 6).Select(i => {
            var ms = monthStart.AddMonths(-5 + i);
            var me = ms.AddMonths(1);
            return new { period = ms.ToString("MMM yy"), cost = approved.Where(m => m.ServiceDate >= ms && m.ServiceDate < me).Sum(m => m.Cost) };
        }).ToList();

        // Service schedule — per equipment, the NextServiceDate of its most-recent approved order (that set one).
        var schedule = approved
            .Where(m => m.NextServiceDate != null)
            .GroupBy(m => m.EquipmentId)
            .Select(g => g.OrderByDescending(m => m.ServiceDate).ThenByDescending(m => m.Id).First())
            .Select(m => new {
                equipmentId = m.EquipmentId,
                equipment = m.Equipment == null ? ("EQP#" + m.EquipmentId) : (m.Equipment.EquipmentCode + " · " + m.Equipment.Name),
                lastServiceDate = m.ServiceDate,
                nextServiceDate = m.NextServiceDate!.Value,
                type = m.Type.ToString(),
                daysUntil = (int)(m.NextServiceDate!.Value.Date - today).TotalDays
            })
            .OrderBy(x => x.nextServiceDate)
            .ToList();

        var overdue = schedule.Count(x => x.daysUntil < 0);
        var dueSoon = schedule.Count(x => x.daysUntil >= 0 && x.daysUntil <= dueWindowDays);

        return Ok(new {
            totalOrders, openOrders, pendingApproval, approvedCount = approved.Count,
            costThisMonth, costYtd, costTotal,
            overdue, dueSoon, dueWindowDays,
            byType, byStatus, costByMonth,
            schedule = schedule.Take(25)
        });
    }

    [HttpPost, HasPermission("Equipment.Create")]
    public async Task<IActionResult> Create([FromBody] MaintenanceOrderInput i, CancellationToken ct)
    {
        if (!await _db.Set<Equipment>().AnyAsync(e => e.Id == i.EquipmentId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid equipment" });
        if (i.ProjectId != null && !_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(i.ProjectId.Value)) return NotFound();
        if (!await CostCodeOkAsync(i.ProjectId, i.CostCodeId, ct)) return BadRequest(new ProblemDetails { Title = "That cost code does not belong to this project" });
        if (InputGuards.First(InputGuards.NonNeg("Cost", i.Cost)) is { } g) return BadRequest(new ProblemDetails { Title = g });
        var m = new MaintenanceOrder { MaintNo = await _numbers.NextAsync("MAINTENANCE", null, ct), EquipmentId = i.EquipmentId, ProjectId = i.ProjectId, Type = i.Type, ServiceDate = i.ServiceDate, ServiceProvider = i.ServiceProvider?.Trim(), Cost = i.Cost, NextServiceDate = i.NextServiceDate, CostCodeId = i.CostCodeId, Status = DocumentStatus.Draft };
        _db.Set<MaintenanceOrder>().Add(m); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == m.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Equipment.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] MaintenanceOrderInput i, CancellationToken ct)
    {
        var m = await _db.Set<MaintenanceOrder>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (m is null) return NotFound();
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); if (m.ProjectId != null && !__ids.Contains(m.ProjectId.Value)) return NotFound(); }
        if (m.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = "Only a draft or returned maintenance order can be edited — a submitted one is locked while it awaits approval" });
        if (i.ProjectId != null && !_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(i.ProjectId.Value)) return NotFound();
        if (!await CostCodeOkAsync(i.ProjectId, i.CostCodeId, ct)) return BadRequest(new ProblemDetails { Title = "That cost code does not belong to this project" });
        if (InputGuards.First(InputGuards.NonNeg("Cost", i.Cost)) is { } g) return BadRequest(new ProblemDetails { Title = g });
        m.EquipmentId = i.EquipmentId; m.ProjectId = i.ProjectId; m.Type = i.Type; m.ServiceDate = i.ServiceDate; m.ServiceProvider = i.ServiceProvider?.Trim(); m.Cost = i.Cost; m.NextServiceDate = i.NextServiceDate; m.CostCodeId = i.CostCodeId;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Equipment.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var m = await _db.Set<MaintenanceOrder>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (m is null) return NotFound();
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); if (m.ProjectId != null && !__ids.Contains(m.ProjectId.Value)) return NotFound(); }
        if (m.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "An approved maintenance order cannot be deleted" });
        _db.Set<MaintenanceOrder>().Remove(m); await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("{id:long}/submit"), HasPermission("Equipment.Edit")]
    public Task<IActionResult> Submit(long id, CancellationToken ct) => Move(id, DocumentStatus.Submitted, new[] { DocumentStatus.Draft, DocumentStatus.Returned }, ct);
    [HttpPost("{id:long}/approve"), HasPermission("Equipment.Approve")]
    public Task<IActionResult> Approve(long id, CancellationToken ct) => Move(id, DocumentStatus.Approved, new[] { DocumentStatus.Submitted, DocumentStatus.UnderReview }, ct);
    [HttpPost("{id:long}/reject"), HasPermission("Equipment.Approve")]
    public Task<IActionResult> Reject(long id, CancellationToken ct) => Move(id, DocumentStatus.Rejected, new[] { DocumentStatus.Submitted, DocumentStatus.UnderReview }, ct);

    private async Task<IActionResult> Move(long id, DocumentStatus to, DocumentStatus[] from, CancellationToken ct)
    {
        var m = await _db.Set<MaintenanceOrder>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (m is null) return NotFound();
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); if (m.ProjectId != null && !__ids.Contains(m.ProjectId.Value)) return NotFound(); }
        if (!from.Contains(m.Status)) return BadRequest(new ProblemDetails { Title = $"Cannot move a {m.Status} maintenance order to {to}" });
        if (to == DocumentStatus.Approved && Sod.BlocksSelfApproval(_current, m.CreatedById)) return StatusCode(403, new ProblemDetails { Status = 403, Title = "You cannot approve a maintenance order you created (segregation of duties)" });
        // Phase 5 — attribution required: a maintenance order WITH cost must be attributed to a project +
        // cost code before approval (previously the cost silently skipped the ledger when either was blank).
        if (to == DocumentStatus.Approved && m.Cost > 0 && (m.ProjectId is null || m.CostCodeId is null))
            return BadRequest(new ProblemDetails { Title = $"Maintenance order {m.MaintNo} has a cost of {m.Cost:0.###} KD but no project/cost-code attribution — set both before approving so the cost lands in the project ledger." });
        // Cost-Center budget gate — project-attributed maintenance posts Actual cost, so it must fit the center's allocation.
        if (to == DocumentStatus.Approved && m.ProjectId is long gpid && m.CostCodeId is long gccid && m.Cost > 0
            && await _guard.CheckAsync(gpid, new[] { (gccid, m.Cost) }, BudgetStage.Actual, _current.IsSuperAdmin, ct: ct) is { } gateErr)
            return Conflict(new ProblemDetails { Title = gateErr, Status = 409 });
        m.Status = to;
        // Roll the maintenance cost into the project ledger on approval (idempotent), when attributed to a project + cost code.
        if (to == DocumentStatus.Approved && m.ProjectId is long pid && m.CostCodeId is long ccid && m.Cost > 0
            && !await _db.Set<CostEntry>().AnyAsync(e => e.Source == CostEntrySource.Maintenance && e.SourceId == m.Id, ct))
            _db.Set<CostEntry>().Add(new CostEntry { ProjectId = pid, CostCodeId = ccid, CostType = CostType.Equipment, EntryDate = m.ServiceDate, Amount = m.Cost, Source = CostEntrySource.Maintenance, SourceId = m.Id, Description = "Maintenance " + m.MaintNo });
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    public record VoidInput(string? Reason);

    /// <summary>Phase 5 — void an APPROVED maintenance order: reverses its ledger entry and cancels the document.</summary>
    [HttpPost("{id:long}/void"), HasPermission("Equipment.Approve")]
    public async Task<IActionResult> Void(long id, [FromBody] VoidInput i, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(i?.Reason)) return BadRequest(new ProblemDetails { Title = "A reason is required to void a financial document" });
        var m = await _db.Set<MaintenanceOrder>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (m is null) return NotFound();
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); if (m.ProjectId != null && !__ids.Contains(m.ProjectId.Value)) return NotFound(); }
        if (m.Status != DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = $"Only an approved maintenance order can be voided (this one is {m.Status}) — drafts can simply be deleted." });
        if (Sod.BlocksSelfApproval(_current, m.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot void a maintenance order you created (segregation of duties)", Status = 403 });
        await CostReversal.ReverseAsync(_db, CostEntrySource.Maintenance, id, $"Maintenance {m.MaintNo} voided: {i!.Reason!.Trim()}", ct);
        m.Status = DocumentStatus.Cancelled;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }
}
