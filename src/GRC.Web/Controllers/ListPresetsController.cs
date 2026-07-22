using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ───────────────────────── Saved filter presets (per-user) ─────────────────────────
// Every authenticated user manages only their OWN saved filter presets for each list page
// (no permission gate — it's personal, like the notification inbox). The SPA stores the active
// filter map as JSON and re-applies it when the preset is picked.
[ApiController]
[Route("api/v1/list-presets")]
[Authorize]
public class ListPresetsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _current;
    public ListPresetsController(IAppDbContext db, ICurrentUser current) { _db = db; _current = current; }

    public record PresetDto(long id, string slug, string name, string filtersJson, bool isFavorite);
    public record SavePresetReq(string? slug, string? name, string? filtersJson, bool isFavorite);
    public record FavoriteReq(bool isFavorite);

    // GET /api/v1/list-presets?slug=inquiries  → this user's presets for that page (favorites first)
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? slug, CancellationToken ct)
    {
        var uid = _current.UserId ?? 0;
        var q = _db.Set<UserListPreset>().Where(p => p.UserId == uid);
        if (!string.IsNullOrWhiteSpace(slug)) q = q.Where(p => p.PageSlug == slug);
        var rows = await q.OrderByDescending(p => p.IsFavorite).ThenBy(p => p.Name)
            .Select(p => new PresetDto(p.Id, p.PageSlug, p.Name, p.FiltersJson, p.IsFavorite))
            .ToListAsync(ct);
        return Ok(new { data = rows, total = rows.Count });
    }

    // POST /api/v1/list-presets  → create, or update in place when the same name is re-saved for this page
    [HttpPost]
    public async Task<IActionResult> Save([FromBody] SavePresetReq req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.slug) || string.IsNullOrWhiteSpace(req.name))
            return BadRequest(new ProblemDetails { Title = "A page and a preset name are required.", Status = 400 });
        var uid = _current.UserId ?? 0;
        var slug = req.slug.Trim();
        var name = req.name.Trim();
        var json = string.IsNullOrWhiteSpace(req.filtersJson) ? "{}" : req.filtersJson;
        var existing = await _db.Set<UserListPreset>()
            .FirstOrDefaultAsync(p => p.UserId == uid && p.PageSlug == slug && p.Name == name, ct);
        if (existing != null) { existing.FiltersJson = json; existing.IsFavorite = req.isFavorite; }
        else _db.Set<UserListPreset>().Add(new UserListPreset { UserId = uid, PageSlug = slug, Name = name, FiltersJson = json, IsFavorite = req.isFavorite });
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true });
    }

    // PUT /api/v1/list-presets/{id}/favorite  → pin/unpin (owner only)
    [HttpPut("{id:long}/favorite")]
    public async Task<IActionResult> Favorite(long id, [FromBody] FavoriteReq req, CancellationToken ct)
    {
        var uid = _current.UserId ?? 0;
        var p = await _db.Set<UserListPreset>().FirstOrDefaultAsync(x => x.Id == id && x.UserId == uid, ct);
        if (p == null) return NotFound();
        p.IsFavorite = req.isFavorite;
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true });
    }

    // DELETE /api/v1/list-presets/{id}  → owner only
    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var uid = _current.UserId ?? 0;
        var p = await _db.Set<UserListPreset>().FirstOrDefaultAsync(x => x.Id == id && x.UserId == uid, ct);
        if (p == null) return NotFound();
        _db.Set<UserListPreset>().Remove(p);
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true });
    }
}
