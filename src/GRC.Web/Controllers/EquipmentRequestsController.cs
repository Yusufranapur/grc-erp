using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// Equipment requests follow the SiteEng → PM → Equipment Mgr workflow (Draft → Submitted → Approved/Rejected).
[ApiController]
[Route("api/v1/equipment-requests")]
public class EquipmentRequestsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly ICurrentUser _current;
    private readonly IProjectScope _scope;
    public EquipmentRequestsController(IAppDbContext db, INumberGenerator numbers, ICurrentUser current, IProjectScope scope) { _db = db; _numbers = numbers; _current = current; _scope = scope; }

    public record ReqDto(long Id, string ReqNo, long ProjectId, string? ProjectName, long RequestedById, string? RequestedByName,
        long? EquipmentId, string? EquipmentName, long? CategoryId, string? CategoryName, DateTime FromDate, DateTime ToDate, DocumentStatus Status);
    public record ReqInput(long ProjectId, long? EquipmentId, long? CategoryId, DateTime FromDate, DateTime ToDate);

    private IQueryable<EquipmentRequest> Q() => _db.Set<EquipmentRequest>().Include(r => r.Project).Include(r => r.RequestedBy).Include(r => r.Equipment).Include(r => r.Category);
    private static ReqDto Map(EquipmentRequest r) => new(r.Id, r.ReqNo, r.ProjectId, r.Project?.Name, r.RequestedById, r.RequestedBy?.FullName,
        r.EquipmentId, r.Equipment?.Name, r.CategoryId, r.Category?.Name, r.FromDate, r.ToDate, r.Status);

    [HttpGet, HasPermission("Equipment.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] long? equipmentId, [FromQuery] string? q,
        [FromQuery] string? status, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(r => r.ProjectId == projectId);
        if (equipmentId.HasValue) query = query.Where(r => r.EquipmentId == equipmentId);
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(r => r.ReqNo.Contains(q));
        if (Enum.TryParse<DocumentStatus>(status, true, out var st)) query = query.Where(r => r.Status == st);
        if (createdById.HasValue) query = query.Where(r => r.CreatedById == createdById);
        if (from.HasValue) query = query.Where(r => r.CreatedAtUtc >= from.Value);
        if (to.HasValue)   query = query.Where(r => r.CreatedAtUtc < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => __ids.Contains(x.ProjectId)); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(r => r.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpGet("{id:long}"), HasPermission("Equipment.Read")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var r = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(r.ProjectId)) return NotFound();
        return Ok(Map(r));
    }

    [HttpPost, HasPermission("Equipment.Create")]
    public async Task<IActionResult> Create([FromBody] ReqInput input, CancellationToken ct)
    {
        if (!await _db.Set<Project>().AnyAsync(p => p.Id == input.ProjectId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid project" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(input.ProjectId)) return NotFound();
        var r = new EquipmentRequest
        {
            ReqNo = await _numbers.NextAsync("EQUIPMENTREQUEST", null, ct),
            ProjectId = input.ProjectId,
            RequestedById = _current.UserId ?? 0,
            EquipmentId = input.EquipmentId,
            CategoryId = input.CategoryId,
            FromDate = input.FromDate,
            ToDate = input.ToDate,
            Status = DocumentStatus.Draft,
        };
        _db.Set<EquipmentRequest>().Add(r); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == r.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Equipment.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] ReqInput input, CancellationToken ct)
    {
        var r = await _db.Set<EquipmentRequest>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(r.ProjectId)) return NotFound();
        if (r.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "An approved equipment request cannot be edited" });
        if (!_scope.IsAdmin && r.ProjectId != input.ProjectId && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(input.ProjectId)) return NotFound();
        r.ProjectId = input.ProjectId; r.EquipmentId = input.EquipmentId; r.CategoryId = input.CategoryId; r.FromDate = input.FromDate; r.ToDate = input.ToDate;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Equipment.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var r = await _db.Set<EquipmentRequest>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(r.ProjectId)) return NotFound();
        if (r.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "An approved equipment request cannot be deleted" });
        _db.Set<EquipmentRequest>().Remove(r); await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("{id:long}/submit"), HasPermission("Equipment.Edit")]
    public Task<IActionResult> Submit(long id, CancellationToken ct) => Move(id, DocumentStatus.Submitted, new[] { DocumentStatus.Draft, DocumentStatus.Returned }, ct);
    [HttpPost("{id:long}/approve"), HasPermission("Equipment.Approve")]
    public Task<IActionResult> Approve(long id, CancellationToken ct) => Move(id, DocumentStatus.Approved, new[] { DocumentStatus.Submitted, DocumentStatus.UnderReview }, ct);
    [HttpPost("{id:long}/reject"), HasPermission("Equipment.Approve")]
    public Task<IActionResult> Reject(long id, CancellationToken ct) => Move(id, DocumentStatus.Rejected, new[] { DocumentStatus.Submitted, DocumentStatus.UnderReview }, ct);

    private async Task<IActionResult> Move(long id, DocumentStatus to, DocumentStatus[] from, CancellationToken ct)
    {
        var r = await _db.Set<EquipmentRequest>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(r.ProjectId)) return NotFound();
        if (!from.Contains(r.Status)) return BadRequest(new ProblemDetails { Title = $"Cannot move a {r.Status} equipment request to {to}" });
        // SoD (Phase 4): you cannot approve an equipment request you created.
        if (to == DocumentStatus.Approved && Sod.BlocksSelfApproval(_current, r.CreatedById))
            return StatusCode(403, new ProblemDetails { Status = 403, Title = "You cannot approve an equipment request you created (segregation of duties)" });
        r.Status = to; await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }
}
