using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// Warehouse-to-warehouse stock move. Create a Draft; Post executes it: validates source on-hand,
// then writes a paired StockTxn TransferOut (source) + TransferIn (destination). Quantity-only move.
[ApiController]
[Route("api/v1/stock-transfers")]
public class StockTransfersController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly IProjectScope _scope;
    public StockTransfersController(IAppDbContext db, INumberGenerator numbers, IProjectScope scope) { _db = db; _numbers = numbers; _scope = scope; }

    public record TransferDto(long Id, string TransferNo, long FromWarehouseId, string? FromWarehouseName, long ToWarehouseId, string? ToWarehouseName,
        long MaterialId, string? MaterialName, decimal Quantity, long? ProjectId, string? ProjectName, DocumentStatus Status, DateTime TransferDate);
    public record TransferInput(long FromWarehouseId, long ToWarehouseId, long MaterialId, decimal Quantity, DateTime TransferDate);

    private IQueryable<StockTransfer> Q() => _db.Set<StockTransfer>().Include(t => t.FromWarehouse).Include(t => t.ToWarehouse).Include(t => t.Material).Include(t => t.Project);
    private static TransferDto Map(StockTransfer t) => new(t.Id, t.TransferNo, t.FromWarehouseId, t.FromWarehouse?.Name, t.ToWarehouseId, t.ToWarehouse?.Name,
        t.MaterialId, t.Material?.Name, t.Quantity, t.ProjectId, t.Project?.Name, t.Status, t.TransferDate);

    // On-hand for a (material, warehouse): Σ In/TransferIn/Adjust − Σ Out/TransferOut (same formula as the Stock on-hand report).
    private Task<decimal> OnHandAsync(long materialId, long warehouseId, CancellationToken ct) =>
        _db.Set<StockTxn>().Where(s => s.MaterialId == materialId && s.WarehouseId == warehouseId)
            .SumAsync(s => (s.Type == StockTxnType.In || s.Type == StockTxnType.TransferIn || s.Type == StockTxnType.Adjust) ? s.Quantity : -s.Quantity, ct);

    [HttpGet, HasPermission("Inventory.Read")]
    public async Task<IActionResult> List([FromQuery] long? warehouseId, [FromQuery] long? projectId, [FromQuery] string? status, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (warehouseId.HasValue) query = query.Where(t => t.FromWarehouseId == warehouseId || t.ToWarehouseId == warehouseId);
        if (projectId.HasValue) query = query.Where(t => t.ProjectId == projectId);
        if (Enum.TryParse<DocumentStatus>(status, true, out var st)) query = query.Where(t => t.Status == st);
        if (createdById.HasValue) query = query.Where(t => t.CreatedById == createdById);
        if (from.HasValue) query = query.Where(t => t.CreatedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(t => t.CreatedAtUtc < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(t => t.ProjectId == null || __ids.Contains(t.ProjectId.Value)); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(t => t.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpGet("{id:long}"), HasPermission("Inventory.Read")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var t = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound();
        if (!_scope.IsAdmin && t.ProjectId != null && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(t.ProjectId.Value)) return NotFound();
        return Ok(Map(t));
    }

    [HttpPost, HasPermission("Inventory.Create")]
    public async Task<IActionResult> Create([FromBody] TransferInput i, CancellationToken ct)
    {
        if (i.Quantity <= 0) return BadRequest(new ProblemDetails { Title = "Quantity must be greater than zero" });
        if (i.FromWarehouseId == i.ToWarehouseId) return BadRequest(new ProblemDetails { Title = "The source and destination warehouses must be different" });
        var from = await _db.Set<Warehouse>().FirstOrDefaultAsync(w => w.Id == i.FromWarehouseId, ct);
        var to = await _db.Set<Warehouse>().FirstOrDefaultAsync(w => w.Id == i.ToWarehouseId, ct);
        if (from is null || to is null) return BadRequest(new ProblemDetails { Title = "Select valid source and destination warehouses" });
        if (!await _db.Set<Material>().AnyAsync(m => m.Id == i.MaterialId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid material" });
        if (!_scope.IsAdmin)
        {
            var __ids = await _scope.VisibleProjectIdsAsync(ct);
            bool visible(Warehouse w) => w.ProjectId == null || __ids.Contains(w.ProjectId.Value);
            if (!visible(from) || !visible(to)) return NotFound();
        }
        var t = new StockTransfer
        {
            TransferNo = await _numbers.NextAsync("STOCKTRANSFER", null, ct),
            FromWarehouseId = from.Id, ToWarehouseId = to.Id, MaterialId = i.MaterialId, Quantity = i.Quantity,
            ProjectId = to.ProjectId ?? from.ProjectId,   // a site (project) store, if either side is one — for traceability
            TransferDate = i.TransferDate == default ? DateTime.UtcNow : i.TransferDate, Status = DocumentStatus.Draft,
        };
        _db.Set<StockTransfer>().Add(t); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == t.Id, ct)));
    }

    /// <summary>Execute the transfer: guard source on-hand, then post the paired TransferOut + TransferIn (idempotent).</summary>
    [HttpPost("{id:long}/post"), HasPermission("Inventory.Approve")]
    public async Task<IActionResult> Post(long id, CancellationToken ct)
    {
        var t = await _db.Set<StockTransfer>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound();
        if (!_scope.IsAdmin && t.ProjectId != null && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(t.ProjectId.Value)) return NotFound();
        if (t.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "This transfer has already been posted" });
        var onHand = await OnHandAsync(t.MaterialId, t.FromWarehouseId, ct);
        if (t.Quantity > onHand) return BadRequest(new ProblemDetails { Title = $"Insufficient stock in the source warehouse: {onHand:0.###} on hand, cannot transfer {t.Quantity:0.###}" });
        var posted = await _db.Set<StockTxn>().AnyAsync(s => s.RefType == "StockTransfer" && s.RefId == t.Id, ct);
        if (!posted)
        {
            _db.Set<StockTxn>().Add(new StockTxn { MaterialId = t.MaterialId, WarehouseId = t.FromWarehouseId, ProjectId = t.ProjectId, Type = StockTxnType.TransferOut, Quantity = t.Quantity, UnitCost = 0, RefType = "StockTransfer", RefId = t.Id, TxnDate = t.TransferDate });
            _db.Set<StockTxn>().Add(new StockTxn { MaterialId = t.MaterialId, WarehouseId = t.ToWarehouseId, ProjectId = t.ProjectId, Type = StockTxnType.TransferIn, Quantity = t.Quantity, UnitCost = 0, RefType = "StockTransfer", RefId = t.Id, TxnDate = t.TransferDate });
        }
        t.Status = DocumentStatus.Approved; await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Inventory.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var t = await _db.Set<StockTransfer>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound();
        if (!_scope.IsAdmin && t.ProjectId != null && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(t.ProjectId.Value)) return NotFound();
        if (t.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "A posted transfer cannot be deleted" });
        _db.Set<StockTransfer>().Remove(t); await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}
