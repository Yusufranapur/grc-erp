using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ───────────────────────── Stock (on-hand, read-only) ─────────────────────────
[ApiController]
[Route("api/v1/stock")]
public class StockController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly IProjectScope _scope;
    public StockController(IAppDbContext db, IProjectScope scope) { _db = db; _scope = scope; }

    [HttpGet, HasPermission("Inventory.Read")]
    public async Task<IActionResult> OnHand(CancellationToken ct)
    {
        var txns = _db.Set<StockTxn>().AsNoTracking();
        if (!_scope.IsAdmin)
        {
            var __ids = await _scope.VisibleProjectIdsAsync(ct);
            var __whs = await _db.Set<Warehouse>().Where(w => w.ProjectId == null || __ids.Contains(w.ProjectId.Value)).Select(w => w.Id).ToListAsync(ct);
            txns = txns.Where(s => __whs.Contains(s.WarehouseId));
        }
        var rows = await txns
            .GroupBy(s => new { s.MaterialId, s.WarehouseId })
            .Select(g => new
            {
                materialId = g.Key.MaterialId,
                warehouseId = g.Key.WarehouseId,
                onHand = g.Sum(x => (x.Type == StockTxnType.In || x.Type == StockTxnType.TransferIn || x.Type == StockTxnType.Adjust) ? x.Quantity : -x.Quantity),
            }).ToListAsync(ct);

        var materials = await _db.Set<Material>().AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.Name, ct);
        var warehouses = await _db.Set<Warehouse>().AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Name, ct);
        var data = rows.Select(r => new
        {
            r.materialId, materialName = materials.GetValueOrDefault(r.materialId, "?"),
            r.warehouseId, warehouseName = warehouses.GetValueOrDefault(r.warehouseId, "?"),
            r.onHand,
        });
        return Ok(new { data, page = 1, pageSize = rows.Count, total = rows.Count });
    }

    /// <summary>Materials whose total on-hand (across visible warehouses) has fallen below their reorder level.</summary>
    [HttpGet("low-stock"), HasPermission("Inventory.Read")]
    public async Task<IActionResult> LowStock(CancellationToken ct)
    {
        var txns = _db.Set<StockTxn>().AsNoTracking();
        if (!_scope.IsAdmin)
        {
            var __ids = await _scope.VisibleProjectIdsAsync(ct);
            var __whs = await _db.Set<Warehouse>().Where(w => w.ProjectId == null || __ids.Contains(w.ProjectId.Value)).Select(w => w.Id).ToListAsync(ct);
            txns = txns.Where(s => __whs.Contains(s.WarehouseId));
        }
        var onHand = await txns.GroupBy(s => s.MaterialId)
            .Select(g => new { materialId = g.Key, qty = g.Sum(x => (x.Type == StockTxnType.In || x.Type == StockTxnType.TransferIn || x.Type == StockTxnType.Adjust) ? x.Quantity : -x.Quantity) })
            .ToListAsync(ct);
        var oh = onHand.ToDictionary(x => x.materialId, x => x.qty);
        var mats = await _db.Set<Material>().AsNoTracking().Where(m => m.IsActive && m.MinStockLevel > 0).ToListAsync(ct);
        var data = mats
            .Select(m => new { materialId = m.Id, m.MaterialCode, materialName = m.Name, m.Unit, minStock = m.MinStockLevel, onHand = oh.GetValueOrDefault(m.Id, 0m), shortBy = m.MinStockLevel - oh.GetValueOrDefault(m.Id, 0m) })
            .Where(x => x.onHand < x.minStock)
            .OrderByDescending(x => x.shortBy)
            .ToList();
        return Ok(new { data, page = 1, pageSize = data.Count, total = data.Count });
    }
}

