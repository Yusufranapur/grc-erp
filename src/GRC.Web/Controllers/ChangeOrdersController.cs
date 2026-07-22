using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

[ApiController]
[Route("api/v1/change-orders")]
public class ChangeOrdersController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly ICurrentUser _current;
    private readonly IApprovalEngine _approvals;
    private readonly IApprovalFinalizer _finalizer;
    private readonly IProjectScope _scope;
    public ChangeOrdersController(IAppDbContext db, INumberGenerator numbers, ICurrentUser current, IApprovalEngine approvals, IApprovalFinalizer finalizer, IProjectScope scope)
    { _db = db; _numbers = numbers; _current = current; _approvals = approvals; _finalizer = finalizer; _scope = scope; }

    public record LineDto(long Id, long CostCodeId, string? CostCodeName, CostType CostType, string? Description, decimal Amount, long? ItemId);
    public record LineInput(long CostCodeId, CostType CostType, string? Description, decimal Amount, long? ItemId = null);
    public record CoDto(long Id, string ChangeOrderNo, long ProjectId, string? ProjectName, string Title, ChangeOrderType Type,
        decimal ContractValueDelta, decimal BudgetDelta, int? TimeImpactDays, string? ClientReference, bool IsClaim,
        string? Reason, DocumentStatus Status, DateTime? ApprovedDate, List<LineDto> Lines, string? RowVersion);
    public record CoInput(long ProjectId, string Title, ChangeOrderType Type, decimal ContractValueDelta, int? TimeImpactDays,
        string? ClientReference, bool IsClaim, string? Reason, List<LineInput> Lines, string? RowVersion = null);

    private IQueryable<ChangeOrder> Q() => _db.Set<ChangeOrder>().Include(c => c.Project).Include(c => c.Lines).ThenInclude(l => l.CostCode);
    private static CoDto Map(ChangeOrder c) => new(c.Id, c.ChangeOrderNo, c.ProjectId, c.Project?.Name, c.Title, c.Type,
        c.ContractValueDelta, c.BudgetDelta, c.TimeImpactDays, c.ClientReference, c.IsClaim, c.Reason, c.Status, c.ApprovedDate,
        c.Lines.Select(l => new LineDto(l.Id, l.CostCodeId, l.CostCode == null ? null : l.CostCode.Code + " · " + l.CostCode.Name, l.CostType, l.Description, l.Amount, l.ItemId)).ToList(), Concurrency.Token(c));

    private void ApplyLines(ChangeOrder c, List<LineInput> lines)
    {
        if (c.Lines.Count > 0) { _db.Set<ChangeOrderLine>().RemoveRange(c.Lines); c.Lines.Clear(); }
        foreach (var l in lines ?? new())
            c.Lines.Add(new ChangeOrderLine { CostCodeId = l.CostCodeId, CostType = l.CostType, ItemId = l.ItemId, Description = l.Description, Amount = l.Amount });
        c.BudgetDelta = c.Lines.Sum(l => l.Amount);
    }

    [HttpGet, HasPermission("ChangeOrders.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] string? status, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(c => c.ProjectId == projectId);
        if (Enum.TryParse<DocumentStatus>(status, true, out var st)) query = query.Where(c => c.Status == st);
        if (createdById.HasValue) query = query.Where(c => c.CreatedById == createdById);
        if (from.HasValue) query = query.Where(c => c.CreatedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(c => c.CreatedAtUtc < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => __ids.Contains(x.ProjectId)); }
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(c => c.ChangeOrderNo.Contains(q) || c.Title.Contains(q));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(c => c.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpPost, HasPermission("ChangeOrders.Create")]
    public async Task<IActionResult> Create([FromBody] CoInput input, CancellationToken ct)
    {
        if (!await _db.Set<Project>().AnyAsync(p => p.Id == input.ProjectId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid project" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(input.ProjectId)) return NotFound();
        var c = new ChangeOrder
        {
            ChangeOrderNo = await _numbers.NextAsync("CHANGEORDER", null, ct), ProjectId = input.ProjectId, Title = input.Title?.Trim() ?? "",
            Type = input.Type, ContractValueDelta = input.ContractValueDelta, TimeImpactDays = input.TimeImpactDays,
            ClientReference = input.ClientReference, IsClaim = input.IsClaim, Reason = input.Reason, Status = DocumentStatus.Draft,
        };
        ApplyLines(c, input.Lines);
        _db.Set<ChangeOrder>().Add(c);
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == c.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("ChangeOrders.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] CoInput input, CancellationToken ct)
    {
        var c = await _db.Set<ChangeOrder>().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(c.ProjectId)) return NotFound();
        if (c.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = "Only a draft or returned change order can be edited — a submitted one is locked while it awaits approval (maker-checker)" });
        c.Title = input.Title?.Trim() ?? ""; c.Type = input.Type; c.ContractValueDelta = input.ContractValueDelta;
        c.TimeImpactDays = input.TimeImpactDays; c.ClientReference = input.ClientReference; c.IsClaim = input.IsClaim; c.Reason = input.Reason;
        ApplyLines(c, input.Lines);
        Concurrency.Stamp(_db, c, input.RowVersion);   // stale edit → 409 via DbExceptionMiddleware
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("ChangeOrders.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var c = await _db.Set<ChangeOrder>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(c.ProjectId)) return NotFound();
        if (c.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "An approved change order cannot be deleted" });
        _db.Set<ChangeOrder>().Remove(c);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("{id:long}/submit"), HasPermission("ChangeOrders.Edit")]
    public async Task<IActionResult> Submit(long id, CancellationToken ct)
    {
        var c = await _db.Set<ChangeOrder>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(c.ProjectId)) return NotFound();
        if (c.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = $"Cannot submit a {c.Status} change order" });
        c.Status = DocumentStatus.Submitted;
        await _db.SaveChangesAsync(ct);
        // Band on the LARGER of the client-contract delta and the internal-budget delta: an Internal CO can carry a
        // large BudgetDelta with a zero ContractValueDelta, and budget is what unlocks downstream spend — so it must
        // route by the amount it actually moves, not the contract figure alone.
        var coAmount = Math.Max(Math.Abs(c.ContractValueDelta), Math.Abs(c.BudgetDelta));
        await _approvals.RouteAsync(DocTypes.ChangeOrder, c.Id, c.ProjectId, coAmount, _current.UserId ?? c.CreatedById ?? 0, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/reject"), HasPermission("ChangeOrders.Approve")]
    public async Task<IActionResult> Reject(long id, CancellationToken ct)
    {
        var c = await _db.Set<ChangeOrder>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(c.ProjectId)) return NotFound();
        if (c.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted change order can be rejected" });
        var req = await _approvals.FindOpenAsync(DocTypes.ChangeOrder, id, ct);
        if (req is not null)
        {
            var rr = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Reject, null, null, ct);
            if (!rr.Success) return StatusCode(rr.Status, new ProblemDetails { Title = rr.Error, Status = rr.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        c.Status = DocumentStatus.Rejected;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    /// <summary>Approve → apply deltas to the revised contract value and the active budget lines (via the finalizer).</summary>
    [HttpPost("{id:long}/approve"), HasPermission("ChangeOrders.Approve")]
    public async Task<IActionResult> Approve(long id, CancellationToken ct)
    {
        var c = await _db.Set<ChangeOrder>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(c.ProjectId)) return NotFound(); // scope FIRST (applies to both routed + legacy paths)
        if (c.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted change order can be approved" });
        var req = await _approvals.FindOpenAsync(DocTypes.ChangeOrder, id, ct);
        if (req is not null)
        {
            var r = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Approve, null, null, ct);
            if (!r.Success) return StatusCode(r.Status, new ProblemDetails { Title = r.Error, Status = r.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        if (Sod.BlocksSelfApproval(_current, c.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot approve a change order you created", Status = 403 });
        await _finalizer.FinalizeAsync(DocTypes.ChangeOrder, id, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }
}
