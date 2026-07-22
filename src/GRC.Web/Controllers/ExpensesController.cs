using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ───────────────────────── Expense Categories ─────────────────────────
[ApiController]
[Route("api/v1/expense-categories")]
public class ExpenseCategoriesController : ControllerBase
{
    private readonly IAppDbContext _db;
    public ExpenseCategoriesController(IAppDbContext db) => _db = db;

    public record CatDto(long Id, string Name, bool IsActive);
    public record CatInput(string Name, bool IsActive);

    [HttpGet, HasPermission("Expenses.Read")]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var data = await _db.Set<ExpenseCategory>().AsNoTracking().OrderBy(c => c.Name).Select(c => new CatDto(c.Id, c.Name, c.IsActive)).ToListAsync(ct);
        return Ok(new { data, page = 1, pageSize = data.Count, total = data.Count });
    }

    [HttpPost, HasPermission("Expenses.Create")]
    public async Task<IActionResult> Create([FromBody] CatInput i, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(i.Name)) return BadRequest(new ProblemDetails { Title = "Name is required" });
        var c = new ExpenseCategory { Name = i.Name.Trim(), IsActive = i.IsActive };
        _db.Set<ExpenseCategory>().Add(c); await _db.SaveChangesAsync(ct);
        return Ok(new CatDto(c.Id, c.Name, c.IsActive));
    }

    [HttpPut("{id:long}"), HasPermission("Expenses.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] CatInput i, CancellationToken ct)
    {
        var c = await _db.Set<ExpenseCategory>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        c.Name = i.Name.Trim(); c.IsActive = i.IsActive;
        await _db.SaveChangesAsync(ct);
        return Ok(new CatDto(c.Id, c.Name, c.IsActive));
    }

    [HttpDelete("{id:long}"), HasPermission("Expenses.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var c = await _db.Set<ExpenseCategory>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        _db.Set<ExpenseCategory>().Remove(c); await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}

// ───────────────────────── Expenses (→ Actual on approval) ─────────────────────────
[ApiController]
[Route("api/v1/expenses")]
public class ExpensesController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly ICurrentUser _current;
    private readonly IApprovalEngine _approvals;
    private readonly IApprovalFinalizer _finalizer;
    private readonly IProjectScope _scope;
    public ExpensesController(IAppDbContext db, INumberGenerator numbers, ICurrentUser current, IApprovalEngine approvals, IApprovalFinalizer finalizer, IProjectScope scope)
    { _db = db; _numbers = numbers; _current = current; _approvals = approvals; _finalizer = finalizer; _scope = scope; }

    public record ExpenseDto(long Id, string ExpenseNo, long ProjectId, string? ProjectName, long? CategoryId, string? CategoryName,
        long CostCodeId, string? CostCodeName, CostType CostType, decimal Amount, DateTime ExpenseDate, DocumentStatus Status, string? RowVersion);
    public record ExpenseInput(long ProjectId, long? CategoryId, long CostCodeId, CostType CostType, decimal Amount, DateTime ExpenseDate, string? RowVersion = null, string? ClientRequestId = null);

    private IQueryable<Expense> Q() => _db.Set<Expense>().Include(e => e.Project).Include(e => e.Category).Include(e => e.CostCode);
    private static ExpenseDto Map(Expense e) => new(e.Id, e.ExpenseNo, e.ProjectId, e.Project?.Name, e.CategoryId, e.Category?.Name, e.CostCodeId, e.CostCode == null ? null : e.CostCode.Code + " · " + e.CostCode.Name, e.CostType, e.Amount, e.ExpenseDate, e.Status, Concurrency.Token(e));

    [HttpGet, HasPermission("Expenses.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] string? status, [FromQuery] long? createdById,
        [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(e => e.ProjectId == projectId);
        if (createdById.HasValue) query = query.Where(e => e.CreatedById == createdById);
        if (Enum.TryParse<DocumentStatus>(status, true, out var st)) query = query.Where(e => e.Status == st);
        if (from.HasValue) query = query.Where(e => e.ExpenseDate >= from.Value);
        if (to.HasValue) query = query.Where(e => e.ExpenseDate < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); query = query.Where(x => __ids.Contains(x.ProjectId)); }
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(e => e.ExpenseNo.Contains(q));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(e => e.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpPost, HasPermission("Expenses.Create")]
    public async Task<IActionResult> Create([FromBody] ExpenseInput i, CancellationToken ct)
    {
        // Offline-replay idempotency (Mobile App M1): a mobile outbox retrying after a lost response must not
        // double-create. Same client GUID (from the same creator) → return the already-created row.
        var reqId = string.IsNullOrWhiteSpace(i.ClientRequestId) ? null : i.ClientRequestId!.Trim();
        if (reqId is { Length: > 64 }) return BadRequest(new ProblemDetails { Title = "clientRequestId is too long (max 64)." });
        if (reqId is not null)
        {
            var dup = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.ClientRequestId == reqId && x.CreatedById == _current.UserId, ct);
            if (dup is not null) return Ok(Map(dup));
        }
        if (!await _db.Set<Project>().AnyAsync(p => p.Id == i.ProjectId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid project" });
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(i.ProjectId)) return NotFound();
        if (!await _db.Set<CostCode>().AnyAsync(c => c.Id == i.CostCodeId && (c.ProjectId == i.ProjectId || c.ProjectId == null), ct)) return BadRequest(new ProblemDetails { Title = "That cost code does not belong to this project" });
        var e = new Expense { ExpenseNo = await _numbers.NextAsync("EXPENSE", null, ct), ProjectId = i.ProjectId, CategoryId = i.CategoryId, CostCodeId = i.CostCodeId, CostType = i.CostType, Amount = i.Amount, ExpenseDate = i.ExpenseDate == default ? DateTime.UtcNow : i.ExpenseDate, PaidById = _current.UserId, Status = DocumentStatus.Draft, ClientRequestId = reqId };
        _db.Set<Expense>().Add(e); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == e.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Expenses.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] ExpenseInput i, CancellationToken ct)
    {
        var e = await _db.Set<Expense>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); if (!__ids.Contains(e.ProjectId)) return NotFound(); if (!__ids.Contains(i.ProjectId)) return NotFound(); }
        if (e.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = "Only a draft or returned expense can be edited — a submitted expense is locked while it awaits approval (maker-checker)" });
        e.ProjectId = i.ProjectId; e.CategoryId = i.CategoryId; e.CostCodeId = i.CostCodeId; e.CostType = i.CostType; e.Amount = i.Amount; e.ExpenseDate = i.ExpenseDate;
        Concurrency.Stamp(_db, e, i.RowVersion);   // stale edit → 409 via DbExceptionMiddleware
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Expenses.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var e = await _db.Set<Expense>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(e.ProjectId)) return NotFound();
        if (e.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "An approved expense cannot be deleted" });
        await ApprovalCleanup.CancelOpenAsync(_db, DocTypes.Expense, id, ct);   // don't orphan an open approval request
        _db.Set<Expense>().Remove(e); await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("{id:long}/submit"), HasPermission("Expenses.Edit")]
    public async Task<IActionResult> Submit(long id, CancellationToken ct)
    {
        var e = await _db.Set<Expense>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(e.ProjectId)) return NotFound();
        if (e.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = $"Cannot submit a {e.Status} expense" });
        e.Status = DocumentStatus.Submitted; await _db.SaveChangesAsync(ct);
        await _approvals.RouteAsync(DocTypes.Expense, e.Id, e.ProjectId, e.Amount, _current.UserId ?? e.CreatedById ?? 0, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/reject"), HasPermission("Expenses.Approve")]
    public async Task<IActionResult> Reject(long id, CancellationToken ct)
    {
        var e = await _db.Set<Expense>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (e.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted expense can be rejected" });
        var req = await _approvals.FindOpenAsync(DocTypes.Expense, id, ct);
        if (req is not null)
        {
            var rr = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Reject, null, null, ct);
            if (!rr.Success) return StatusCode(rr.Status, new ProblemDetails { Title = rr.Error, Status = rr.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(e.ProjectId)) return NotFound();
        e.Status = DocumentStatus.Rejected; await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/approve"), HasPermission("Expenses.Approve")]
    public async Task<IActionResult> Approve(long id, CancellationToken ct)
    {
        var e = await _db.Set<Expense>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (e.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted expense can be approved" });
        // Routed multi-step approval drives the engine (SoD + steps enforced there).
        var req = await _approvals.FindOpenAsync(DocTypes.Expense, id, ct);
        if (req is not null)
        {
            var r = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Approve, null, null, ct);
            if (!r.Success) return StatusCode(r.Status, new ProblemDetails { Title = r.Error, Status = r.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        // Legacy single-step (no matrix rule matched at submit).
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(e.ProjectId)) return NotFound();
        if (Sod.BlocksSelfApproval(_current, e.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot approve an expense you created", Status = 403 });
        // Cost-Center budget gate — same check the engine runs, so the direct approve can't bypass it.
        if (await _finalizer.PreApproveErrorAsync(DocTypes.Expense, id, _current.IsSuperAdmin, ct) is { } gateErr)
            return Conflict(new ProblemDetails { Title = gateErr, Status = 409 });
        await _finalizer.FinalizeAsync(DocTypes.Expense, id, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    public record VoidInput(string? Reason);

    /// <summary>Phase 5 — void an APPROVED expense: reverses its cost entry out of the project ledger
    /// (append-only negative reversal, never a delete) and cancels the document. Approver-level action,
    /// SoD-blocked from the creator, reason mandatory.</summary>
    [HttpPost("{id:long}/void"), HasPermission("Expenses.Approve")]
    public async Task<IActionResult> Void(long id, [FromBody] VoidInput i, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(i?.Reason)) return BadRequest(new ProblemDetails { Title = "A reason is required to void a financial document" });
        var e = await _db.Set<Expense>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(e.ProjectId)) return NotFound();
        if (e.Status != DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = $"Only an approved expense can be voided (this one is {e.Status}) — drafts can simply be deleted." });
        if (Sod.BlocksSelfApproval(_current, e.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot void an expense you created (segregation of duties)", Status = 403 });
        await CostReversal.ReverseAsync(_db, CostEntrySource.Expense, id, $"Expense {e.ExpenseNo} voided: {i!.Reason!.Trim()}", ct);
        e.Status = DocumentStatus.Cancelled;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }
}
