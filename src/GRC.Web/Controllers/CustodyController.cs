using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ════════════════════════ CUSTODY (Phase 2) — hierarchical money accountability ════════════════════════
// Access is RELATIONSHIP-based (per the redesign spec): the assignee sees their own custody; the assigner
// (and ancestor assigners) see their whole subtree; Custody.FullControl / super-admin see everything; anyone
// else gets 404 (existence is never leaked). Balances move ONLY via atomic conditional updates, and the DB
// carries a CHECK (Available ≥ 0) as the last line of defence — overdraw is impossible even under races.

/// <summary>Shared relationship/visibility logic for the three custody controllers.</summary>
public static class CustodyAccess
{
    public static bool IsCustodyAdmin(ICurrentUser me) =>
        me.IsSuperAdmin || me.Permissions.Contains("Custody.FullControl");

    /// <summary>Ids of every assignment the caller may see: their own + every subtree they (or their
    /// sub-assigners) funded. Loads the (small) assignment graph once and walks it in memory.</summary>
    public static async Task<HashSet<long>> VisibleIdsAsync(IAppDbContext db, ICurrentUser me, CancellationToken ct)
    {
        var all = await db.Set<CustodyAssignment>().AsNoTracking()
            .Select(a => new { a.Id, a.ParentAssignmentId, a.AssignerId, a.AssigneeId }).ToListAsync(ct);
        if (IsCustodyAdmin(me)) return all.Select(a => a.Id).ToHashSet();
        var uid = me.UserId ?? 0;
        var byParent = all.GroupBy(a => a.ParentAssignmentId).ToDictionary(g => g.Key ?? 0L, g => g.Select(x => x.Id).ToList());
        var visible = new HashSet<long>(all.Where(a => a.AssigneeId == uid || a.AssignerId == uid).Select(a => a.Id));
        // expand: everything under a node I can see as its assigner (my funded subtrees)
        var frontier = new Queue<long>(all.Where(a => a.AssignerId == uid).Select(a => a.Id));
        while (frontier.Count > 0)
        {
            var id = frontier.Dequeue();
            if (!byParent.TryGetValue(id, out var kids)) continue;
            foreach (var k in kids) if (visible.Add(k)) frontier.Enqueue(k);
        }
        return visible;
    }
}

