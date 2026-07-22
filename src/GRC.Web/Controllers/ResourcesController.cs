using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ───────────────────────── Resource master (labour / plant / crew / subcontractor) ─────────────────────────
[ApiController]
[Route("api/v1/resources")]
public class ResourcesController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    public ResourcesController(IAppDbContext db, INumberGenerator numbers) { _db = db; _numbers = numbers; }

    public record ResDto(long Id, string ResourceCode, string Name, ResourceType Type, decimal CostRate, string? Unit, long? UserId, bool IsActive);
    public record ResInput(string Name, ResourceType Type, decimal CostRate, string? Unit, long? UserId, bool IsActive);
    private static ResDto Map(Resource r) => new(r.Id, r.ResourceCode, r.Name, r.Type, r.CostRate, r.Unit, r.UserId, r.IsActive);

    [HttpGet, HasPermission("Resources.Read")]
    public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = _db.Set<Resource>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(r => r.Name.Contains(q) || r.ResourceCode.Contains(q));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(r => r.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpPost, HasPermission("Resources.Create")]
    public async Task<IActionResult> Create([FromBody] ResInput i, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(i.Name)) return BadRequest(new ProblemDetails { Title = "Resource name is required" });
        var r = new Resource { ResourceCode = await _numbers.NextAsync("RESOURCE", null, ct), Name = i.Name.Trim(), Type = i.Type, CostRate = i.CostRate, Unit = i.Unit?.Trim() ?? "hour", UserId = i.UserId, IsActive = i.IsActive };
        _db.Set<Resource>().Add(r); await _db.SaveChangesAsync(ct);
        return Ok(Map(r));
    }

    [HttpPut("{id:long}"), HasPermission("Resources.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] ResInput i, CancellationToken ct)
    {
        var r = await _db.Set<Resource>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        r.Name = i.Name.Trim(); r.Type = i.Type; r.CostRate = i.CostRate; r.Unit = i.Unit?.Trim(); r.UserId = i.UserId; r.IsActive = i.IsActive;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(r));
    }

    [HttpDelete("{id:long}"), HasPermission("Resources.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var r = await _db.Set<Resource>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (await _db.Set<Timesheet>().AnyAsync(t => t.ResourceId == id, ct)) return BadRequest(new ProblemDetails { Title = "Cannot delete a resource that has timesheets" });
        _db.Set<Resource>().Remove(r); await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}

// ───────────────────────── Timesheets (labour/plant hours -> Actual on approval) ─────────────────────────
[ApiController]
[Route("api/v1/timesheets")]
public class TimesheetsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _current;
    private readonly IProjectScope _scope;
    private readonly IBudgetGuard _guard;
    public TimesheetsController(IAppDbContext db, ICurrentUser current, IProjectScope scope, IBudgetGuard guard) { _db = db; _current = current; _scope = scope; _guard = guard; }

    public record TsDto(long Id, long ProjectId, string? ProjectName, long? ResourceId, string? ResourceName, long? ProjectTaskId, long CostCodeId, string? CostCodeName,
        CostType CostType, DateTime Date, decimal Hours, decimal Rate, decimal Amount, DocumentStatus Status);
    public record TsInput(long ProjectId, long? ResourceId, long? ProjectTaskId, long CostCodeId, CostType CostType, DateTime Date, decimal Hours, decimal Rate, string? ClientRequestId = null);

    private IQueryable<Timesheet> Q() => _db.Set<Timesheet>().Include(t => t.Project).Include(t => t.Resource).Include(t => t.CostCode);
    private static TsDto Map(Timesheet t) => new(t.Id, t.ProjectId, t.Project?.Name, t.ResourceId, t.Resource?.Name, t.ProjectTaskId, t.CostCodeId,
        t.CostCode == null ? null : t.CostCode.Code + " · " + t.CostCode.Name, t.CostType, t.Date, t.Hours, t.Rate, t.Amount, t.Status);

    [HttpGet, HasPermission("Resources.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(t => t.ProjectId == projectId);
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => __ids.Contains(x.ProjectId)); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(t => t.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpGet("{id:long}"), HasPermission("Resources.Read")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var t = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(t.ProjectId)) return NotFound();
        return Ok(Map(t));
    }

    private async Task<IActionResult?> ValidateAsync(TsInput i, CancellationToken ct)
    {
        if (!await _db.Set<Project>().AnyAsync(p => p.Id == i.ProjectId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid project" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(i.ProjectId)) return NotFound();
        if (!await _db.Set<CostCode>().AnyAsync(c => c.Id == i.CostCodeId && (c.ProjectId == i.ProjectId || c.ProjectId == null), ct)) return BadRequest(new ProblemDetails { Title = "That cost code does not belong to this project" });
        if (i.Hours <= 0) return BadRequest(new ProblemDetails { Title = "Hours must be greater than zero" });
        return null;
    }

    private async Task<decimal> RateAsync(TsInput i, CancellationToken ct)
    {
        if (i.Rate > 0) return i.Rate;
        if (i.ResourceId is long rid) return await _db.Set<Resource>().Where(r => r.Id == rid).Select(r => r.CostRate).FirstOrDefaultAsync(ct);
        return 0;
    }

    [HttpPost, HasPermission("Resources.Create")]
    public async Task<IActionResult> Create([FromBody] TsInput i, CancellationToken ct)
    {
        // Offline-replay idempotency (Mobile P3, same contract as Expenses M1).
        var reqId = string.IsNullOrWhiteSpace(i.ClientRequestId) ? null : i.ClientRequestId!.Trim();
        if (reqId is { Length: > 64 }) return BadRequest(new ProblemDetails { Title = "clientRequestId is too long (max 64)." });
        if (reqId is not null)
        {
            var dup = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.ClientRequestId == reqId && x.CreatedById == _current.UserId, ct);
            if (dup is not null) return Ok(Map(dup));
        }
        var bad = await ValidateAsync(i, ct); if (bad is not null) return bad;
        var rate = await RateAsync(i, ct);
        var t = new Timesheet { ProjectId = i.ProjectId, ResourceId = i.ResourceId, ProjectTaskId = i.ProjectTaskId, CostCodeId = i.CostCodeId, CostType = i.CostType, Date = i.Date == default ? DateTime.UtcNow : i.Date, Hours = i.Hours, Rate = rate, Amount = i.Hours * rate, Status = DocumentStatus.Draft, ClientRequestId = reqId };
        _db.Set<Timesheet>().Add(t); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == t.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Resources.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] TsInput i, CancellationToken ct)
    {
        var t = await _db.Set<Timesheet>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(t.ProjectId)) return NotFound();
        if (t.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "An approved timesheet cannot be edited" });
        var bad = await ValidateAsync(i, ct); if (bad is not null) return bad;
        var rate = await RateAsync(i, ct);
        t.ProjectId = i.ProjectId; t.ResourceId = i.ResourceId; t.ProjectTaskId = i.ProjectTaskId; t.CostCodeId = i.CostCodeId; t.CostType = i.CostType; t.Date = i.Date; t.Hours = i.Hours; t.Rate = rate; t.Amount = i.Hours * rate;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Resources.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var t = await _db.Set<Timesheet>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(t.ProjectId)) return NotFound();
        if (t.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "An approved timesheet cannot be deleted" });
        _db.Set<Timesheet>().Remove(t); await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("{id:long}/submit"), HasPermission("Resources.Edit")]
    public Task<IActionResult> Submit(long id, CancellationToken ct) => Move(id, DocumentStatus.Submitted, new[] { DocumentStatus.Draft, DocumentStatus.Returned }, ct);
    [HttpPost("{id:long}/reject"), HasPermission("Resources.Approve")]
    public Task<IActionResult> Reject(long id, CancellationToken ct) => Move(id, DocumentStatus.Rejected, new[] { DocumentStatus.Submitted, DocumentStatus.UnderReview }, ct);

    /// <summary>Approve a timesheet -> post the labour/plant cost to the project ledger (idempotent; SoD: not your own).</summary>
    [HttpPost("{id:long}/approve"), HasPermission("Resources.Approve")]
    public async Task<IActionResult> Approve(long id, CancellationToken ct)
    {
        var t = await _db.Set<Timesheet>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(t.ProjectId)) return NotFound();
        if (t.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted timesheet can be approved" });
        if (Sod.BlocksSelfApproval(_current, t.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot approve a timesheet you created", Status = 403 });
        // Cost-Center budget gate — labour actuals can't push a center past its allocation.
        if (await _guard.CheckAsync(t.ProjectId, new[] { (t.CostCodeId, t.Amount) }, BudgetStage.Actual, _current.IsSuperAdmin, ct: ct) is { } gateErr)
            return Conflict(new ProblemDetails { Title = gateErr, Status = 409 });
        t.Status = DocumentStatus.Approved;
        if (t.Amount > 0 && !await _db.Set<CostEntry>().AnyAsync(e => e.Source == CostEntrySource.Timesheet && e.SourceId == t.Id && !e.IsReversal, ct))
            _db.Set<CostEntry>().Add(new CostEntry { ProjectId = t.ProjectId, CostCodeId = t.CostCodeId, CostType = t.CostType, EntryDate = t.Date, Amount = t.Amount, Source = CostEntrySource.Timesheet, SourceId = t.Id, Description = "Timesheet " + t.Hours.ToString("0.##") + "h" });
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    public record VoidInput(string? Reason);

    /// <summary>QA P3: void an APPROVED timesheet — reverses its labour/plant actual out of the ledger
    /// (the correction path for a wrongly-approved timesheet; history stays append-only).</summary>
    [HttpPost("{id:long}/void"), HasPermission("Resources.Approve")]
    public async Task<IActionResult> Void(long id, [FromBody] VoidInput i, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(i?.Reason)) return BadRequest(new ProblemDetails { Title = "A reason is required to void a financial document" });
        var t = await _db.Set<Timesheet>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(t.ProjectId)) return NotFound();
        if (t.Status != DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = $"Only an approved timesheet can be voided (this one is {t.Status})." });
        if (Sod.BlocksSelfApproval(_current, t.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot void a timesheet you created (segregation of duties)", Status = 403 });
        if (await CostReversal.AlreadyReversedAsync(_db, CostEntrySource.Timesheet, id, ct)) return BadRequest(new ProblemDetails { Title = "This timesheet has already been voided." });
        await CostReversal.ReverseAsync(_db, CostEntrySource.Timesheet, id, $"Timesheet voided: {i!.Reason!.Trim()}", ct);
        t.Status = DocumentStatus.Cancelled;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    private async Task<IActionResult> Move(long id, DocumentStatus to, DocumentStatus[] from, CancellationToken ct)
    {
        var t = await _db.Set<Timesheet>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(t.ProjectId)) return NotFound();
        if (!from.Contains(t.Status)) return BadRequest(new ProblemDetails { Title = $"Cannot move a {t.Status} timesheet to {to}" });
        t.Status = to; await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }
}
