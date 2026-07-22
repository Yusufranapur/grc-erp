using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

[ApiController]
[Route("api/v1/material-requests")]
public class MaterialRequestsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly ICurrentUser _current;
    private readonly IProjectScope _scope;
    private readonly IApprovalEngine _approvals;
    private readonly IApprovalFinalizer _finalizer;
    public MaterialRequestsController(IAppDbContext db, INumberGenerator numbers, ICurrentUser current, IProjectScope scope, IApprovalEngine approvals, IApprovalFinalizer finalizer)
    { _db = db; _numbers = numbers; _current = current; _scope = scope; _approvals = approvals; _finalizer = finalizer; }

    public record LineDto(long Id, long? MaterialId, string Description, decimal Quantity, string? Unit, long? CostCodeId, long? ItemId);
    public record LineInput(long? MaterialId, string Description, decimal Quantity, string? Unit, long? CostCodeId, long? ItemId = null);
    public record MrDto(long Id, string MrNo, long ProjectId, string? ProjectName, long RequestedById, string? RequestedByName, DateTime? RequiredDate, DocumentStatus Status, List<LineDto> Lines, string? RowVersion);
    public record MrInput(long ProjectId, DateTime? RequiredDate, List<LineInput> Lines, string? RowVersion = null);

    private IQueryable<MaterialRequest> Q() => _db.Set<MaterialRequest>().Include(m => m.Project).Include(m => m.RequestedBy).Include(m => m.Lines);
    private static MrDto Map(MaterialRequest m) => new(m.Id, m.MrNo, m.ProjectId, m.Project?.Name, m.RequestedById, m.RequestedBy?.FullName, m.RequiredDate, m.Status,
        m.Lines.Select(l => new LineDto(l.Id, l.MaterialId, l.Description, l.Quantity, l.Unit, l.CostCodeId, l.ItemId)).ToList(), Concurrency.Token(m));

    private static string? LinesError(List<LineInput>? lines)
    {
        if (lines is null || lines.Count == 0) return "Add at least one line.";
        foreach (var l in lines)
        {
            if (string.IsNullOrWhiteSpace(l.Description)) return "Every line needs a description.";
            if (l.Quantity <= 0) return "Every line quantity must be greater than zero.";
        }
        return null;
    }

    private void ApplyLines(MaterialRequest m, List<LineInput> lines)
    {
        if (m.Lines.Count > 0) { _db.Set<MaterialRequestLine>().RemoveRange(m.Lines); m.Lines.Clear(); }
        foreach (var l in lines ?? new())
            m.Lines.Add(new MaterialRequestLine { MaterialId = l.MaterialId, ItemId = l.ItemId, Description = l.Description?.Trim() ?? "", Quantity = l.Quantity, Unit = l.Unit?.Trim(), CostCodeId = l.CostCodeId });
    }

    [HttpGet, HasPermission("Procurement.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] string? status, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(m => m.ProjectId == projectId);
        if (Enum.TryParse<DocumentStatus>(status, true, out var st)) query = query.Where(m => m.Status == st);
        if (createdById.HasValue) query = query.Where(m => m.CreatedById == createdById);
        if (from.HasValue) query = query.Where(m => m.CreatedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(m => m.CreatedAtUtc < to.Value.AddDays(1));
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(m => m.MrNo.Contains(q));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => __ids.Contains(x.ProjectId)); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(m => m.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpPost, HasPermission("Procurement.Create")]
    public async Task<IActionResult> Create([FromBody] MrInput input, CancellationToken ct)
    {
        if (!await _db.Set<Project>().AnyAsync(p => p.Id == input.ProjectId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid project" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(input.ProjectId)) return NotFound();
        if (LinesError(input.Lines) is { } le) return BadRequest(new ProblemDetails { Title = le });
        var m = new MaterialRequest { MrNo = await _numbers.NextAsync("MATERIALREQUEST", null, ct), ProjectId = input.ProjectId, RequestedById = _current.UserId ?? 0, RequiredDate = input.RequiredDate, Status = DocumentStatus.Draft };
        ApplyLines(m, input.Lines);
        _db.Set<MaterialRequest>().Add(m); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == m.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Procurement.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] MrInput input, CancellationToken ct)
    {
        var m = await _db.Set<MaterialRequest>().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (m is null) return NotFound();
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); if (!__ids.Contains(m.ProjectId) || !__ids.Contains(input.ProjectId)) return NotFound(); }
        if (m.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = "Only a draft or returned request can be edited — a submitted one is locked while it awaits approval" });
        if (LinesError(input.Lines) is { } le) return BadRequest(new ProblemDetails { Title = le });
        m.ProjectId = input.ProjectId; m.RequiredDate = input.RequiredDate;
        ApplyLines(m, input.Lines);
        Concurrency.Stamp(_db, m, input.RowVersion);   // stale edit → 409 via DbExceptionMiddleware
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Procurement.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var m = await _db.Set<MaterialRequest>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (m is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(m.ProjectId)) return NotFound();
        _db.Set<MaterialRequest>().Remove(m); await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("{id:long}/submit"), HasPermission("Procurement.Edit")]
    public async Task<IActionResult> Submit(long id, CancellationToken ct)
    {
        var m = await _db.Set<MaterialRequest>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (m is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(m.ProjectId)) return NotFound();
        if (m.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = $"Cannot submit a {m.Status} request" });
        m.Status = DocumentStatus.Submitted;
        await _db.SaveChangesAsync(ct);
        await _approvals.RouteAsync(DocTypes.MaterialRequest, m.Id, m.ProjectId, 0, _current.UserId ?? m.CreatedById ?? 0, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/approve"), HasPermission("Procurement.Approve")]
    public async Task<IActionResult> Approve(long id, CancellationToken ct)
    {
        var m = await _db.Set<MaterialRequest>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (m is null) return NotFound();
        if (m.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted request can be approved" });
        var req = await _approvals.FindOpenAsync(DocTypes.MaterialRequest, id, ct);
        if (req is not null)
        {
            var r = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Approve, null, null, ct);
            if (!r.Success) return StatusCode(r.Status, new ProblemDetails { Title = r.Error, Status = r.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        // Legacy single-step (no matrix rule matched) — still segregation-of-duties protected.
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(m.ProjectId)) return NotFound();
        if (Sod.BlocksSelfApproval(_current, m.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot approve a request you created (segregation of duties)", Status = 403 });
        m.Status = DocumentStatus.Approved; await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/reject"), HasPermission("Procurement.Approve")]
    public async Task<IActionResult> Reject(long id, CancellationToken ct)
    {
        var m = await _db.Set<MaterialRequest>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (m is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(m.ProjectId)) return NotFound();
        if (m.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted request can be rejected" });
        var req = await _approvals.FindOpenAsync(DocTypes.MaterialRequest, id, ct);
        if (req is not null)
        {
            var r = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Reject, null, null, ct);
            if (!r.Success) return StatusCode(r.Status, new ProblemDetails { Title = r.Error, Status = r.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        m.Status = DocumentStatus.Rejected; await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }
}