[ApiController]
[Route("api/v1/custody-assignments")]
public class CustodyAssignmentsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _current;
    private readonly INumberGenerator _numbers;
    public CustodyAssignmentsController(IAppDbContext db, ICurrentUser current, INumberGenerator numbers)
    { _db = db; _current = current; _numbers = numbers; }

    // ProjectIds (2026-07-08): 0 = general custody (any project), 1 = single-project (CC optional),
    // 2+ = multi-project scope. Legacy single ProjectId/CostCenterId still accepted.
    public record RootInput(long AssigneeId, long? ProjectId, long? CostCenterId, decimal Amount, string? Purpose, List<long>? ProjectIds);
    public record SubInput(long AssigneeId, decimal Amount, string? Purpose);
    public record TopUpInput(decimal Amount, string? Note);

    private IQueryable<CustodyAssignment> Q() => _db.Set<CustodyAssignment>()
        .Include(a => a.Assigner).Include(a => a.Assignee).Include(a => a.Project).Include(a => a.CostCenter)
        .Include(a => a.ScopeProjects).ThenInclude(sp => sp.Project);

    private object Map(CustodyAssignment a)
    {
        var scope = a.ScopeProjects.Select(sp => new { id = sp.ProjectId, no = sp.Project?.ProjectNo, name = sp.Project?.Name }).ToList();
        var projectLabel = a.Project != null ? a.Project.ProjectNo
            : scope.Count > 0 ? $"{scope.Count} projects" : "Any project";
        return new
        {
            a.Id, a.AssignmentNo, a.AssignerId, assignerName = a.Assigner?.FullName, a.AssigneeId, assigneeName = a.Assignee?.FullName,
            a.ProjectId, projectName = a.Project?.Name, projectNo = a.Project?.ProjectNo,
            projects = scope, projectLabel,
            a.CostCenterId, costCenterName = a.CostCenter == null ? null : a.CostCenter.Code + " · " + a.CostCenter.Name,
            a.ParentAssignmentId, a.Depth, a.Purpose,
            assigned = a.AssignedAmount, subAssigned = a.SubAssignedAmount, spent = a.SpentAmount, returned = a.ReturnedAmount,
            available = a.AvailableAmount, status = a.Status.ToString(), a.SettledAtUtc,
            isMine = a.AssigneeId == (_current.UserId ?? 0), isIssuedByMe = a.AssignerId == (_current.UserId ?? 0),
        };
    }

    private void Ledger(long assignmentId, CustodyEntryType type, decimal amount, long? refId = null, string? note = null, long? reversesEntryId = null) =>
        _db.Set<CustodyEntry>().Add(new CustodyEntry { CustodyAssignmentId = assignmentId, Type = type, Amount = amount, RefId = refId, ActorId = _current.UserId, WhenUtc = DateTime.UtcNow, Note = note, ReversesEntryId = reversesEntryId });

    // QA M-17: a movement that UNDOES an earlier ledger row must be recorded as a Reversal REFERENCING that row —
    // typed entries (Return/Adjustment) move the wrong column when balances are rebuilt from the append-only ledger.
    private Task<long?> OriginalEntryIdAsync(long assignmentId, CustodyEntryType type, long? refId, CancellationToken ct) =>
        _db.Set<CustodyEntry>().Where(e => e.CustodyAssignmentId == assignmentId && e.Type == type && (refId == null || e.RefId == refId))
            .OrderBy(e => e.Id).Select(e => (long?)e.Id).FirstOrDefaultAsync(ct);

    [HttpGet, HasPermission("Custody.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] string? status, CancellationToken ct)
    {
        var visible = await CustodyAccess.VisibleIdsAsync(_db, _current, ct);
        var q = Q().AsNoTracking().Where(a => visible.Contains(a.Id));
        if (projectId.HasValue) q = q.Where(a => a.ProjectId == projectId || a.ScopeProjects.Any(sp => sp.ProjectId == projectId));
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<CustodyAssignmentStatus>(status, out var st)) q = q.Where(a => a.Status == st);
        var rows = await q.OrderByDescending(a => a.Id).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), total = rows.Count });
    }

    [HttpGet("{id:long}"), HasPermission("Custody.Read")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var visible = await CustodyAccess.VisibleIdsAsync(_db, _current, ct);
        if (!visible.Contains(id)) return NotFound();                     // no relationship → existence never leaks
        var a = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        var entries = await _db.Set<CustodyEntry>().AsNoTracking().Where(e => e.CustodyAssignmentId == id)
            .OrderByDescending(e => e.Id).Take(100)
            .Select(e => new { e.Id, type = e.Type.ToString(), e.Amount, e.RefId, e.ActorId, e.WhenUtc, e.Note }).ToListAsync(ct);
        var children = await Q().AsNoTracking().Where(x => x.ParentAssignmentId == id).ToListAsync(ct);
        return Ok(new { assignment = Map(a), entries, children = children.Select(Map) });
    }

    /// <summary>Fund a ROOT custody (treasury → holder). Custody.Create = Finance/Admin per the approved decision.
    /// Project is OPTIONAL (2026-07-08): fund for one project (optionally earmarked to its cost center),
    /// for several projects (multi-project scope), or with no project at all (general custody). Expenses
    /// always name their concrete project and are validated against this scope.</summary>
    [HttpPost, HasPermission("Custody.Create")]
    public async Task<IActionResult> CreateRoot([FromBody] RootInput i, CancellationToken ct)
    {
        if (i.Amount <= 0) return BadRequest(new ProblemDetails { Title = "Amount must be greater than zero" });
        if (i.AssigneeId == (_current.UserId ?? 0) && !_current.IsSuperAdmin)
            return BadRequest(new ProblemDetails { Title = "You cannot fund custody to yourself — a second person must hold the money (segregation of duties)" });
        var assignee = await _db.Set<User>().FirstOrDefaultAsync(u => u.Id == i.AssigneeId && u.Status == UserStatus.Active, ct);
        if (assignee is null) return BadRequest(new ProblemDetails { Title = "Select an active user to hold the custody" });

        // Normalize the scope: new multi-select list wins; legacy single ProjectId still accepted.
        var ids = (i.ProjectIds is { Count: > 0 } ? i.ProjectIds : i.ProjectId is { } p1 ? new List<long> { p1 } : new List<long>())
            .Distinct().ToList();
        if (ids.Count > 0)
        {
            var found = await _db.Set<Project>().CountAsync(p => ids.Contains(p.Id), ct);
            if (found != ids.Count) return BadRequest(new ProblemDetails { Title = "One of the selected projects no longer exists" });
        }
        CostCenter? cc = null;
        if (i.CostCenterId is { } ccId)
        {
            if (ids.Count != 1) return BadRequest(new ProblemDetails { Title = "A cost-center earmark needs exactly ONE project selected — for multi-project or general custody leave the cost center empty" });
            cc = await _db.Set<CostCenter>().FirstOrDefaultAsync(c => c.Id == ccId && c.ProjectId == ids[0], ct);
            if (cc is null) return BadRequest(new ProblemDetails { Title = "Select a cost center belonging to the chosen project" });
            if (cc.Status != CostCenterStatus.Active) return BadRequest(new ProblemDetails { Title = $"Cost center {cc.Code} is {cc.Status} — custody can only be funded from an Active cost center" });
        }

        var a = new CustodyAssignment
        {
            AssignmentNo = await _numbers.NextAsync("CUSTODYASSIGN", null, ct),
            AssignerId = _current.UserId ?? 0, AssigneeId = i.AssigneeId,
            ProjectId = ids.Count == 1 ? ids[0] : null, CostCenterId = cc?.Id, Purpose = i.Purpose?.Trim(),
            AssignedAmount = i.Amount, Depth = 0, Status = CustodyAssignmentStatus.Active,
        };
        if (ids.Count >= 2) foreach (var pid in ids) a.ScopeProjects.Add(new CustodyAssignmentProject { ProjectId = pid });
        _db.Set<CustodyAssignment>().Add(a);
        await _db.SaveChangesAsync(ct);
        Ledger(a.Id, CustodyEntryType.Assign, i.Amount, note: "Root funding");
        var scopeText = ids.Count == 0 ? "any project" : ids.Count == 1 ? "one project" : $"{ids.Count} projects";
        _db.Set<Notification>().Add(new Notification
        {
            UserId = i.AssigneeId, Title = "Custody assigned to you",
            Body = $"{a.AssignmentNo}: you now hold {i.Amount:0.###} KD (scope: {scopeText}) — every fils must be accounted for (spend, sub-assign, or return).",
            Link = $"#custody/{a.Id}", Type = NotificationType.Info, EmailEligible = true, CreatedAtUtc = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == a.Id, ct)));
    }

    /// <summary>Sub-assign part of MY custody down the chain (holder-only; atomic — can never exceed Available).</summary>
    [HttpPost("{id:long}/sub-assignments"), HasPermission("Custody.Read")]
    public async Task<IActionResult> SubAssign(long id, [FromBody] SubInput i, CancellationToken ct)
    {
        var parent = await _db.Set<CustodyAssignment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (parent is null) return NotFound();
        var admin = CustodyAccess.IsCustodyAdmin(_current);
        if (!admin && parent.AssigneeId != (_current.UserId ?? 0)) return NotFound();  // only the holder hands money down
        if (i.Amount <= 0) return BadRequest(new ProblemDetails { Title = "Amount must be greater than zero" });
        if (parent.Status != CustodyAssignmentStatus.Active) return BadRequest(new ProblemDetails { Title = $"This custody is {parent.Status} — no new sub-assignments" });
        if (parent.Depth >= 10) return BadRequest(new ProblemDetails { Title = "Maximum custody chain depth reached" });
        if (i.AssigneeId == parent.AssigneeId) return BadRequest(new ProblemDetails { Title = "You already hold this custody — pick another person" });
        var assignee = await _db.Set<User>().FirstOrDefaultAsync(u => u.Id == i.AssigneeId && u.Status == UserStatus.Active, ct);
        if (assignee is null) return BadRequest(new ProblemDetails { Title = "Select an active user to hold the sub-custody" });
        // Cycle prevention: the candidate must not already hold/have funded an ANCESTOR of this node.
        var cur = parent;
        while (cur is not null)
        {
            if (cur.AssigneeId == i.AssigneeId || cur.AssignerId == i.AssigneeId)
                return BadRequest(new ProblemDetails { Title = "That user is already in this custody chain — circular assignments are not allowed" });
            cur = cur.ParentAssignmentId is { } pid ? await _db.Set<CustodyAssignment>().FirstOrDefaultAsync(x => x.Id == pid, ct) : null;
        }

        // ONE transaction: the parent reserve (ExecuteUpdate auto-commits on its own) + the child creation + ledger
        // must be atomic — otherwise a failure after the reserve permanently inflates the parent with no child (money
        // vanishes, breaking the rebuildable-from-ledger invariant).
        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        // ATOMIC check-and-reserve on the parent: one conditional UPDATE — no read-modify-write race.
        var moved = await _db.Set<CustodyAssignment>()
            .Where(x => x.Id == id && x.Status == CustodyAssignmentStatus.Active
                     && x.AssignedAmount - x.SubAssignedAmount - x.SpentAmount - x.ReturnedAmount >= i.Amount)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.SubAssignedAmount, x => x.SubAssignedAmount + i.Amount), ct);
        if (moved == 0) return Conflict(new ProblemDetails { Title = $"Insufficient custody balance — only {parent.AvailableAmount:0.###} KD is available", Status = 409 });

        var child = new CustodyAssignment
        {
            AssignmentNo = await _numbers.NextAsync("CUSTODYASSIGN", null, ct),
            AssignerId = _current.UserId ?? 0, AssigneeId = i.AssigneeId,
            ProjectId = parent.ProjectId, CostCenterId = parent.CostCenterId,     // money stays earmarked to the same CC
            ParentAssignmentId = parent.Id, Depth = parent.Depth + 1, Purpose = i.Purpose?.Trim(),
            AssignedAmount = i.Amount, Status = CustodyAssignmentStatus.Active,
        };
        // Sub-custody inherits the parent's multi-project scope — the chain never widens what money is for.
        var parentScope = await _db.Set<CustodyAssignmentProject>().Where(sp => sp.CustodyAssignmentId == parent.Id).Select(sp => sp.ProjectId).ToListAsync(ct);
        foreach (var pidScope in parentScope) child.ScopeProjects.Add(new CustodyAssignmentProject { ProjectId = pidScope });
        _db.Set<CustodyAssignment>().Add(child);
        await _db.SaveChangesAsync(ct);
        Ledger(parent.Id, CustodyEntryType.SubAssign, i.Amount, refId: child.Id);
        Ledger(child.Id, CustodyEntryType.Assign, i.Amount, refId: parent.Id, note: $"Sub-assigned from {parent.AssignmentNo}");
        _db.Set<Notification>().Add(new Notification
        {
            UserId = i.AssigneeId, Title = "Custody assigned to you",
            Body = $"{child.AssignmentNo}: {i.Amount:0.###} KD sub-assigned to you from {parent.AssignmentNo}.",
            Link = $"#custody/{child.Id}", Type = NotificationType.Info, EmailEligible = true, CreatedAtUtc = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == child.Id, ct)));
    }

    /// <summary>Top-up an ACTIVE/EXHAUSTED custody (funder or Custody.Create holder on roots; parent-holder on subs).</summary>
    [HttpPost("{id:long}/topup"), HasPermission("Custody.Create")]
    public async Task<IActionResult> TopUp(long id, [FromBody] TopUpInput i, CancellationToken ct)
    {
        var a = await _db.Set<CustodyAssignment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        var admin = CustodyAccess.IsCustodyAdmin(_current);
        if (!admin && a.AssignerId != (_current.UserId ?? 0)) return NotFound();      // only whoever funded it tops it up
        if (i.Amount <= 0) return BadRequest(new ProblemDetails { Title = "Amount must be greater than zero" });
        if (a.Status is not (CustodyAssignmentStatus.Active or CustodyAssignmentStatus.Exhausted))
            return BadRequest(new ProblemDetails { Title = $"A {a.Status} custody cannot be topped up" });
        // ONE transaction (QA M-13): parent draw + child credit + ledger rows land together or not at all,
        // and the child update is CONDITIONAL on its status so a concurrent Cancel/Settle can't be resurrected.
        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        if (a.ParentAssignmentId is { } pid)
        {
            // Sub-custody top-up draws from the parent — atomically.
            var moved = await _db.Set<CustodyAssignment>()
                .Where(x => x.Id == pid && x.Status == CustodyAssignmentStatus.Active
                         && x.AssignedAmount - x.SubAssignedAmount - x.SpentAmount - x.ReturnedAmount >= i.Amount)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.SubAssignedAmount, x => x.SubAssignedAmount + i.Amount), ct);
            if (moved == 0) return Conflict(new ProblemDetails { Title = "Insufficient balance on the parent custody", Status = 409 });
            Ledger(pid, CustodyEntryType.SubAssign, i.Amount, refId: a.Id, note: "Top-up of sub-custody");
        }
        var credited = await _db.Set<CustodyAssignment>()
            .Where(x => x.Id == id && (x.Status == CustodyAssignmentStatus.Active || x.Status == CustodyAssignmentStatus.Exhausted))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.AssignedAmount, x => x.AssignedAmount + i.Amount)
                                      .SetProperty(x => x.Status, CustodyAssignmentStatus.Active), ct);
        if (credited == 0) return Conflict(new ProblemDetails { Title = "This custody was just cancelled or settled — it can no longer be topped up", Status = 409 });
        Ledger(id, CustodyEntryType.TopUp, i.Amount, note: i.Note);
        if (a.AssigneeId != (_current.UserId ?? 0))
            _db.Set<Notification>().Add(new Notification
            {
                UserId = a.AssigneeId, Title = "Custody topped up",
                Body = $"{a.AssignmentNo}: {i.Amount:0.###} KD was added to your custody{(string.IsNullOrWhiteSpace(i.Note) ? "" : $" — {i.Note!.Trim()}")}.",
                Link = $"#custody/{a.Id}", Type = NotificationType.Info, EmailEligible = true, CreatedAtUtc = DateTime.UtcNow,
            });
        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    /// <summary>Cancel an untouched custody (nothing spent/sub-assigned/returned). Sub-custody refunds its parent.</summary>
    [HttpPost("{id:long}/cancel"), HasPermission("Custody.Read")]
    public async Task<IActionResult> Cancel(long id, CancellationToken ct)
    {
        var a = await _db.Set<CustodyAssignment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        var admin = CustodyAccess.IsCustodyAdmin(_current);
        if (!admin && a.AssignerId != (_current.UserId ?? 0)) return NotFound();
        if (a.Status != CustodyAssignmentStatus.Active) return BadRequest(new ProblemDetails { Title = $"A {a.Status} custody cannot be cancelled" });
        if (a.SpentAmount > 0 || a.SubAssignedAmount > 0 || a.ReturnedAmount > 0)
            return BadRequest(new ProblemDetails { Title = "This custody already has activity — settle it instead (spend must be accounted, sub-custody settled, remainder returned)" });
        if (await _db.Set<CustodyExpense>().AnyAsync(e => e.CustodyAssignmentId == id && e.Status != DocumentStatus.Rejected && e.Status != DocumentStatus.Cancelled, ct))
            return BadRequest(new ProblemDetails { Title = "There are custody expenses recorded against it — settle instead" });
        // ONE transaction (QA M-13): flip the child FIRST with an atomic "still untouched" condition (an in-flight
        // expense approval racing this cancel loses cleanly), and only then refund the parent — together or not at all.
        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        var flipped = await _db.Set<CustodyAssignment>()
            .Where(x => x.Id == id && x.Status == CustodyAssignmentStatus.Active
                     && x.SpentAmount == 0 && x.SubAssignedAmount == 0 && x.ReturnedAmount == 0)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, CustodyAssignmentStatus.Cancelled), ct);
        if (flipped == 0) return Conflict(new ProblemDetails { Title = "This custody just changed (an expense was approved or its status moved) — refresh and settle it instead", Status = 409 });
        if (a.ParentAssignmentId is { } pid)
        {
            var refunded = await _db.Set<CustodyAssignment>()
                .Where(x => x.Id == pid && x.SubAssignedAmount >= a.AssignedAmount)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.SubAssignedAmount, x => x.SubAssignedAmount - a.AssignedAmount), ct);
            if (refunded == 0) return Conflict(new ProblemDetails { Title = "Could not refund the parent custody — refresh and retry", Status = 409 });
            // QA M-17: the refund UNDOES the parent's original SubAssign row — record it as a Reversal of that row.
            Ledger(pid, CustodyEntryType.Reversal, a.AssignedAmount, refId: a.Id, note: $"Cancelled sub-custody {a.AssignmentNo} refunded",
                reversesEntryId: await OriginalEntryIdAsync(pid, CustodyEntryType.SubAssign, a.Id, ct));
        }
        // QA M-17: cancelling zeroes the child — a Reversal of its original Assign row (not a +Adjustment).
        Ledger(id, CustodyEntryType.Reversal, a.AssignedAmount, note: "Cancelled — funds returned to source",
            reversesEntryId: await OriginalEntryIdAsync(id, CustodyEntryType.Assign, null, ct));
        if (a.AssigneeId != (_current.UserId ?? 0))
            _db.Set<Notification>().Add(new Notification
            {
                UserId = a.AssigneeId, Title = "Custody cancelled",
                Body = $"{a.AssignmentNo}: the {a.AssignedAmount:0.###} KD custody was cancelled — you no longer hold this money.",
                Link = $"#custody/{a.Id}", Type = NotificationType.Info, EmailEligible = true, CreatedAtUtc = DateTime.UtcNow,
            });
        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    /// <summary>Settle: every fils accounted (Available = 0, all children settled/cancelled, nothing pending).</summary>
    [HttpPost("{id:long}/settle"), HasPermission("Custody.Read")]
    public async Task<IActionResult> Settle(long id, CancellationToken ct)
    {
        var a = await _db.Set<CustodyAssignment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        var admin = CustodyAccess.IsCustodyAdmin(_current) || _current.Permissions.Contains("Custody.Approve");
        if (!admin && a.AssignerId != (_current.UserId ?? 0)) return NotFound();      // the funder signs off the settlement
        if (a.Status is CustodyAssignmentStatus.Settled or CustodyAssignmentStatus.Cancelled)
            return BadRequest(new ProblemDetails { Title = $"Already {a.Status}" });
        var problems = new List<string>();
        if (a.AvailableAmount != 0) problems.Add($"{a.AvailableAmount:0.###} KD is still unaccounted (spend it or return it)");
        if (await _db.Set<CustodyAssignment>().AnyAsync(c => c.ParentAssignmentId == id && c.Status != CustodyAssignmentStatus.Settled && c.Status != CustodyAssignmentStatus.Cancelled, ct))
            problems.Add("it has unsettled sub-custody");
        if (await _db.Set<CustodyExpense>().AnyAsync(e => e.CustodyAssignmentId == id && (e.Status == DocumentStatus.Draft || e.Status == DocumentStatus.Submitted || e.Status == DocumentStatus.UnderReview || e.Status == DocumentStatus.Returned), ct))
            problems.Add("it has pending custody expenses");
        if (await _db.Set<CustodyReturn>().AnyAsync(r => r.CustodyAssignmentId == id && (r.Status == DocumentStatus.Draft || r.Status == DocumentStatus.Submitted || r.Status == DocumentStatus.UnderReview), ct))
            problems.Add("it has pending returns");
        if (problems.Count > 0) return BadRequest(new ProblemDetails { Title = "Cannot settle — " + string.Join("; ", problems) });
        a.Status = CustodyAssignmentStatus.Settled; a.SettledAtUtc = DateTime.UtcNow;
        Ledger(id, CustodyEntryType.Adjustment, 0, note: "Settled — fully accounted");
        if (a.AssigneeId != (_current.UserId ?? 0))
            _db.Set<Notification>().Add(new Notification
            {
                UserId = a.AssigneeId, Title = "Custody settled",
                Body = $"{a.AssignmentNo}: fully accounted and closed — {a.SpentAmount:0.###} KD spent, {a.ReturnedAmount:0.###} KD returned. Thank you.",
                Link = $"#custody/{a.Id}", Type = NotificationType.Info, EmailEligible = true, CreatedAtUtc = DateTime.UtcNow,
            });
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    /// <summary>Custody-transparency enhancement: the COMPLETE money story of one custody in a single call —
    /// bank-statement ledger with running balance, every expense with its lines (project / cost center / category /
    /// vendor / BOQ item), approval history, linked documents, and spend groupings. Read-only.</summary>
    [HttpGet("{id:long}/breakdown"), HasPermission("Custody.Read")]
    public async Task<IActionResult> Breakdown(long id, CancellationToken ct)
    {
        var a = await _db.Set<CustodyAssignment>().AsNoTracking()
            .Include(x => x.Assignee).Include(x => x.Assigner).Include(x => x.Project).Include(x => x.CostCenter)
            .Include(x => x.ScopeProjects).ThenInclude(sp => sp.Project)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        var visible = await CustodyAccess.VisibleIdsAsync(_db, _current, ct);
        if (!visible.Contains(a.Id)) return NotFound();

        // ── The append-only ledger, oldest first (running balance is derived exactly as the report does) ──
        var entries = await _db.Set<CustodyEntry>().AsNoTracking().Where(e => e.CustodyAssignmentId == id)
            .OrderBy(e => e.WhenUtc).ThenBy(e => e.Id).ToListAsync(ct);
        var typeById = entries.ToDictionary(e => e.Id, e => e.Type);
        decimal Dir(CustodyEntryType t) => t is CustodyEntryType.Assign or CustodyEntryType.TopUp or CustodyEntryType.Adjustment ? 1m : -1m;

        // ── Every expense with lines + receipt metadata ──
        var expenses = await _db.Set<CustodyExpense>().AsNoTracking().Where(e => e.CustodyAssignmentId == id)
            .Include(e => e.Category).Include(e => e.Vendor)
            .Include(e => e.Project).Include(e => e.CostCode).ThenInclude(c => c!.CostCenter)
            .Include(e => e.Lines).ThenInclude(l => l.Project)
            .Include(e => e.Lines).ThenInclude(l => l.CostCode).ThenInclude(c => c!.CostCenter)
            .Include(e => e.Lines).ThenInclude(l => l.BoqLine)
            .OrderBy(e => e.ExpenseDate).ThenBy(e => e.Id).ToListAsync(ct);
        var expIds = expenses.Select(e => e.Id).ToList();

        // Actor names + approval trail (engine decisions AND direct approvals both covered).
        var userIds = expenses.Where(e => e.CreatedById != null).Select(e => e.CreatedById!.Value).Distinct().ToList();
        var users = (await _db.Set<User>().AsNoTracking().Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName }).ToListAsync(ct)).ToDictionary(u => u.Id, u => u.FullName);
        var docApprovals = (await _db.Set<DocumentApproval>().AsNoTracking()
            .Where(d => d.EntityType == DocTypes.CustodyExpense && expIds.Contains(d.EntityId))
            .Include(d => d.ApprovedBy).ToListAsync(ct))
            .GroupBy(d => d.EntityId).ToDictionary(g => g.Key, g => g.OrderBy(x => x.ApprovedAtUtc).ToList());
        var requests = await _db.Set<ApprovalRequest>().AsNoTracking()
            .Where(r => r.EntityType == DocTypes.CustodyExpense && expIds.Contains(r.EntityId))
            .Include(r => r.SubmittedBy)
            .Include(r => r.Steps).ThenInclude(s => s.Decisions).ThenInclude(d => d.Decider)
            .ToListAsync(ct);
        var docs = (await _db.Set<Document>().AsNoTracking()
            .Where(d => d.EntityType == "CustodyExpense" && expIds.Contains(d.EntityId))
            .ToListAsync(ct)).GroupBy(d => d.EntityId).ToDictionary(g => g.Key, g => g.ToList());

        string Who(long? uid) => uid is { } u && users.TryGetValue(u, out var n) ? n : "—";
        var expDto = expenses.Select(e =>
        {
            var da = docApprovals.TryGetValue(e.Id, out var dv) ? dv : null;
            var req = requests.Where(r => r.EntityId == e.Id).OrderByDescending(r => r.Id).FirstOrDefault();
            var history = new List<object>();
            if (req is not null)
            {
                history.Add(new { action = "Submitted", by = req.SubmittedBy?.FullName ?? Who(e.CreatedById), atUtc = (DateTime?)req.CreatedAtUtc, comments = (string?)null });
                foreach (var s in req.Steps.OrderBy(s => s.StepNo))
                    foreach (var d in s.Decisions.OrderBy(d => d.DecidedAtUtc))
                        history.Add(new { action = d.Action.ToString(), by = d.Decider?.FullName ?? "—", atUtc = (DateTime?)d.DecidedAtUtc, comments = d.Comments });
            }
            if (da is not null)
                foreach (var d in da)
                    history.Add(new { action = "Approved", by = d.ApprovedBy?.FullName ?? "—", atUtc = (DateTime?)d.ApprovedAtUtc, comments = (string?)null });
            var approvedBy = da?.LastOrDefault()?.ApprovedBy?.FullName
                ?? requests.Where(r => r.EntityId == e.Id).SelectMany(r => r.Steps).SelectMany(s => s.Decisions)
                    .Where(d => d.Action == ApprovalAction.Approve).OrderByDescending(d => d.DecidedAtUtc).FirstOrDefault()?.Decider?.FullName;

            var lines = (e.Lines.Count > 0
                ? e.Lines.Select(l => new
                {
                    projectId = l.ProjectId, projectNo = l.Project?.ProjectNo, projectName = l.Project?.Name,
                    costCode = l.CostCode == null ? null : l.CostCode.Code + " · " + l.CostCode.Name,
                    costCenterId = l.CostCode?.CostCenterId, costCenter = l.CostCode?.CostCenter?.Name,
                    costType = l.CostType.ToString(), amount = l.Amount, description = l.Description,
                    boqLineId = l.BoqLineId, boqId = l.BoqLine?.BoqId, boqItem = l.BoqLine == null ? null : "#" + l.BoqLine.ItemNo + " " + l.BoqLine.Description,
                })
                : new[] { new
                {
                    projectId = e.ProjectId, projectNo = e.Project?.ProjectNo, projectName = e.Project?.Name,
                    costCode = e.CostCode == null ? null : e.CostCode.Code + " · " + e.CostCode.Name,
                    costCenterId = e.CostCode?.CostCenterId, costCenter = e.CostCode?.CostCenter?.Name,
                    costType = e.CostType.ToString(), amount = e.Amount, description = e.Description,
                    boqLineId = (long?)null, boqId = (long?)null, boqItem = (string?)null,
                } }.AsEnumerable()).ToList();

            return new
            {
                id = e.Id, expenseNo = e.ExpenseNo, date = e.ExpenseDate, description = e.Description,
                categoryId = e.CategoryId, category = e.Category?.Name, vendorId = e.VendorId, vendor = e.Vendor?.Name,
                amount = e.Amount, status = e.Status.ToString(), createdBy = Who(e.CreatedById), approvedBy,
                lines, history,
                documents = (docs.TryGetValue(e.Id, out var dl) ? dl : new()).Select(d => new { d.Id, d.DocNo, d.FileName }),
            };
        }).ToList();

        // ── Bank statement: ledger rows enriched with the expense/return they represent ──
        var expByIdForRef = expenses.ToDictionary(e => e.Id);
        decimal bal = 0;
        var statement = entries.Select(e =>
        {
            var dir = e.Type == CustodyEntryType.Reversal
                ? -(e.ReversesEntryId is { } rid && typeById.TryGetValue(rid, out var rt) ? Dir(rt) : 1m)
                : Dir(e.Type);
            var delta = dir * e.Amount;
            bal += delta;
            var exp = e.Type == CustodyEntryType.Expense && e.RefId is { } xid && expByIdForRef.TryGetValue(xid, out var xv) ? xv : null;
            return new
            {
                dateUtc = e.WhenUtc, type = e.Type.ToString(), note = e.Note,
                refNo = exp?.ExpenseNo, expenseId = exp?.Id, description = exp?.Description ?? e.Note,
                category = exp?.Category?.Name, vendor = exp?.Vendor?.Name,
                moneyIn = delta > 0 ? delta : (decimal?)null, moneyOut = delta < 0 ? -delta : (decimal?)null, balance = bal,
            };
        }).ToList();

        // ── Groupings over APPROVED spend lines only (pending money isn't "spent" yet) ──
        var approvedLines = expenses.Where(e => e.Status == DocumentStatus.Approved).SelectMany(e =>
            e.Lines.Count > 0
                ? e.Lines.Select(l => new { l.ProjectId, ProjectNo = l.Project?.ProjectNo, ProjectName = l.Project?.Name, CcId = l.CostCode?.CostCenterId, Cc = l.CostCode?.CostCenter?.Name, Cat = e.Category?.Name, CatId = e.CategoryId, BoqId = l.BoqLine?.BoqId, Boq = l.BoqLine == null ? null : "#" + l.BoqLine.ItemNo + " " + l.BoqLine.Description, l.Amount })
                : new[] { new { e.ProjectId, ProjectNo = e.Project?.ProjectNo, ProjectName = e.Project?.Name, CcId = e.CostCode?.CostCenterId, Cc = e.CostCode?.CostCenter?.Name, Cat = e.Category?.Name, CatId = e.CategoryId, BoqId = (long?)null, Boq = (string?)null, e.Amount } }.AsEnumerable()
        ).ToList();

        return Ok(new
        {
            header = new
            {
                id = a.Id, assignmentNo = a.AssignmentNo, status = a.Status.ToString(), purpose = a.Purpose,
                holder = a.Assignee?.FullName, holderId = a.AssigneeId, assigner = a.Assigner?.FullName,
                projectId = a.ProjectId, projectNo = a.Project?.ProjectNo, projectName = a.Project?.Name,
                scopeProjects = a.ScopeProjects.Select(sp => new { sp.ProjectId, sp.Project?.ProjectNo, sp.Project?.Name }),
                costCenter = a.CostCenter?.Name,
                initialAmount = entries.Where(e => e.Type == CustodyEntryType.Assign).Sum(e => e.Amount),
                topUps = entries.Where(e => e.Type == CustodyEntryType.TopUp).Sum(e => e.Amount),
                totalAvailable = a.AssignedAmount, spent = a.SpentAmount, returned = a.ReturnedAmount,
                subAssigned = a.SubAssignedAmount, remaining = a.AvailableAmount,
            },
            statement,
            expenses = expDto,
            byCostCenter = approvedLines.GroupBy(l => new { l.CcId, l.Cc }).Select(g => new { costCenterId = g.Key.CcId, costCenter = g.Key.Cc ?? "—", amount = g.Sum(x => x.Amount) }).OrderByDescending(x => x.amount),
            byProject = approvedLines.GroupBy(l => new { l.ProjectId, l.ProjectNo, l.ProjectName }).Select(g => new { projectId = g.Key.ProjectId, projectNo = g.Key.ProjectNo, name = g.Key.ProjectName, amount = g.Sum(x => x.Amount) }).OrderByDescending(x => x.amount),
            byCategory = approvedLines.GroupBy(l => new { l.CatId, l.Cat }).Select(g => new { categoryId = g.Key.CatId, category = g.Key.Cat ?? "—", amount = g.Sum(x => x.Amount) }).OrderByDescending(x => x.amount),
            byBoqItem = approvedLines.Where(l => l.BoqId != null).GroupBy(l => new { l.BoqId, l.Boq }).Select(g => new { boqId = g.Key.BoqId, boqItem = g.Key.Boq, amount = g.Sum(x => x.Amount) }).OrderByDescending(x => x.amount),
        });
    }
}