// ───────────────────────── Material Consumption (→ Actual, Material) ─────────────────────────
[ApiController]
[Route("api/v1/consumption")]
public class MaterialConsumptionController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly IProjectScope _scope;
    private readonly ICurrentUser _current;
    private readonly IBudgetGuard _guard;
    public MaterialConsumptionController(IAppDbContext db, IProjectScope scope, ICurrentUser current, IBudgetGuard guard) { _db = db; _scope = scope; _current = current; _guard = guard; }

    public record ConsDto(long Id, long ProjectId, string? ProjectName, long MaterialId, string? MaterialName, long WarehouseId, decimal Quantity, decimal UnitCost, decimal Amount, long CostCodeId, string? CostCodeName, DocumentStatus Status, DateTime ConsumedDate);
    public record ConsInput(long ProjectId, long MaterialId, long WarehouseId, decimal Quantity, decimal UnitCost, long CostCodeId, DateTime ConsumedDate);

    private IQueryable<MaterialConsumption> Q() => _db.Set<MaterialConsumption>().Include(c => c.Project).Include(c => c.Material).Include(c => c.CostCode);
    private static ConsDto Map(MaterialConsumption c) => new(c.Id, c.ProjectId, c.Project?.Name, c.MaterialId, c.Material?.Name, c.WarehouseId, c.Quantity, c.UnitCost, c.Amount, c.CostCodeId, c.CostCode == null ? null : c.CostCode.Code + " · " + c.CostCode.Name, c.Status, c.ConsumedDate);

    [HttpGet, HasPermission("Inventory.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(c => c.ProjectId == projectId);
        if (createdById.HasValue) query = query.Where(c => c.CreatedById == createdById);
        if (from.HasValue) query = query.Where(c => c.CreatedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(c => c.CreatedAtUtc < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => __ids.Contains(x.ProjectId)); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(c => c.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpPost, HasPermission("Inventory.Create")]
    public async Task<IActionResult> Create([FromBody] ConsInput i, CancellationToken ct)
    {
        if (!await _db.Set<Project>().AnyAsync(p => p.Id == i.ProjectId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid project" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(i.ProjectId)) return NotFound();
        if (InputGuards.First(InputGuards.Positive("Quantity", i.Quantity), InputGuards.NonNeg("Unit cost", i.UnitCost)) is { } g) return BadRequest(new ProblemDetails { Title = g });
        if (!await _db.Set<Material>().AnyAsync(x => x.Id == i.MaterialId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid material" });
        if (!await _db.Set<Warehouse>().AnyAsync(x => x.Id == i.WarehouseId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid warehouse" });
        if (!await _db.Set<CostCode>().AnyAsync(cc => cc.Id == i.CostCodeId && (cc.ProjectId == i.ProjectId || cc.ProjectId == null), ct)) return BadRequest(new ProblemDetails { Title = "That cost code does not belong to this project" });
        var c = new MaterialConsumption { ProjectId = i.ProjectId, MaterialId = i.MaterialId, WarehouseId = i.WarehouseId, Quantity = i.Quantity, UnitCost = i.UnitCost, Amount = i.Quantity * i.UnitCost, CostCodeId = i.CostCodeId, CostType = CostType.Material, Status = DocumentStatus.Draft, ConsumedDate = i.ConsumedDate == default ? DateTime.UtcNow : i.ConsumedDate };
        _db.Set<MaterialConsumption>().Add(c); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == c.Id, ct)));
    }

    [HttpPost("{id:long}/approve"), HasPermission("Inventory.Approve")]
    public async Task<IActionResult> Approve(long id, CancellationToken ct)
    {
        var c = await _db.Set<MaterialConsumption>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(c.ProjectId)) return NotFound();
        if (c.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "Already approved" });
        if (Sod.BlocksSelfApproval(_current, c.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot approve a material consumption you recorded", Status = 403 });
        var posted = await _db.Set<CostEntry>().AnyAsync(e => e.Source == CostEntrySource.MaterialConsumption && e.SourceId == c.Id, ct);
        if (!posted)
        {
            // Prevent negative on-hand: available = Σ(In/TransferIn/Adjust) − Σ(Out/TransferOut) for this material+warehouse.
            var onHand = await _db.Set<StockTxn>().Where(s => s.MaterialId == c.MaterialId && s.WarehouseId == c.WarehouseId)
                .SumAsync(s => (s.Type == StockTxnType.In || s.Type == StockTxnType.TransferIn || s.Type == StockTxnType.Adjust) ? s.Quantity : -s.Quantity, ct);
            if (c.Quantity > onHand) return BadRequest(new ProblemDetails { Title = $"Insufficient stock: {onHand:0.###} on hand, cannot consume {c.Quantity:0.###}" });
            // Cost-Center budget gate — issuing material posts Actual cost, so it must fit the center's allocation.
            if (await _guard.CheckAsync(c.ProjectId, new[] { (c.CostCodeId, c.Amount) }, BudgetStage.Actual, _current.IsSuperAdmin, ct: ct) is { } gateErr)
                return Conflict(new ProblemDetails { Title = gateErr, Status = 409 });
        }
        c.Status = DocumentStatus.Approved;
        if (!posted)
        {
            _db.Set<CostEntry>().Add(new CostEntry { ProjectId = c.ProjectId, CostCodeId = c.CostCodeId, CostType = CostType.Material, EntryDate = c.ConsumedDate, Amount = c.Amount, Source = CostEntrySource.MaterialConsumption, SourceId = c.Id, Description = "Material consumption" });
            _db.Set<StockTxn>().Add(new StockTxn { MaterialId = c.MaterialId, WarehouseId = c.WarehouseId, ProjectId = c.ProjectId, Type = StockTxnType.Out, Quantity = c.Quantity, UnitCost = c.UnitCost, RefType = "MaterialConsumption", RefId = c.Id, TxnDate = c.ConsumedDate });
        }
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Inventory.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var c = await _db.Set<MaterialConsumption>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(c.ProjectId)) return NotFound();
        if (c.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "An approved consumption cannot be deleted — void it instead (that also puts the stock back)" });
        _db.Set<MaterialConsumption>().Remove(c); await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    public record VoidInput(string? Reason);

    /// <summary>QA P3: void an APPROVED consumption — reverses the material actual out of the project ledger
    /// AND puts the quantity back into the warehouse (a compensating Stock-In; nothing is deleted).</summary>
    [HttpPost("{id:long}/void"), HasPermission("Inventory.Approve")]
    public async Task<IActionResult> Void(long id, [FromBody] VoidInput i, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(i?.Reason)) return BadRequest(new ProblemDetails { Title = "A reason is required to void a financial document" });
        var c = await _db.Set<MaterialConsumption>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(c.ProjectId)) return NotFound();
        if (c.Status != DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = $"Only an approved consumption can be voided (this one is {c.Status})." });
        if (Sod.BlocksSelfApproval(_current, c.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot void a consumption you recorded (segregation of duties)", Status = 403 });
        if (await CostReversal.AlreadyReversedAsync(_db, CostEntrySource.MaterialConsumption, id, ct)) return BadRequest(new ProblemDetails { Title = "This consumption has already been voided." });
        // Cost reversal + stock restore + status flip: one transaction — money and stock must move together.
        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        await CostReversal.ReverseAsync(_db, CostEntrySource.MaterialConsumption, id, $"Consumption voided: {i!.Reason!.Trim()}", ct);
        _db.Set<StockTxn>().Add(new StockTxn { MaterialId = c.MaterialId, WarehouseId = c.WarehouseId, ProjectId = c.ProjectId, Type = StockTxnType.In, Quantity = c.Quantity, UnitCost = c.UnitCost, RefType = "MaterialConsumptionVoid", RefId = c.Id, TxnDate = DateTime.UtcNow });
        c.Status = DocumentStatus.Cancelled;
        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }
}
