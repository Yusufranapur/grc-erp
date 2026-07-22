using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

/// <summary>
/// Master Item & Description Library — a centralized, reusable catalogue of construction items
/// referenced by BOQ / Estimation / Quotation (and later Variation Orders / Procurement).
/// Global master (not project-scoped). Lines snapshot the item's text but may override it per project.
/// </summary>
[ApiController]
[Route("api/v1/items")]
public class ItemsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    public ItemsController(IAppDbContext db, INumberGenerator numbers) { _db = db; _numbers = numbers; }

    public record ItemDto(long Id, string ItemCode, string Name, string? Description, string? Category,
        string? Subcategory, string? Unit, decimal? DefaultRate, bool IsActive, string? RowVersion);
    public record ItemInput(string Name, string? Description, string? Category, string? Subcategory,
        string? Unit, decimal? DefaultRate, bool IsActive = true, string? RowVersion = null);

    private static ItemDto Map(Item i) => new(i.Id, i.ItemCode, i.Name, i.Description, i.Category,
        i.Subcategory, i.Unit, i.DefaultRate, i.IsActive, Concurrency.Token(i));

    // ── List (paged, searchable across code/name/category/subcategory/description) ──
    [HttpGet, HasPermission("Items.Read")]
    public async Task<IActionResult> Get([FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = _db.Set<Item>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q))
        {
            var s = q.Trim();
            query = query.Where(x => x.Name.Contains(s) || x.ItemCode.Contains(s)
                || (x.Category != null && x.Category.Contains(s))
                || (x.Subcategory != null && x.Subcategory.Contains(s))
                || (x.Description != null && x.Description.Contains(s)));
        }
        var total = await query.CountAsync(ct);
        // Materialize entities before Map so Concurrency.Token runs in memory, not in the SQL projection.
        var rows = (await query.OrderBy(x => x.Name)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct)).Select(Map).ToList();
        return Ok(new { data = rows, page, pageSize, total });
    }

    [HttpGet("{id:long}"), HasPermission("Items.Read")]
    public async Task<IActionResult> GetOne(long id, CancellationToken ct)
    {
        var i = await _db.Set<Item>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return i is null ? NotFound() : Ok(Map(i));
    }

    /// <summary>Type-ahead search for the BOQ/Estimation/Quotation item picker (active items only, top 20).</summary>
    [HttpGet("search"), HasPermission("Items.Read")]
    public async Task<IActionResult> Search([FromQuery] string? q, CancellationToken ct = default)
    {
        var query = _db.Set<Item>().AsNoTracking().Where(x => x.IsActive);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var s = q.Trim();
            query = query.Where(x => x.Name.Contains(s) || x.ItemCode.Contains(s)
                || (x.Category != null && x.Category.Contains(s))
                || (x.Description != null && x.Description.Contains(s)));
        }
        var rows = (await query.OrderBy(x => x.Name).Take(20).ToListAsync(ct)).Select(Map).ToList();
        return Ok(new { data = rows });
    }

    /// <summary>Duplicate detection: returns active items with a similar name (for "similar item exists" warnings).</summary>
    [HttpGet("similar"), HasPermission("Items.Read")]
    public async Task<IActionResult> Similar([FromQuery] string name, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name)) return Ok(new { data = Array.Empty<ItemDto>() });
        var norm = Normalize(name);
        var first = norm.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? norm;
        // Prefilter in the DB by the first token, then refine by normalized containment in memory.
        var candidates = await _db.Set<Item>().AsNoTracking()
            .Where(x => x.IsActive && x.Name.Contains(first)).Take(50).ToListAsync(ct);
        var matches = candidates
            .Where(c => { var n = Normalize(c.Name); return n == norm || n.Contains(norm) || norm.Contains(n); })
            .OrderBy(c => c.Name).Take(5).Select(Map).ToList();
        return Ok(new { data = matches });
    }

    [HttpPost, HasPermission("Items.Create")]
    public async Task<IActionResult> Create([FromBody] ItemInput input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) return BadRequest(new ProblemDetails { Title = "Item name is required" });
        var item = new Item
        {
            ItemCode = await _numbers.NextAsync("ITEM", null, ct),
            Name = input.Name.Trim(),
            Description = input.Description?.Trim(),
            Category = input.Category?.Trim(),
            Subcategory = input.Subcategory?.Trim(),
            Unit = input.Unit?.Trim(),
            DefaultRate = input.DefaultRate,
            IsActive = input.IsActive,
        };
        _db.Set<Item>().Add(item);
        await _db.SaveChangesAsync(ct);
        return Ok(Map(item));
    }

    [HttpPut("{id:long}"), HasPermission("Items.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] ItemInput input, CancellationToken ct)
    {
        var item = await _db.Set<Item>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (item is null) return NotFound();
        if (string.IsNullOrWhiteSpace(input.Name)) return BadRequest(new ProblemDetails { Title = "Item name is required" });
        item.Name = input.Name.Trim();
        item.Description = input.Description?.Trim();
        item.Category = input.Category?.Trim();
        item.Subcategory = input.Subcategory?.Trim();
        item.Unit = input.Unit?.Trim();
        item.DefaultRate = input.DefaultRate;
        item.IsActive = input.IsActive;
        Concurrency.Stamp(_db, item, input.RowVersion);   // stale edit → 409 via DbExceptionMiddleware
        await _db.SaveChangesAsync(ct);
        return Ok(Map(item));
    }

    [HttpDelete("{id:long}"), HasPermission("Items.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var item = await _db.Set<Item>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (item is null) return NotFound();
        _db.Set<Item>().Remove(item);   // soft-delete via interceptor
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    private static string Normalize(string s) =>
        new string(s.Trim().ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == ' ').ToArray())
            .Replace("  ", " ").Trim();
}
