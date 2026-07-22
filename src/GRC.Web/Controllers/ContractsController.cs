using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€ Contracts & Milestones â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€
// Formal client contract for a project, with billing milestones. Workflow: Draft -> Submitted -> Approved (signed).
[ApiController]
[Route("api/v1/contracts")]
public class ContractsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly IProjectScope _scope;
    private readonly ICurrentUser _current;
    public ContractsController(IAppDbContext db, INumberGenerator numbers, IProjectScope scope, ICurrentUser current) { _db = db; _numbers = numbers; _scope = scope; _current = current; }

    public record MsDto(long Id, string Name, decimal Amount, DateTime? DueDate, bool IsBilled);
    public record MsInput(string Name, decimal Amount, DateTime? DueDate);
    public record ContractDto(long Id, string ContractNo, long ProjectId, string? ProjectName, long ClientId, string? ClientName,
        decimal ContractValue, DateTime? SignedDate, DateTime? StartDate, DateTime? EndDate, string? Terms, DocumentStatus Status, List<MsDto> Milestones, string? RowVersion);
    public record ContractInput(long ProjectId, long ClientId, decimal ContractValue, DateTime? SignedDate, DateTime? StartDate, DateTime? EndDate, string? Terms, List<MsInput>? Milestones, string? RowVersion = null);

    private IQueryable<Contract> Q() => _db.Set<Contract>().Include(c => c.Project).Include(c => c.Client).Include(c => c.Milestones);
    private static ContractDto Map(Contract c) => new(c.Id, c.ContractNo, c.ProjectId, c.Project?.Name, c.ClientId, c.Client?.Name,
        c.ContractValue, c.SignedDate, c.StartDate, c.EndDate, c.Terms, c.Status,
        c.Milestones.Select(m => new MsDto(m.Id, m.Name, m.Amount, m.DueDate, m.IsBilled)).ToList(), Concurrency.Token(c));

    private void ApplyMilestones(Contract c, List<MsInput>? lines)
    {
        if (c.Milestones.Count > 0) { _db.Set<ContractMilestone>().RemoveRange(c.Milestones); c.Milestones.Clear(); }
        foreach (var m in lines ?? new())
            c.Milestones.Add(new ContractMilestone { Name = m.Name?.Trim() ?? "", Amount = m.Amount, DueDate = m.DueDate });
    }

    [HttpGet, HasPermission("Contracts.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] string? status, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(c => c.ProjectId == projectId);
        if (Enum.TryParse<DocumentStatus>(status, true, out var st)) query = query.Where(c => c.Status == st);
        if (createdById.HasValue) query = query.Where(c => c.CreatedById == createdById);
        if (from.HasValue) query = query.Where(c => c.CreatedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(c => c.CreatedAtUtc < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => __ids.Contains(x.ProjectId)); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(c => c.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpGet("{id:long}"), HasPermission("Contracts.Read")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var c = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(c.ProjectId)) return NotFound();
        return Ok(Map(c));
    }

    [HttpPost, HasPermission("Contracts.Create")]
    public async Task<IActionResult> Create([FromBody] ContractInput i, CancellationToken ct)
    {
        var project = await _db.Set<Project>().FirstOrDefaultAsync(p => p.Id == i.ProjectId, ct);
        if (project is null) return BadRequest(new ProblemDetails { Title = "Select a valid project" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(i.ProjectId)) return NotFound();
        var c = new Contract { ContractNo = await _numbers.NextAsync("CONTRACT", null, ct), ProjectId = project.Id, ClientId = project.ClientId, ContractValue = i.ContractValue, SignedDate = i.SignedDate, StartDate = i.StartDate, EndDate = i.EndDate, Terms = i.Terms?.Trim(), Status = DocumentStatus.Draft };
        ApplyMilestones(c, i.Milestones);
        _db.Set<Contract>().Add(c); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == c.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Contracts.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] ContractInput i, CancellationToken ct)
    {
        var c = await _db.Set<Contract>().Include(x => x.Milestones).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(c.ProjectId)) return NotFound();
        if (c.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "An approved (signed) contract cannot be edited" });
        c.ContractValue = i.ContractValue; c.SignedDate = i.SignedDate; c.StartDate = i.StartDate; c.EndDate = i.EndDate; c.Terms = i.Terms?.Trim();
        ApplyMilestones(c, i.Milestones);
        Concurrency.Stamp(_db, c, i.RowVersion);   // stale edit → 409 via DbExceptionMiddleware
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Contracts.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var c = await _db.Set<Contract>().Include(x => x.Milestones).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(c.ProjectId)) return NotFound();
        if (c.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "An approved contract cannot be deleted" });
        _db.Set<ContractMilestone>().RemoveRange(c.Milestones);
        _db.Set<Contract>().Remove(c); await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("{id:long}/submit"), HasPermission("Contracts.Edit")]
    public Task<IActionResult> Submit(long id, CancellationToken ct) => Move(id, DocumentStatus.Submitted, new[] { DocumentStatus.Draft, DocumentStatus.Returned }, ct);
    [HttpPost("{id:long}/approve"), HasPermission("Contracts.Approve")]
    public Task<IActionResult> Approve(long id, CancellationToken ct) => Move(id, DocumentStatus.Approved, new[] { DocumentStatus.Submitted, DocumentStatus.UnderReview }, ct);
    [HttpPost("{id:long}/reject"), HasPermission("Contracts.Approve")]
    public Task<IActionResult> Reject(long id, CancellationToken ct) => Move(id, DocumentStatus.Rejected, new[] { DocumentStatus.Submitted, DocumentStatus.UnderReview }, ct);

    private async Task<IActionResult> Move(long id, DocumentStatus to, DocumentStatus[] from, CancellationToken ct)
    {
        var c = await _db.Set<Contract>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(c.ProjectId)) return NotFound();
        if (!from.Contains(c.Status)) return BadRequest(new ProblemDetails { Title = $"Cannot move a {c.Status} contract to {to}" });
        // SoD (Phase 4): you cannot approve (sign off) a contract you created.
        if (to == DocumentStatus.Approved && Sod.BlocksSelfApproval(_current, c.CreatedById))
            return StatusCode(403, new ProblemDetails { Status = 403, Title = "You cannot approve a contract you created (segregation of duties)" });
        c.Status = to; await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    /// <summary>Mark a contract milestone as billed (toggles the flag for billing tracking).</summary>
    [HttpPost("{id:long}/milestones/{milestoneId:long}/bill"), HasPermission("Contracts.Edit")]
    public async Task<IActionResult> BillMilestone(long id, long milestoneId, CancellationToken ct)
    {
        var c = await _db.Set<Contract>().Include(x => x.Milestones).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(c.ProjectId)) return NotFound();
        var ms = c.Milestones.FirstOrDefault(m => m.Id == milestoneId);
        if (ms is null) return NotFound();
        ms.IsBilled = !ms.IsBilled;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }
}

