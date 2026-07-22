using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ───────────────────────── Vendors ─────────────────────────
[ApiController]
[Route("api/v1/vendors")]
public class VendorsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    public VendorsController(IAppDbContext db, INumberGenerator numbers) { _db = db; _numbers = numbers; }

    public record VendorDto(long Id, string VendorCode, string Name, string? ContactPerson, string? Email, string? Mobile, string? Address, string? TaxNumber, string? Category, decimal Rating, bool IsActive, string? RowVersion);
    public record VendorInput(string Name, string? ContactPerson, string? Email, string? Mobile, string? Address, string? TaxNumber, string? Category, decimal Rating, bool IsActive, string? RowVersion = null);
    private static VendorDto Map(Vendor v) => new(v.Id, v.VendorCode, v.Name, v.ContactPerson, v.Email, v.Mobile, v.Address, v.TaxNumber, v.Category, v.Rating, v.IsActive, Concurrency.Token(v));

    [HttpGet, HasPermission("Vendors.Read")]
    public async Task<IActionResult> List([FromQuery] string? q,
        [FromQuery] bool? isActive, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = _db.Set<Vendor>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(v => v.Name.Contains(q) || v.VendorCode.Contains(q));
        if (isActive.HasValue)   query = query.Where(v => v.IsActive == isActive);
        if (createdById.HasValue) query = query.Where(v => v.CreatedById == createdById);
        if (from.HasValue) query = query.Where(v => v.CreatedAtUtc >= from.Value);
        if (to.HasValue)   query = query.Where(v => v.CreatedAtUtc < to.Value.AddDays(1));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(v => v.Name).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpPost, HasPermission("Vendors.Create")]
    public async Task<IActionResult> Create([FromBody] VendorInput i, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(i.Name)) return BadRequest(new ProblemDetails { Title = "Vendor name is required" });
        var v = new Vendor { VendorCode = await _numbers.NextAsync("VENDOR", null, ct), Name = i.Name.Trim(), ContactPerson = i.ContactPerson?.Trim(), Email = i.Email?.Trim(), Mobile = i.Mobile?.Trim(), Address = i.Address?.Trim(), TaxNumber = i.TaxNumber?.Trim(), Category = i.Category?.Trim(), Rating = i.Rating, IsActive = i.IsActive };
        _db.Set<Vendor>().Add(v); await _db.SaveChangesAsync(ct);
        return Ok(Map(v));
    }

    [HttpPut("{id:long}"), HasPermission("Vendors.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] VendorInput i, CancellationToken ct)
    {
        var v = await _db.Set<Vendor>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return NotFound();
        v.Name = i.Name.Trim(); v.ContactPerson = i.ContactPerson?.Trim(); v.Email = i.Email?.Trim(); v.Mobile = i.Mobile?.Trim(); v.Address = i.Address?.Trim(); v.TaxNumber = i.TaxNumber?.Trim(); v.Category = i.Category?.Trim(); v.Rating = i.Rating; v.IsActive = i.IsActive;
        Concurrency.Stamp(_db, v, i.RowVersion);   // stale edit → 409 via DbExceptionMiddleware
        await _db.SaveChangesAsync(ct);
        return Ok(Map(v));
    }

    [HttpDelete("{id:long}"), HasPermission("Vendors.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var v = await _db.Set<Vendor>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return NotFound();
        if (await _db.Set<PurchaseOrder>().AnyAsync(p => p.VendorId == id, ct)) return BadRequest(new ProblemDetails { Title = "Vendor has purchase orders" });
        _db.Set<Vendor>().Remove(v); await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    // ───────────────────────── Vendor performance (RFQ Phase 4) ─────────────────────────
    [HttpGet("performance"), HasPermission("Vendors.Read")]
    public async Task<IActionResult> Performance(CancellationToken ct)
        => Ok(new { data = await VendorPerformanceEngine.ComputeAsync(_db, null, ct) });

    [HttpGet("{id:long}/performance"), HasPermission("Vendors.Read")]
    public async Task<IActionResult> PerformanceOne(long id, CancellationToken ct)
    {
        var rows = await VendorPerformanceEngine.ComputeAsync(_db, id, ct);
        return rows.Count == 0 ? NotFound() : Ok(rows[0]);
    }
}

// ───────────────────────── Materials ─────────────────────────
[ApiController]
[Route("api/v1/materials")]
public class MaterialsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    public MaterialsController(IAppDbContext db, INumberGenerator numbers) { _db = db; _numbers = numbers; }

    public record MaterialDto(long Id, string MaterialCode, string Name, string? Unit, string? Category, decimal MinStockLevel, decimal StandardCost, bool IsActive);
    public record MaterialInput(string Name, string? Unit, string? Category, decimal MinStockLevel, decimal StandardCost, bool IsActive);
    private static MaterialDto Map(Material m) => new(m.Id, m.MaterialCode, m.Name, m.Unit, m.Category, m.MinStockLevel, m.StandardCost, m.IsActive);

    [HttpGet, HasPermission("Inventory.Read")]
    public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = _db.Set<Material>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(m => m.Name.Contains(q) || m.MaterialCode.Contains(q));
        var total = await query.CountAsync(ct);
        var data = await query.OrderBy(m => m.Name).Skip((page - 1) * pageSize).Take(pageSize).Select(m => Map(m)).ToListAsync(ct);
        return Ok(new { data, page, pageSize, total });
    }

    [HttpPost, HasPermission("Inventory.Create")]
    public async Task<IActionResult> Create([FromBody] MaterialInput i, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(i.Name)) return BadRequest(new ProblemDetails { Title = "Material name is required" });
        var m = new Material { MaterialCode = await _numbers.NextAsync("MATERIAL", null, ct), Name = i.Name.Trim(), Unit = i.Unit?.Trim(), Category = i.Category?.Trim(), MinStockLevel = i.MinStockLevel, StandardCost = i.StandardCost, IsActive = i.IsActive };
        _db.Set<Material>().Add(m); await _db.SaveChangesAsync(ct);
        return Ok(Map(m));
    }

    [HttpPut("{id:long}"), HasPermission("Inventory.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] MaterialInput i, CancellationToken ct)
    {
        var m = await _db.Set<Material>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (m is null) return NotFound();
        m.Name = i.Name.Trim(); m.Unit = i.Unit?.Trim(); m.Category = i.Category?.Trim(); m.MinStockLevel = i.MinStockLevel; m.StandardCost = i.StandardCost; m.IsActive = i.IsActive;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(m));
    }

    [HttpDelete("{id:long}"), HasPermission("Inventory.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var m = await _db.Set<Material>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (m is null) return NotFound();
        _db.Set<Material>().Remove(m); await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}

// ───────────────────────── Warehouses ─────────────────────────
[ApiController]
[Route("api/v1/warehouses")]
public class WarehousesController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly IProjectScope _scope;
    public WarehousesController(IAppDbContext db, INumberGenerator numbers, IProjectScope scope) { _db = db; _numbers = numbers; _scope = scope; }

    public record WarehouseDto(long Id, string Code, string Name, string? Location, bool IsSite, long? ProjectId, bool IsActive);
    public record WarehouseInput(string Name, string? Location, bool IsSite, long? ProjectId, bool IsActive);
    private static WarehouseDto Map(Warehouse w) => new(w.Id, w.Code, w.Name, w.Location, w.IsSite, w.ProjectId, w.IsActive);

    [HttpGet, HasPermission("Inventory.Read")]
    public async Task<IActionResult> List([FromQuery] string? q, CancellationToken ct = default)
    {
        var query = _db.Set<Warehouse>().AsNoTracking();
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(w => w.ProjectId == null || __ids.Contains(w.ProjectId.Value)); }
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(w => w.Name.Contains(q) || w.Code.Contains(q));
        var data = await query.OrderBy(w => w.Name).Select(w => Map(w)).ToListAsync(ct);
        return Ok(new { data, page = 1, pageSize = data.Count, total = data.Count });
    }

    [HttpPost, HasPermission("Inventory.Create")]
    public async Task<IActionResult> Create([FromBody] WarehouseInput i, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(i.Name)) return BadRequest(new ProblemDetails { Title = "Warehouse name is required" });
        if (i.ProjectId != null && !_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(i.ProjectId.Value)) return NotFound();
        var w = new Warehouse { Code = await _numbers.NextAsync("WAREHOUSE", null, ct), Name = i.Name.Trim(), Location = i.Location?.Trim(), IsSite = i.IsSite, ProjectId = i.ProjectId, IsActive = i.IsActive };
        _db.Set<Warehouse>().Add(w); await _db.SaveChangesAsync(ct);
        return Ok(Map(w));
    }

    [HttpPut("{id:long}"), HasPermission("Inventory.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] WarehouseInput i, CancellationToken ct)
    {
        var w = await _db.Set<Warehouse>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (w is null) return NotFound();
        if (w.ProjectId != null && !_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(w.ProjectId.Value)) return NotFound();
        if (i.ProjectId != null && !_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(i.ProjectId.Value)) return NotFound();
        w.Name = i.Name.Trim(); w.Location = i.Location?.Trim(); w.IsSite = i.IsSite; w.ProjectId = i.ProjectId; w.IsActive = i.IsActive;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(w));
    }

    [HttpDelete("{id:long}"), HasPermission("Inventory.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var w = await _db.Set<Warehouse>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (w is null) return NotFound();
        if (w.ProjectId != null && !_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(w.ProjectId.Value)) return NotFound();
        _db.Set<Warehouse>().Remove(w); await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}
