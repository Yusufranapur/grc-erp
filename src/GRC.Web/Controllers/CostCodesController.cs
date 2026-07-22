using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

[ApiController]
[Route("api/v1/cost-codes")]
public class CostCodesController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly IProjectScope _scope;
    private readonly IBudgetGuard _guard;
    public CostCodesController(IAppDbContext db, IProjectScope scope, IBudgetGuard guard) { _db = db; _scope = scope; _guard = guard; }

    public record CostCodeDto(long Id, long? ProjectId, string Code, string Name, long? ParentCostCodeId, bool IsTemplate, bool IsActive);
    public record CostCodeInput(long? ProjectId, string Code, string Name, long? ParentCostCodeId, bool IsActive);

    [HttpGet, HasPermission("Wbs.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] string? q, CancellationToken ct = default)
    {
        var query = _db.Set<CostCode>().AsNoTracking();
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => x.ProjectId == null || __ids.Contains(x.ProjectId.Value)); }
        query = projectId.HasValue ? query.Where(c => c.ProjectId == projectId || c.IsTemplate) : query;
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(c => c.Code.Contains(q) || c.Name.Contains(q));
        var data = await query.OrderBy(c => c.Code)
            .Select(c => new CostCodeDto(c.Id, c.ProjectId, c.Code, c.Name, c.ParentCostCodeId, c.IsTemplate, c.IsActive)).ToListAsync(ct);
        return Ok(new { data, page = 1, pageSize = data.Count, total = data.Count });
    }

    [HttpPost, HasPermission("Wbs.Create")]
    public async Task<IActionResult> Create([FromBody] CostCodeInput input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Code) || string.IsNullOrWhiteSpace(input.Name)) return BadRequest(new ProblemDetails { Title = "Code and name are required" });
        if (input.ProjectId != null && !_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(input.ProjectId.Value)) return NotFound();
        // Project cost codes are attached to the project's General cost center by default (templates carry none)
        // so every code is always inside the budget-control layer; PMs can move codes between centers later.
        var centerId = input.ProjectId is { } pid ? (await _guard.EnsureGeneralAsync(pid, ct)).Id : (long?)null;
        var c = new CostCode { ProjectId = input.ProjectId, CostCenterId = centerId, Code = input.Code.Trim(), Name = input.Name.Trim(), ParentCostCodeId = input.ParentCostCodeId, IsTemplate = input.ProjectId == null, IsActive = input.IsActive };
        _db.Set<CostCode>().Add(c);
        await _db.SaveChangesAsync(ct);
        return Ok(new CostCodeDto(c.Id, c.ProjectId, c.Code, c.Name, c.ParentCostCodeId, c.IsTemplate, c.IsActive));
    }

    [HttpPut("{id:long}"), HasPermission("Wbs.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] CostCodeInput input, CancellationToken ct)
    {
        var c = await _db.Set<CostCode>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        if (c.ProjectId != null && !_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(c.ProjectId.Value)) return NotFound();
        c.Code = input.Code.Trim(); c.Name = input.Name.Trim(); c.ParentCostCodeId = input.ParentCostCodeId; c.IsActive = input.IsActive;
        await _db.SaveChangesAsync(ct);
        return Ok(new CostCodeDto(c.Id, c.ProjectId, c.Code, c.Name, c.ParentCostCodeId, c.IsTemplate, c.IsActive));
    }

    [HttpDelete("{id:long}"), HasPermission("Wbs.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var c = await _db.Set<CostCode>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        if (c.ProjectId != null && !_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(c.ProjectId.Value)) return NotFound();
        if (await _db.Set<BudgetLine>().AnyAsync(l => l.CostCodeId == id, ct)) return BadRequest(new ProblemDetails { Title = "Cost code is used by a budget line" });
        _db.Set<CostCode>().Remove(c);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}
