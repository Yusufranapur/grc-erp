using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

[ApiController]
[Route("api/v1/budgets")]
public class BudgetsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly IProjectScope _scope;
    private readonly ICurrentUser _current;
    private readonly IBudgetGuard _guard;
    public BudgetsController(IAppDbContext db, INumberGenerator numbers, IProjectScope scope, ICurrentUser current, IBudgetGuard guard) { _db = db; _numbers = numbers; _scope = scope; _current = current; _guard = guard; }

    public record LineDto(long Id, long CostCodeId, string? CostCodeName, CostType CostType, string? Description, decimal BudgetedAmount, decimal RevisedAmount);
    public record LineInput(long CostCodeId, CostType CostType, string? Description, decimal BudgetedAmount);
    public record BudgetDto(long Id, string BudgetNo, long ProjectId, int Revision, bool IsActive, DocumentStatus Status,
        decimal TotalBudget, DateTime? BaselineLockedAtUtc, List<LineDto> Lines);

    private static BudgetDto Map(Budget b) => new(b.Id, b.BudgetNo, b.ProjectId, b.Revision, b.IsActive, b.Status, b.TotalBudget, b.BaselineLockedAtUtc,
        b.Lines.Select(l => new LineDto(l.Id, l.CostCodeId, l.CostCode == null ? null : l.CostCode.Code + " · " + l.CostCode.Name, l.CostType, l.Description, l.BudgetedAmount, l.RevisedAmount)).ToList());

    private IQueryable<Budget> Q() => _db.Set<Budget>().Include(b => b.Lines).ThenInclude(l => l.CostCode);

    [HttpGet, HasPermission("Budgets.Read")]
    public async Task<IActionResult> Get([FromQuery] long projectId, CancellationToken ct)
    {
        var query = Q().AsNoTracking().Where(x => x.ProjectId == projectId && x.IsActive);
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => __ids.Contains(x.ProjectId)); }
        var b = await query.OrderByDescending(x => x.Revision).FirstOrDefaultAsync(ct);
        return b is null ? Ok(new { budget = (BudgetDto?)null }) : Ok(new { budget = Map(b) });
    }

    /// <summary>Generate the baseline budget from the project's source QUOTATION line costs — one click, enter-once.
    /// (Cost lives on the quotation now, not the BOQ; the BOQ is scope/quantities only.)</summary>
    [HttpPost("generate-from-quotation"), HasPermission("Budgets.Create")]
    public async Task<IActionResult> GenerateFromQuotation([FromBody] GenInput input, CancellationToken ct)
    {
        var project = await _db.Set<Project>().FirstOrDefaultAsync(p => p.Id == input.ProjectId, ct);
        if (project is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(project.Id)) return NotFound();
        if (await _db.Set<Budget>().AnyAsync(b => b.ProjectId == project.Id && b.IsActive, ct))
            return BadRequest(new ProblemDetails { Title = "An active budget already exists for this project - use Re-sync from Quotation to refresh its amounts" });

        var (q, error) = await ResolveSourceQuotationAsync(project.Id, ct);
        if (error is not null) return BadRequest(new ProblemDetails { Title = error });

        var budget = new Budget { BudgetNo = await _numbers.NextAsync("BUDGET", null, ct), ProjectId = project.Id, Revision = 1, IsActive = true, Status = DocumentStatus.Draft };

        var seq = 1;
        foreach (var l in q!.Lines.Where(l => l.UnitCost > 0))
        {
            var amount = l.UnitCost * l.Quantity;
            var costCodeId = await EnsureCostCodeAsync(l, seq, project.Id, ct);
            budget.Lines.Add(new BudgetLine { CostCodeId = costCodeId, CostType = CostType.Other, Description = l.Description, BudgetedAmount = amount, RevisedAmount = amount });
            seq++;
        }
        budget.TotalBudget = budget.Lines.Sum(l => l.BudgetedAmount);
        _db.Set<Budget>().Add(budget);
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == budget.Id, ct)));
    }

    /// <summary>Re-pull the current QUOTATION line costs into an existing draft budget — use after the quotation's
    /// unit costs were changed. Updates each matching cost line and appends any new ones.</summary>
    [HttpPost("{id:long}/resync-from-quotation"), HasPermission("Budgets.Edit")]
    public async Task<IActionResult> ResyncFromQuotation(long id, CancellationToken ct)
    {
        var b = await _db.Set<Budget>().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (b is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(b.ProjectId)) return NotFound();
        if (b.BaselineLockedAtUtc != null) return BadRequest(new ProblemDetails { Title = "Budget baseline is locked - use a change order" });

        var (q, error) = await ResolveSourceQuotationAsync(b.ProjectId, ct);
        if (error is not null) return BadRequest(new ProblemDetails { Title = error });

        var seq = 1;
        foreach (var l in q!.Lines.Where(l => l.UnitCost > 0))
        {
            var amount = l.UnitCost * l.Quantity;
            var costCodeId = await EnsureCostCodeAsync(l, seq, b.ProjectId, ct);
            var line = b.Lines.FirstOrDefault(x => x.CostCodeId == costCodeId);
            if (line is null)
                b.Lines.Add(new BudgetLine { CostCodeId = costCodeId, CostType = CostType.Other, Description = l.Description, BudgetedAmount = amount, RevisedAmount = amount });
            else { line.BudgetedAmount = amount; line.RevisedAmount = amount; if (string.IsNullOrWhiteSpace(line.Description)) line.Description = l.Description; }
            seq++;
        }
        b.TotalBudget = b.Lines.Sum(l => l.BudgetedAmount);
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    // Resolves the project's source quotation and validates it carries at least one line cost.
    private async Task<(Quotation? q, string? error)> ResolveSourceQuotationAsync(long projectId, CancellationToken ct)
    {
        var project = await _db.Set<Project>().FirstOrDefaultAsync(p => p.Id == projectId, ct);
        if (project?.SourceQuotationId is null) return (null, "Project has no source quotation");
        var q = await _db.Set<Quotation>().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == project.SourceQuotationId, ct);
        if (q is null || q.Lines.Count == 0) return (null, "Source quotation has no lines to budget");
        if (q.Lines.Sum(l => l.UnitCost * l.Quantity) <= 0) return (null, "Source quotation has no costs - enter a Unit cost on the quotation lines first");
        return (q, null);
    }

    // Returns (creating if needed) the project cost code for a quotation line, matched by sequence code (01, 02…)
    // or description so a re-sync updates the same code instead of duplicating it (mirrors the on-win auto-budget).
    // New/orphan codes are attached to the project's General cost center so the budget-control gate covers them.
    private async Task<long> EnsureCostCodeAsync(QuotationLine l, int seq, long projectId, CancellationToken ct)
    {
        var code = seq.ToString("00");
        var name = string.IsNullOrWhiteSpace(l.Description) ? $"Item {seq}" : l.Description;
        var general = await _guard.EnsureGeneralAsync(projectId, ct);
        var match = await _db.Set<CostCode>().FirstOrDefaultAsync(
            c => c.ProjectId == projectId && !c.IsTemplate && (c.Code == code || c.Name == name), ct);
        if (match is not null)
        {
            if (match.CostCenterId is null) { match.CostCenterId = general.Id; await _db.SaveChangesAsync(ct); }
            return match.Id;
        }
        var cc = new CostCode { ProjectId = projectId, CostCenterId = general.Id, Code = code, Name = name, IsTemplate = false, IsActive = true };
        _db.Set<CostCode>().Add(cc);
        await _db.SaveChangesAsync(ct); // need the generated id
        return cc.Id;
    }

    [HttpPut("{id:long}/lines"), HasPermission("Budgets.Edit")]
    public async Task<IActionResult> UpdateLines(long id, [FromBody] List<LineInput> lines, CancellationToken ct)
    {
        var b = await _db.Set<Budget>().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (b is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(b.ProjectId)) return NotFound();
        if (b.BaselineLockedAtUtc != null) return BadRequest(new ProblemDetails { Title = "Budget baseline is locked — use a change order" });
        // Preserve any change-order deltas already applied (RevisedAmount − BudgetedAmount) when re-baselining an
        // unlocked budget, so editing the baseline can't silently wipe approved COs off the affected cost codes.
        var priorDelta = b.Lines.ToDictionary(x => (x.CostCodeId, x.CostType), x => x.RevisedAmount - x.BudgetedAmount);
        if (b.Lines.Count > 0) { _db.Set<BudgetLine>().RemoveRange(b.Lines); b.Lines.Clear(); }
        foreach (var l in lines ?? new())
        {
            var delta = priorDelta.TryGetValue((l.CostCodeId, l.CostType), out var d) ? d : 0;
            b.Lines.Add(new BudgetLine { CostCodeId = l.CostCodeId, CostType = l.CostType, Description = l.Description, BudgetedAmount = l.BudgetedAmount, RevisedAmount = l.BudgetedAmount + delta });
        }
        b.TotalBudget = b.Lines.Sum(l => l.RevisedAmount);
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/lock"), HasPermission("Budgets.Approve")]
    public async Task<IActionResult> Lock(long id, CancellationToken ct)
    {
        var b = await _db.Set<Budget>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (b is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(b.ProjectId)) return NotFound();
        // Segregation of duties: the person who built the budget cannot also lock (approve) the baseline that
        // gates all downstream PO/expense spend. A super-admin may override.
        if (Sod.BlocksSelfApproval(_current, b.CreatedById))
            return StatusCode(403, new ProblemDetails { Status = 403, Title = "You cannot lock a budget you created — a second approver must lock the baseline (segregation of duties)." });
        b.BaselineLockedAtUtc = DateTime.UtcNow; b.Status = DocumentStatus.Approved;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    public record GenInput(long ProjectId);
}
