using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

/// <summary>
/// Cost Centers — the project's budget-control layer (Phase 1 of the workflow-architecture rework).
/// Allocation is DERIVED from the budget lines of the cost codes attached to each center, so the numbers
/// always reconcile with the budget; the BudgetGuard blocks any transaction beyond a center's Available.
/// Gated under Budgets.* — cost centers ARE budget control (no new permission module → no re-login churn).
/// </summary>
[ApiController]
[Route("api/v1/cost-centers")]
public class CostCentersController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly IProjectScope _scope;
    private readonly IBudgetGuard _guard;
    public CostCentersController(IAppDbContext db, IProjectScope scope, IBudgetGuard guard) { _db = db; _scope = scope; _guard = guard; }

    public record CenterInput(long ProjectId, string Name, long? ParentCostCenterId);
    public record CenterUpdate(string Name, string Status);
    public record AssignInput(List<long> CostCodeIds);

    private async Task<bool> CanSeeAsync(long projectId, CancellationToken ct)
        => _scope.IsAdmin || (await _scope.VisibleProjectIdsAsync(ct)).Contains(projectId);

    /// <summary>Live figures per center for the Project Hub: Allocated / Committed / Consumed / Available.</summary>
    [HttpGet, HasPermission("Budgets.Read")]
    public async Task<IActionResult> List([FromQuery] long projectId, CancellationToken ct)
    {
        if (!await CanSeeAsync(projectId, ct)) return NotFound();
        // Ensure the control layer exists even for projects created before Phase 1 (idempotent).
        await _guard.EnsureGeneralAsync(projectId, ct);
        var data = await _guard.FiguresAsync(projectId, ct);
        // Unassigned project cost codes roll into General implicitly; expose them for the assign UI.
        var codes = await _db.Set<CostCode>().AsNoTracking().Where(c => c.ProjectId == projectId)
            .OrderBy(c => c.Code)
            .Select(c => new { c.Id, c.Code, c.Name, c.CostCenterId }).ToListAsync(ct);
        return Ok(new { data, codes });
    }

    /// <summary>Create a (sub-)cost-center — the PM subdivides "General" by creating centers and moving codes.</summary>
    [HttpPost, HasPermission("Budgets.Edit")]
    public async Task<IActionResult> Create([FromBody] CenterInput input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) return BadRequest(new ProblemDetails { Title = "Name is required" });
        if (!await CanSeeAsync(input.ProjectId, ct)) return NotFound();
        if (input.ParentCostCenterId is { } pid && !await _db.Set<CostCenter>().AnyAsync(c => c.Id == pid && c.ProjectId == input.ProjectId, ct))
            return BadRequest(new ProblemDetails { Title = "Parent cost center must belong to the same project" });
        var count = await _db.Set<CostCenter>().CountAsync(c => c.ProjectId == input.ProjectId, ct);
        var cc = new CostCenter { ProjectId = input.ProjectId, Code = $"CC-{count + 1:00}", Name = input.Name.Trim(), ParentCostCenterId = input.ParentCostCenterId, Status = CostCenterStatus.Active };
        _db.Set<CostCenter>().Add(cc);
        await _db.SaveChangesAsync(ct);
        return Ok(new { cc.Id, cc.Code, cc.Name });
    }

    /// <summary>Rename or change status (Active/Frozen/Closed). Freezing a center blocks new spend on it.</summary>
    [HttpPut("{id:long}"), HasPermission("Budgets.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] CenterUpdate input, CancellationToken ct)
    {
        var cc = await _db.Set<CostCenter>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (cc is null || !await CanSeeAsync(cc.ProjectId, ct)) return NotFound();
        if (!Enum.TryParse<CostCenterStatus>(input.Status, out var status)) return BadRequest(new ProblemDetails { Title = "Status must be Active, Frozen or Closed" });
        if (!string.IsNullOrWhiteSpace(input.Name)) cc.Name = input.Name.Trim();
        cc.Status = status;
        await _db.SaveChangesAsync(ct);
        return Ok(new { cc.Id, cc.Code, cc.Name, Status = cc.Status.ToString() });
    }

    /// <summary>Move cost codes into this center (re-allocates their budget lines + history to it).</summary>
    [HttpPost("{id:long}/assign-codes"), HasPermission("Budgets.Edit")]
    public async Task<IActionResult> AssignCodes(long id, [FromBody] AssignInput input, CancellationToken ct)
    {
        var cc = await _db.Set<CostCenter>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (cc is null || !await CanSeeAsync(cc.ProjectId, ct)) return NotFound();
        var codes = await _db.Set<CostCode>().Where(c => input.CostCodeIds.Contains(c.Id)).ToListAsync(ct);
        if (codes.Any(c => c.ProjectId != cc.ProjectId))
            return BadRequest(new ProblemDetails { Title = "All cost codes must belong to the same project as the cost center" });
        foreach (var c in codes) c.CostCenterId = cc.Id;
        await _db.SaveChangesAsync(ct);
        return Ok(new { moved = codes.Count });
    }

    /// <summary>Delete an EMPTY, manually-created center (its codes must be moved first; General can't be deleted).</summary>
    [HttpDelete("{id:long}"), HasPermission("Budgets.Edit")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var cc = await _db.Set<CostCenter>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (cc is null || !await CanSeeAsync(cc.ProjectId, ct)) return NotFound();
        if (cc.IsAutoCreated) return BadRequest(new ProblemDetails { Title = "The General cost center cannot be deleted" });
        if (await _db.Set<CostCode>().AnyAsync(c => c.CostCenterId == id, ct)) return BadRequest(new ProblemDetails { Title = "Move its cost codes to another center first" });
        if (await _db.Set<CostCenter>().AnyAsync(c => c.ParentCostCenterId == id, ct)) return BadRequest(new ProblemDetails { Title = "Remove its sub-centers first" });
        _db.Set<CostCenter>().Remove(cc);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}
