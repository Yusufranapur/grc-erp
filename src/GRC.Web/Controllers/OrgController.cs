using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ───────────────────────── Departments ─────────────────────────
[ApiController]
[Route("api/v1/departments")]
public class DepartmentsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    public DepartmentsController(IAppDbContext db, INumberGenerator numbers) { _db = db; _numbers = numbers; }

    public record DepartmentDto(long Id, string Code, string Name, long? ParentDepartmentId, string? ParentDepartmentName, bool IsActive);
    public record DepartmentInput(string Name, long? ParentDepartmentId, bool IsActive);

    [HttpGet, HasPermission("Departments.Read")]
    public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = _db.Set<Department>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(d => d.Name.Contains(q) || d.Code.Contains(q));
        var total = await query.CountAsync(ct);
        var data = await query.OrderBy(d => d.Code)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(d => new DepartmentDto(d.Id, d.Code, d.Name, d.ParentDepartmentId, d.ParentDepartment!.Name, d.IsActive))
            .ToListAsync(ct);
        return Ok(new { data, page, pageSize, total });
    }

    [HttpPost, HasPermission("Departments.Create")]
    public async Task<IActionResult> Create([FromBody] DepartmentInput input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) return BadRequest(new ProblemDetails { Title = "Name is required" });
        var d = new Department { Code = await _numbers.NextAsync("DEPARTMENT", null, ct), Name = input.Name.Trim(), ParentDepartmentId = input.ParentDepartmentId, IsActive = input.IsActive };
        _db.Set<Department>().Add(d);
        await _db.SaveChangesAsync(ct);
        return Ok(new DepartmentDto(d.Id, d.Code, d.Name, d.ParentDepartmentId, null, d.IsActive));
    }

    [HttpPut("{id:long}"), HasPermission("Departments.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] DepartmentInput input, CancellationToken ct)
    {
        var d = await _db.Set<Department>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return NotFound();
        d.Name = input.Name.Trim(); d.ParentDepartmentId = input.ParentDepartmentId; d.IsActive = input.IsActive;
        await _db.SaveChangesAsync(ct);
        return Ok(new DepartmentDto(d.Id, d.Code, d.Name, d.ParentDepartmentId, null, d.IsActive));
    }

    [HttpDelete("{id:long}"), HasPermission("Departments.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var d = await _db.Set<Department>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return NotFound();
        _db.Set<Department>().Remove(d); // interceptor converts to soft delete
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}

// ───────────────────────── Designations ─────────────────────────
[ApiController]
[Route("api/v1/designations")]
public class DesignationsController : ControllerBase
{
    private readonly IAppDbContext _db;
    public DesignationsController(IAppDbContext db) => _db = db;

    public record DesignationDto(long Id, string Name, int Level, bool IsActive);
    public record DesignationInput(string Name, int Level, bool IsActive);

    [HttpGet, HasPermission("Designations.Read")]
    public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = _db.Set<Designation>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(d => d.Name.Contains(q));
        var total = await query.CountAsync(ct);
        var data = await query.OrderBy(d => d.Level).ThenBy(d => d.Name)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(d => new DesignationDto(d.Id, d.Name, d.Level, d.IsActive))
            .ToListAsync(ct);
        return Ok(new { data, page, pageSize, total });
    }

    [HttpPost, HasPermission("Designations.Create")]
    public async Task<IActionResult> Create([FromBody] DesignationInput input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) return BadRequest(new ProblemDetails { Title = "Name is required" });
        var d = new Designation { Name = input.Name.Trim(), Level = input.Level, IsActive = input.IsActive };
        _db.Set<Designation>().Add(d);
        await _db.SaveChangesAsync(ct);
        return Ok(new DesignationDto(d.Id, d.Name, d.Level, d.IsActive));
    }

    [HttpPut("{id:long}"), HasPermission("Designations.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] DesignationInput input, CancellationToken ct)
    {
        var d = await _db.Set<Designation>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return NotFound();
        d.Name = input.Name.Trim(); d.Level = input.Level; d.IsActive = input.IsActive;
        await _db.SaveChangesAsync(ct);
        return Ok(new DesignationDto(d.Id, d.Name, d.Level, d.IsActive));
    }

    [HttpDelete("{id:long}"), HasPermission("Designations.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var d = await _db.Set<Designation>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return NotFound();
        _db.Set<Designation>().Remove(d);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}
