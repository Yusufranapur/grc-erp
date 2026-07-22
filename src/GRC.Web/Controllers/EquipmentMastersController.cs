using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ───────────────────────── Equipment Categories ─────────────────────────
[ApiController]
[Route("api/v1/equipment-categories")]
public class EquipmentCategoriesController : ControllerBase
{
    private readonly IAppDbContext _db;
    public EquipmentCategoriesController(IAppDbContext db) { _db = db; }

    public record CategoryDto(long Id, string Name, bool IsActive);
    public record CategoryInput(string Name, bool IsActive);
    private static CategoryDto Map(EquipmentCategory c) => new(c.Id, c.Name, c.IsActive);

    [HttpGet, HasPermission("Equipment.Read")]
    public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = _db.Set<EquipmentCategory>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(c => c.Name.Contains(q));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(c => c.Name).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpPost, HasPermission("Equipment.Create")]
    public async Task<IActionResult> Create([FromBody] CategoryInput i, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(i.Name)) return BadRequest(new ProblemDetails { Title = "Category name is required" });
        var c = new EquipmentCategory { Name = i.Name.Trim(), IsActive = i.IsActive };
        _db.Set<EquipmentCategory>().Add(c); await _db.SaveChangesAsync(ct);
        return Ok(Map(c));
    }

    [HttpPut("{id:long}"), HasPermission("Equipment.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] CategoryInput i, CancellationToken ct)
    {
        var c = await _db.Set<EquipmentCategory>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        c.Name = i.Name.Trim(); c.IsActive = i.IsActive;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(c));
    }

    [HttpDelete("{id:long}"), HasPermission("Equipment.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var c = await _db.Set<EquipmentCategory>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        if (await _db.Set<Equipment>().AnyAsync(e => e.CategoryId == id, ct)) return BadRequest(new ProblemDetails { Title = "Category is in use by equipment" });
        _db.Set<EquipmentCategory>().Remove(c); await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}

// ───────────────────────── Equipment ─────────────────────────
[ApiController]
[Route("api/v1/equipment")]
public class EquipmentController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    public EquipmentController(IAppDbContext db, INumberGenerator numbers) { _db = db; _numbers = numbers; }

    public record EquipmentDto(long Id, string EquipmentCode, string Name, long CategoryId, string? CategoryName,
        string? AssetNo, string? SerialNo, string? RegistrationNo, string? Brand, string? Model, int? Year,
        DateTime? PurchaseDate, decimal PurchaseCost, decimal CurrentValue, decimal HourlyRate, OwnershipType OwnershipType,
        long? SupplierVendorId, EquipmentStatus Status);
    public record EquipmentInput(string Name, long CategoryId, string? AssetNo, string? SerialNo, string? RegistrationNo,
        string? Brand, string? Model, int? Year, DateTime? PurchaseDate, decimal PurchaseCost, decimal CurrentValue, decimal HourlyRate,
        OwnershipType OwnershipType, long? SupplierVendorId, EquipmentStatus Status);

    private IQueryable<Equipment> Q() => _db.Set<Equipment>().Include(e => e.Category);
    private static EquipmentDto Map(Equipment e) => new(e.Id, e.EquipmentCode, e.Name, e.CategoryId, e.Category == null ? null : e.Category.Name,
        e.AssetNo, e.SerialNo, e.RegistrationNo, e.Brand, e.Model, e.Year, e.PurchaseDate, e.PurchaseCost, e.CurrentValue, e.HourlyRate,
        e.OwnershipType, e.SupplierVendorId, e.Status);

    [HttpGet, HasPermission("Equipment.Read")]
    public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(e => e.Name.Contains(q) || e.EquipmentCode.Contains(q));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(e => e.Name).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpGet("{id:long}"), HasPermission("Equipment.Read")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var e = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return e is null ? NotFound() : Ok(Map(e));
    }

    [HttpPost, HasPermission("Equipment.Create")]
    public async Task<IActionResult> Create([FromBody] EquipmentInput i, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(i.Name)) return BadRequest(new ProblemDetails { Title = "Equipment name is required" });
        if (!await _db.Set<EquipmentCategory>().AnyAsync(c => c.Id == i.CategoryId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid category" });
        if (InputGuards.First(InputGuards.NonNeg("Purchase cost", i.PurchaseCost), InputGuards.NonNeg("Current value", i.CurrentValue), InputGuards.NonNeg("Hourly rate", i.HourlyRate)) is { } verr) return BadRequest(new ProblemDetails { Title = verr });
        var e = new Equipment
        {
            EquipmentCode = await _numbers.NextAsync("EQUIPMENT", null, ct),
            Name = i.Name.Trim(), CategoryId = i.CategoryId,
            AssetNo = i.AssetNo?.Trim(), SerialNo = i.SerialNo?.Trim(), RegistrationNo = i.RegistrationNo?.Trim(),
            Brand = i.Brand?.Trim(), Model = i.Model?.Trim(), Year = i.Year, PurchaseDate = i.PurchaseDate,
            PurchaseCost = i.PurchaseCost, CurrentValue = i.CurrentValue, HourlyRate = i.HourlyRate, OwnershipType = i.OwnershipType,
            SupplierVendorId = i.SupplierVendorId, Status = i.Status
        };
        _db.Set<Equipment>().Add(e); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == e.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Equipment.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] EquipmentInput i, CancellationToken ct)
    {
        var e = await _db.Set<Equipment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (!await _db.Set<EquipmentCategory>().AnyAsync(c => c.Id == i.CategoryId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid category" });
        if (InputGuards.First(InputGuards.NonNeg("Purchase cost", i.PurchaseCost), InputGuards.NonNeg("Current value", i.CurrentValue), InputGuards.NonNeg("Hourly rate", i.HourlyRate)) is { } verr) return BadRequest(new ProblemDetails { Title = verr });
        e.Name = i.Name.Trim(); e.CategoryId = i.CategoryId;
        e.AssetNo = i.AssetNo?.Trim(); e.SerialNo = i.SerialNo?.Trim(); e.RegistrationNo = i.RegistrationNo?.Trim();
        e.Brand = i.Brand?.Trim(); e.Model = i.Model?.Trim(); e.Year = i.Year; e.PurchaseDate = i.PurchaseDate;
        e.PurchaseCost = i.PurchaseCost; e.CurrentValue = i.CurrentValue; e.HourlyRate = i.HourlyRate; e.OwnershipType = i.OwnershipType;
        e.SupplierVendorId = i.SupplierVendorId; e.Status = i.Status;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Equipment.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var e = await _db.Set<Equipment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        _db.Set<Equipment>().Remove(e); await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}