[ApiController]
[Route("api/v1/custody-expenses")]
public class CustodyExpensesController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _current;
    private readonly INumberGenerator _numbers;
    private readonly IApprovalEngine _approvals;
    private readonly IApprovalFinalizer _finalizer;
    private readonly IProjectScope _scope;
    public CustodyExpensesController(IAppDbContext db, ICurrentUser current, INumberGenerator numbers, IApprovalEngine approvals, IApprovalFinalizer finalizer, IProjectScope scope)
    { _db = db; _current = current; _numbers = numbers; _approvals = approvals; _finalizer = finalizer; _scope = scope; }

    // Lines (2026-07-08): one recording can SPLIT the spend across several projects and cost codes —
    // one approval, one atomic debit of the total, one CostEntry per line. Legacy single-value input
    // (header CostCodeId/Amount, no Lines) still works and stays line-less.
    public record ExpLine(long? ProjectId, long CostCodeId, CostType CostType, decimal Amount, string? Description, long? BoqLineId = null);
    public record ExpInput(long CustodyAssignmentId, long CostCodeId, CostType CostType, decimal Amount, DateTime ExpenseDate, string? Description, long? ProjectId = null, List<ExpLine>? Lines = null,
        long? CategoryId = null, long? VendorId = null, string? ClientRequestId = null);
    private sealed record ResolvedLine(long ProjectId, long CostCodeId, CostType CostType, decimal Amount, string? Description, long? BoqLineId = null);

    private IQueryable<CustodyExpense> Q() => _db.Set<CustodyExpense>()
        .Include(e => e.CustodyAssignment).ThenInclude(a => a!.Assignee).Include(e => e.Project).Include(e => e.CostCode)
        .Include(e => e.Lines).ThenInclude(l => l.Project).Include(e => e.Lines).ThenInclude(l => l.CostCode);

    private object Map(CustodyExpense e)
    {
        var lines = e.Lines.OrderBy(l => l.Id).Select(l => new
        {
            l.ProjectId, projectName = l.Project?.Name, projectNo = l.Project?.ProjectNo, l.CostCodeId,
            costCodeName = l.CostCode == null ? null : l.CostCode.Code + " · " + l.CostCode.Name,
            costType = l.CostType.ToString(), l.Amount, l.Description,
        }).ToList();
        var codeLabel = e.Lines.Count > 1
            ? $"{e.Lines.Count} lines · {e.Lines.Select(l => l.ProjectId).Distinct().Count()} project(s)"
            : e.CostCode == null ? null : e.CostCode.Code + " · " + e.CostCode.Name;
        return new
        {
            e.Id, expenseNo = e.ExpenseNo, e.CustodyAssignmentId, assignmentNo = e.CustodyAssignment?.AssignmentNo,
            holderName = e.CustodyAssignment?.Assignee?.FullName,
            e.ProjectId, projectName = e.Project?.Name, e.CostCodeId,
            costCodeName = codeLabel,
            costType = e.CostType.ToString(), e.Amount, e.ExpenseDate, e.Description, status = e.Status.ToString(),
            createdById = e.CreatedById, lines,
        };
    }

    /// <summary>Validates every line against the custody's SCOPE and resolves the concrete project each
    /// split belongs to. MEMBERSHIP RULE: a non-admin recorder may only book spend on projects THEY are
    /// assigned to (project team / PM) — holding a general custody is not a licence to spend anywhere.</summary>
    private async Task<(string? error, List<ResolvedLine> lines)> ValidateAsync(ExpInput i, CustodyAssignment a, CancellationToken ct)
    {
        var none = new List<ResolvedLine>();
        if (i.ExpenseDate.Date > DateTime.UtcNow.Date.AddDays(1)) return ("Expense date cannot be in the future", none);
        if (a.Status != CustodyAssignmentStatus.Active) return ($"This custody is {a.Status} — no new expenses", none);

        // Normalize: explicit lines win; otherwise the single header input is one line.
        var raw = i.Lines is { Count: > 0 }
            ? i.Lines.Select(l => (l.ProjectId, l.CostCodeId, l.CostType, l.Amount, l.Description, l.BoqLineId)).ToList()
            : new List<(long? ProjectId, long CostCodeId, CostType CostType, decimal Amount, string? Description, long? BoqLineId)> { (i.ProjectId, i.CostCodeId, i.CostType, i.Amount, (string?)null, (long?)null) };

        var scope = await _db.Set<CustodyAssignmentProject>().Where(sp => sp.CustodyAssignmentId == a.Id).Select(sp => sp.ProjectId).ToListAsync(ct);
        var isAdmin = CustodyAccess.IsCustodyAdmin(_current) || _scope.IsAdmin;
        var myProjects = isAdmin ? null : await _scope.VisibleProjectIdsAsync(ct);

        var resolved = new List<ResolvedLine>();
        foreach (var l in raw)
        {
            if (l.Amount <= 0) return ("Every line amount must be greater than zero", none);
            long pid;
            if (a.ProjectId is { } anchored)
            {
                if (l.ProjectId is { } chosen && chosen != anchored) return ("This custody is for one specific project — every line must be booked there", none);
                pid = anchored;
            }
            else
            {
                if (l.ProjectId is not { } chosen) return ("Pick the project on every line", none);
                if (scope.Count > 0 && !scope.Contains(chosen)) return ("A line's project is outside this custody's scope — the money was funded for specific projects", none);
                if (!await _db.Set<Project>().AnyAsync(p => p.Id == chosen, ct)) return ("Select a valid project on every line", none);
                pid = chosen;
            }
            if (myProjects is not null && !myProjects.Contains(pid))
                return ("You can only record custody expenses on projects you are assigned to — ask an administrator to add you to that project's team", none);
            var code = await _db.Set<CostCode>().FirstOrDefaultAsync(c => c.Id == l.CostCodeId, ct);
            if (code is null || code.ProjectId != pid) return ("Every line's cost code must belong to that line's project", none);
            if (a.CostCenterId != null && code.CostCenterId != null && code.CostCenterId != a.CostCenterId)
                return ("Pick cost codes inside the custody's cost center — the money was earmarked there", none);
            // Optional BOQ-item trace: the line may name the BOQ scope item this spend served.
            if (l.BoqLineId is { } bql && !await _db.Set<BoqLine>().AnyAsync(b => b.Id == bql, ct))
                return ("A line references a BOQ item that does not exist", none);
            resolved.Add(new ResolvedLine(pid, l.CostCodeId, l.CostType, l.Amount, l.Description?.Trim(), l.BoqLineId));
        }
        return (null, resolved);
    }

    [HttpGet, HasPermission("Custody.Read")]
    public async Task<IActionResult> List([FromQuery] long? assignmentId, [FromQuery] string? status, CancellationToken ct)
    {
        var visible = await CustodyAccess.VisibleIdsAsync(_db, _current, ct);
        var q = Q().AsNoTracking().Where(e => visible.Contains(e.CustodyAssignmentId));
        if (assignmentId.HasValue) q = q.Where(e => e.CustodyAssignmentId == assignmentId);
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<DocumentStatus>(status, out var st)) q = q.Where(e => e.Status == st);
        var rows = await q.OrderByDescending(e => e.Id).Take(200).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), total = rows.Count });
    }

    /// <summary>The HOLDER records what they spent (relationship-gated; admins may record on anyone's behalf).</summary>
    [HttpPost, HasPermission("Custody.Read")]
    public async Task<IActionResult> Create([FromBody] ExpInput i, CancellationToken ct)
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
        var a = await _db.Set<CustodyAssignment>().FirstOrDefaultAsync(x => x.Id == i.CustodyAssignmentId, ct);
        if (a is null) return NotFound();
        if (!CustodyAccess.IsCustodyAdmin(_current) && a.AssigneeId != (_current.UserId ?? 0)) return NotFound();
        var (err, lines) = await ValidateAsync(i, a, ct);
        if (err is not null) return BadRequest(new ProblemDetails { Title = err });
        var total = lines.Sum(l => l.Amount);
        if (total > a.AvailableAmount)
            return Conflict(new ProblemDetails { Title = $"Only {a.AvailableAmount:0.###} KD is available on {a.AssignmentNo} — the lines add up to {total:0.###}", Status = 409 });
        var e = new CustodyExpense
        {
            ExpenseNo = await _numbers.NextAsync("CUSTODYEXPENSE", null, ct),
            CustodyAssignmentId = a.Id, ProjectId = lines[0].ProjectId,
            CostCodeId = lines[0].CostCodeId, CostType = lines[0].CostType, Amount = total,
            ExpenseDate = i.ExpenseDate == default ? DateTime.UtcNow.Date : i.ExpenseDate,
            Description = i.Description?.Trim(), Status = DocumentStatus.Draft,
            CategoryId = i.CategoryId, VendorId = i.VendorId, ClientRequestId = reqId,
        };
        if (i.Lines is { Count: > 0 })
            foreach (var l in lines) e.Lines.Add(new CustodyExpenseLine { ProjectId = l.ProjectId, CostCodeId = l.CostCodeId, CostType = l.CostType, Amount = l.Amount, Description = l.Description, BoqLineId = l.BoqLineId });
        _db.Set<CustodyExpense>().Add(e);
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == e.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Custody.Read")]
    public async Task<IActionResult> Update(long id, [FromBody] ExpInput i, CancellationToken ct)
    {
        var e = await _db.Set<CustodyExpense>().Include(x => x.CustodyAssignment).Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (!CustodyAccess.IsCustodyAdmin(_current) && e.CustodyAssignment!.AssigneeId != (_current.UserId ?? 0)) return NotFound();
        if (e.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = "Only a draft can be edited" });
        var (err, lines) = await ValidateAsync(i, e.CustodyAssignment!, ct);
        if (err is not null) return BadRequest(new ProblemDetails { Title = err });
        if (e.Lines.Count > 0) { _db.Set<CustodyExpenseLine>().RemoveRange(e.Lines); e.Lines.Clear(); }
        if (i.Lines is { Count: > 0 })
            foreach (var l in lines) e.Lines.Add(new CustodyExpenseLine { ProjectId = l.ProjectId, CostCodeId = l.CostCodeId, CostType = l.CostType, Amount = l.Amount, Description = l.Description, BoqLineId = l.BoqLineId });
        e.ProjectId = lines[0].ProjectId; e.CostCodeId = lines[0].CostCodeId; e.CostType = lines[0].CostType; e.Amount = lines.Sum(l => l.Amount);
        e.ExpenseDate = i.ExpenseDate == default ? e.ExpenseDate : i.ExpenseDate; e.Description = i.Description?.Trim();
        e.CategoryId = i.CategoryId; e.VendorId = i.VendorId;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/submit"), HasPermission("Custody.Read")]
    public async Task<IActionResult> Submit(long id, CancellationToken ct)
    {
        var e = await _db.Set<CustodyExpense>().Include(x => x.CustodyAssignment).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (!CustodyAccess.IsCustodyAdmin(_current) && e.CustodyAssignment!.AssigneeId != (_current.UserId ?? 0)) return NotFound();
        if (e.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = $"Cannot submit a {e.Status} custody expense" });
        if (e.Amount > e.CustodyAssignment!.AvailableAmount)
            return Conflict(new ProblemDetails { Title = $"Only {e.CustodyAssignment.AvailableAmount:0.###} KD is available on the custody", Status = 409 });
        e.Status = DocumentStatus.Submitted;
        await _db.SaveChangesAsync(ct);
        await _approvals.RouteAsync(DocTypes.CustodyExpense, e.Id, e.ProjectId, e.Amount, _current.UserId ?? e.CreatedById ?? 0, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    /// <summary>Approve → BudgetGuard + ATOMIC custody debit + CostEntry (all inside the shared finalizer).</summary>
    [HttpPost("{id:long}/approve"), HasPermission("Custody.Approve")]
    public async Task<IActionResult> Approve(long id, CancellationToken ct)
    {
        var e = await _db.Set<CustodyExpense>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (e.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted custody expense can be approved" });
        var req = await _approvals.FindOpenAsync(DocTypes.CustodyExpense, id, ct);
        if (req is not null)
        {
            var r = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Approve, null, null, ct);
            if (!r.Success) return StatusCode(r.Status, new ProblemDetails { Title = r.Error, Status = r.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        if (Sod.BlocksSelfApproval(_current, e.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot approve a custody expense you recorded", Status = 403 });
        if (await _finalizer.PreApproveErrorAsync(DocTypes.CustodyExpense, id, _current.IsSuperAdmin, ct) is { } gateErr)
            return Conflict(new ProblemDetails { Title = gateErr, Status = 409 });
        await _finalizer.FinalizeAsync(DocTypes.CustodyExpense, id, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/reject"), HasPermission("Custody.Approve")]
    public async Task<IActionResult> Reject(long id, CancellationToken ct)
    {
        var e = await _db.Set<CustodyExpense>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (e.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted custody expense can be rejected" });
        var req = await _approvals.FindOpenAsync(DocTypes.CustodyExpense, id, ct);
        if (req is not null)
        {
            var r = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Reject, null, null, ct);
            if (!r.Success) return StatusCode(r.Status, new ProblemDetails { Title = r.Error, Status = r.Status });
        }
        else { e.Status = DocumentStatus.Rejected; await _db.SaveChangesAsync(ct); }
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    public record VoidInput(string? Reason);

    /// <summary>Void an APPROVED custody expense: reverse its actual out of the project ledger AND refund the custody
    /// balance — the correction path that was missing (a mistaken approval could previously never be undone).</summary>
    [HttpPost("{id:long}/void"), HasPermission("Custody.Approve")]
    public async Task<IActionResult> Void(long id, [FromBody] VoidInput i, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(i?.Reason)) return BadRequest(new ProblemDetails { Title = "A reason is required to void a financial document" });
        var e = await _db.Set<CustodyExpense>().Include(x => x.CustodyAssignment).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (!CustodyAccess.IsCustodyAdmin(_current) && e.CustodyAssignment!.AssignerId != (_current.UserId ?? 0)) return NotFound();
        if (e.Status != DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = $"Only an approved custody expense can be voided (this one is {e.Status}) — drafts can simply be deleted." });
        if (Sod.BlocksSelfApproval(_current, e.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot void a custody expense you recorded (segregation of duties)", Status = 403 });
        if (await CostReversal.AlreadyReversedAsync(_db, CostEntrySource.CustodyExpense, id, ct)) return BadRequest(new ProblemDetails { Title = "This custody expense has already been voided." });
        var a = e.CustodyAssignment!;
        // Reverse the actual + refund the balance in ONE transaction (mirrors the atomic debit on approval).
        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        await CostReversal.ReverseAsync(_db, CostEntrySource.CustodyExpense, id, $"Custody expense {e.ExpenseNo} voided: {i!.Reason!.Trim()}", ct);
        await _db.Set<CustodyAssignment>().Where(x => x.Id == a.Id && x.SpentAmount >= e.Amount)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.SpentAmount, x => x.SpentAmount - e.Amount), ct);
        // Append-only reversal ledger row, linked to the original Expense entry so balance-rebuild nets to zero.
        var origEntryId = await _db.Set<CustodyEntry>().Where(x => x.CustodyAssignmentId == a.Id && x.Type == CustodyEntryType.Expense && x.RefId == e.Id).Select(x => (long?)x.Id).FirstOrDefaultAsync(ct);
        _db.Set<CustodyEntry>().Add(new CustodyEntry { CustodyAssignmentId = a.Id, Type = CustodyEntryType.Reversal, Amount = e.Amount, RefId = e.Id, ActorId = _current.UserId, WhenUtc = DateTime.UtcNow, Note = $"Void: {i!.Reason!.Trim()}", ReversesEntryId = origEntryId });
        e.Status = DocumentStatus.Cancelled;   // the expense is now voided
        // Cancelled isn't one of the interceptor's notify statuses — tell the people affected explicitly:
        // the recorder (their approved expense was undone) and the holder (their balance changed back).
        foreach (var uid in new[] { e.CreatedById, (long?)a.AssigneeId }.Where(u => u is > 0 && u != _current.UserId).Select(u => u!.Value).Distinct())
            _db.Set<Notification>().Add(new Notification
            {
                UserId = uid, Title = "Custody expense voided",
                Body = $"{e.ExpenseNo}: the approved {e.Amount:0.###} KD expense was voided ({i!.Reason!.Trim()}) — the amount is back in custody {a.AssignmentNo}.",
                Link = $"#custody/{a.Id}", Type = NotificationType.Alert, EmailEligible = true, CreatedAtUtc = DateTime.UtcNow,
            });
        await _db.SaveChangesAsync(ct);
        // A refund can bring an Exhausted assignment back to Active.
        await _db.Set<CustodyAssignment>().Where(x => x.Id == a.Id && x.Status == CustodyAssignmentStatus.Exhausted).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, CustodyAssignmentStatus.Active), ct);
        await tx.CommitAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Custody.Read")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var e = await _db.Set<CustodyExpense>().Include(x => x.CustodyAssignment).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (!CustodyAccess.IsCustodyAdmin(_current) && e.CustodyAssignment!.AssigneeId != (_current.UserId ?? 0)) return NotFound();
        if (e.Status != DocumentStatus.Draft) return BadRequest(new ProblemDetails { Title = "Only a draft can be deleted" });
        _db.Set<CustodyExpense>().Remove(e);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/v1/custody-returns")]
public class CustodyReturnsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _current;
    private readonly INumberGenerator _numbers;
    public CustodyReturnsController(IAppDbContext db, ICurrentUser current, INumberGenerator numbers)
    { _db = db; _current = current; _numbers = numbers; }

    public record RetInput(long CustodyAssignmentId, decimal Amount, string? Note);

    private IQueryable<CustodyReturn> Q() => _db.Set<CustodyReturn>().Include(r => r.CustodyAssignment).ThenInclude(a => a!.Assignee);
    private object Map(CustodyReturn r) => new
    {
        r.Id, returnNo = r.ReturnNo, r.CustodyAssignmentId, assignmentNo = r.CustodyAssignment?.AssignmentNo,
        holderName = r.CustodyAssignment?.Assignee?.FullName, r.Amount, r.ReturnDate, r.Note, status = r.Status.ToString(),
        createdById = r.CreatedById,
    };

    [HttpGet, HasPermission("Custody.Read")]
    public async Task<IActionResult> List([FromQuery] long? assignmentId, CancellationToken ct)
    {
        var visible = await CustodyAccess.VisibleIdsAsync(_db, _current, ct);
        var q = Q().AsNoTracking().Where(r => visible.Contains(r.CustodyAssignmentId));
        if (assignmentId.HasValue) q = q.Where(r => r.CustodyAssignmentId == assignmentId);
        var rows = await q.OrderByDescending(r => r.Id).Take(200).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), total = rows.Count });
    }

    /// <summary>The HOLDER declares they are handing money back (maker); the funder confirms receipt (checker).</summary>
    [HttpPost, HasPermission("Custody.Read")]
    public async Task<IActionResult> Create([FromBody] RetInput i, CancellationToken ct)
    {
        var a = await _db.Set<CustodyAssignment>().FirstOrDefaultAsync(x => x.Id == i.CustodyAssignmentId, ct);
        if (a is null) return NotFound();
        if (!CustodyAccess.IsCustodyAdmin(_current) && a.AssigneeId != (_current.UserId ?? 0)) return NotFound();
        if (i.Amount <= 0) return BadRequest(new ProblemDetails { Title = "Amount must be greater than zero" });
        if (a.Status != CustodyAssignmentStatus.Active) return BadRequest(new ProblemDetails { Title = $"This custody is {a.Status}" });
        if (i.Amount > a.AvailableAmount) return Conflict(new ProblemDetails { Title = $"Only {a.AvailableAmount:0.###} KD is available to return", Status = 409 });
        var r = new CustodyReturn
        {
            ReturnNo = await _numbers.NextAsync("CUSTODYRETURN", null, ct),
            CustodyAssignmentId = a.Id, Amount = i.Amount, ReturnDate = DateTime.UtcNow.Date,
            Note = i.Note?.Trim(), Status = DocumentStatus.Submitted,                 // maker step done at creation
        };
        _db.Set<CustodyReturn>().Add(r);
        _db.Set<Notification>().Add(new Notification
        {
            UserId = a.AssignerId, Title = "Custody return to confirm",
            Body = $"{r.ReturnNo}: {i.Amount:0.###} KD is being returned on {a.AssignmentNo} — confirm you received it.",
            Link = $"#custody/{a.Id}", Type = NotificationType.Info, EmailEligible = true, CreatedAtUtc = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == r.Id, ct)));
    }

    /// <summary>The FUNDER (or Custody.Approve) confirms receipt → atomic balance move (+ parent refund on subs).</summary>
    [HttpPost("{id:long}/approve"), HasPermission("Custody.Read")]
    public async Task<IActionResult> Approve(long id, CancellationToken ct)
    {
        var r = await _db.Set<CustodyReturn>().Include(x => x.CustodyAssignment).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        var a = r.CustodyAssignment!;
        var mayConfirm = CustodyAccess.IsCustodyAdmin(_current) || _current.Permissions.Contains("Custody.Approve") || a.AssignerId == (_current.UserId ?? 0);
        if (!mayConfirm) return NotFound();
        if (r.Status != DocumentStatus.Submitted) return BadRequest(new ProblemDetails { Title = $"Cannot confirm a {r.Status} return" });
        if (Sod.BlocksSelfApproval(_current, r.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "The person who recorded the return cannot also confirm receiving it", Status = 403 });

        // ATOMIC: the custody gives the money back…
        var moved = await _db.Set<CustodyAssignment>()
            .Where(x => x.Id == a.Id && x.Status == CustodyAssignmentStatus.Active
                     && x.AssignedAmount - x.SubAssignedAmount - x.SpentAmount - x.ReturnedAmount >= r.Amount)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ReturnedAmount, x => x.ReturnedAmount + r.Amount), ct);
        if (moved == 0) return Conflict(new ProblemDetails { Title = "The custody no longer has that amount available — refresh and retry", Status = 409 });
        // …and on a sub-custody the parent's hand-down shrinks, restoring the parent's Available.
        if (a.ParentAssignmentId is { } pid)
        {
            await _db.Set<CustodyAssignment>().Where(x => x.Id == pid && x.SubAssignedAmount >= r.Amount)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.SubAssignedAmount, x => x.SubAssignedAmount - r.Amount), ct);
            // QA M-17: the parent's column moving is SubAssignedAmount DOWN — record a (partial) Reversal of the
            // original SubAssign row, not a Return (which would move ReturnedAmount when balances are rebuilt).
            var origSubAssign = await _db.Set<CustodyEntry>()
                .Where(e => e.CustodyAssignmentId == pid && e.Type == CustodyEntryType.SubAssign && e.RefId == a.Id)
                .OrderBy(e => e.Id).Select(e => (long?)e.Id).FirstOrDefaultAsync(ct);
            _db.Set<CustodyEntry>().Add(new CustodyEntry { CustodyAssignmentId = pid, Type = CustodyEntryType.Reversal, Amount = r.Amount, RefId = r.Id, ActorId = _current.UserId, WhenUtc = DateTime.UtcNow, Note = $"Returned up from {a.AssignmentNo}", ReversesEntryId = origSubAssign });
        }
        _db.Set<CustodyEntry>().Add(new CustodyEntry { CustodyAssignmentId = a.Id, Type = CustodyEntryType.Return, Amount = r.Amount, RefId = r.Id, ActorId = _current.UserId, WhenUtc = DateTime.UtcNow, Note = r.Note });
        r.Status = DocumentStatus.Approved;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/reject"), HasPermission("Custody.Read")]
    public async Task<IActionResult> Reject(long id, CancellationToken ct)
    {
        var r = await _db.Set<CustodyReturn>().Include(x => x.CustodyAssignment).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        var a = r.CustodyAssignment!;
        var mayConfirm = CustodyAccess.IsCustodyAdmin(_current) || _current.Permissions.Contains("Custody.Approve") || a.AssignerId == (_current.UserId ?? 0);
        if (!mayConfirm) return NotFound();
        if (r.Status != DocumentStatus.Submitted) return BadRequest(new ProblemDetails { Title = $"Cannot reject a {r.Status} return" });
        r.Status = DocumentStatus.Rejected;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }
}
