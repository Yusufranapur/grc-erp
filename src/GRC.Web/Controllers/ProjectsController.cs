using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

[ApiController]
[Route("api/v1/projects")]
public class ProjectsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _current;
    private readonly IProjectFinancials _fin;
    public ProjectsController(IAppDbContext db, ICurrentUser current, IProjectFinancials fin) { _db = db; _current = current; _fin = fin; }

    // ── Project-scoped visibility: non-admins only see projects they're assigned to (PM or member) ──
    private bool IsAdmin() => _current.IsSuperAdmin || _current.HasPermission("Projects.FullControl");
    private IQueryable<Project> Scoped(IQueryable<Project> query)
    {
        if (IsAdmin()) return query;
        var uid = _current.UserId;
        return query.Where(p => p.ProjectManagerId == uid || _db.Set<ProjectMember>().Any(m => m.ProjectId == p.Id && m.UserId == uid));
    }
    private async Task<bool> CanAccess(long projectId, CancellationToken ct)
    {
        if (IsAdmin()) return true;
        var uid = _current.UserId;
        return await _db.Set<Project>().AnyAsync(p => p.Id == projectId &&
            (p.ProjectManagerId == uid || _db.Set<ProjectMember>().Any(m => m.ProjectId == p.Id && m.UserId == uid)), ct);
    }

    public record ProjectDto(long Id, string ProjectNo, long ClientId, string? ClientName, string Name, string? Location, string? SiteAddress,
        string? ScopeOfWork, decimal ContractValue, decimal RevisedContractValue, decimal RetentionPct, decimal AdvancePct,
        DateTime? StartDate, DateTime? EndDate, ProjectStatus Status, long? ProjectManagerId, string? ProjectManagerName,
        decimal PhysicalProgressPct, decimal FinancialProgressPct, long? SourceQuotationId, CostControlMode CostControlMode);
    public record ProjectInput(string Name, string? Location, string? SiteAddress, string? ScopeOfWork, DateTime? StartDate, DateTime? EndDate,
        ProjectStatus Status, long? ProjectManagerId, decimal RetentionPct, decimal AdvancePct,
        CostControlMode CostControlMode = CostControlMode.Default);
    public record MemberDto(long Id, long UserId, string? UserName, ProjectRole RoleOnProject);
    public record MemberInput(long UserId, ProjectRole RoleOnProject);

    private IQueryable<Project> Q() => _db.Set<Project>().Include(p => p.Client).Include(p => p.ProjectManager);
    private static ProjectDto Map(Project p) => new(p.Id, p.ProjectNo, p.ClientId, p.Client?.Name, p.Name, p.Location, p.SiteAddress,
        p.ScopeOfWork, p.ContractValue, p.RevisedContractValue, p.RetentionPct, p.AdvancePct, p.StartDate, p.EndDate, p.Status,
        p.ProjectManagerId, p.ProjectManager?.FullName, p.PhysicalProgressPct, p.FinancialProgressPct, p.SourceQuotationId, p.CostControlMode);

    [HttpGet, HasPermission("Projects.Read")]
    public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] long? clientId, [FromQuery] string? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Scoped(Q().AsNoTracking());
        if (clientId.HasValue) query = query.Where(p => p.ClientId == clientId);
        if (Enum.TryParse<ProjectStatus>(status, true, out var st)) query = query.Where(p => p.Status == st); // dashboard drill-down: #projects?status=InProgress
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(p => p.ProjectNo.Contains(q) || p.Name.Contains(q));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(p => p.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpGet("{id:long}"), HasPermission("Projects.Read")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        if (!await CanAccess(id, ct)) return NotFound();
        var p = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return p is null ? NotFound() : Ok(Map(p));
    }

    // ── Project lifecycle state machine (Phase 5) ──
    // The generic edit may only walk VALID transitions. Closed goes exclusively through the Close action
    // (it runs the closeout-readiness checklist); Closed/Cancelled are terminal (read-only).
    private static readonly Dictionary<ProjectStatus, ProjectStatus[]> Transitions = new()
    {
        [ProjectStatus.Planning]   = new[] { ProjectStatus.Approved, ProjectStatus.InProgress, ProjectStatus.OnHold, ProjectStatus.Cancelled },
        [ProjectStatus.Approved]   = new[] { ProjectStatus.InProgress, ProjectStatus.OnHold, ProjectStatus.Cancelled },
        [ProjectStatus.InProgress] = new[] { ProjectStatus.OnHold, ProjectStatus.Completed, ProjectStatus.Cancelled },
        [ProjectStatus.OnHold]     = new[] { ProjectStatus.InProgress, ProjectStatus.Cancelled },
        [ProjectStatus.Completed]  = new[] { ProjectStatus.InProgress },  // reopen for late site work; Close via the Close action
        [ProjectStatus.Closed]     = Array.Empty<ProjectStatus>(),
        [ProjectStatus.Cancelled]  = Array.Empty<ProjectStatus>(),
    };

    [HttpPut("{id:long}"), HasPermission("Projects.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] ProjectInput input, CancellationToken ct)
    {
        if (!await CanAccess(id, ct)) return NotFound();
        var p = await _db.Set<Project>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        // Terminal states are read-only — a closed/cancelled project's record is a historical fact.
        if (p.Status is ProjectStatus.Closed or ProjectStatus.Cancelled)
            return BadRequest(new ProblemDetails { Title = $"A {p.Status} project is read-only — it can no longer be edited." });
        if (input.Status != p.Status)
        {
            if (input.Status == ProjectStatus.Closed)
                return BadRequest(new ProblemDetails { Title = "Use the Close action to close a project — closing runs the closeout-readiness checklist (billing, retention, custody…)." });
            var allowed = Transitions.GetValueOrDefault(p.Status) ?? Array.Empty<ProjectStatus>();
            if (!allowed.Contains(input.Status))
                return BadRequest(new ProblemDetails { Title = $"A {p.Status} project cannot move to {input.Status}. Allowed next steps: {(allowed.Length == 0 ? "none" : string.Join(", ", allowed))}." });
            if (input.Status == ProjectStatus.Cancelled)
            {
                // Cancelling kills the whole delivery — an administrator decision, and never while
                // entrusted custody money is still out in the field.
                if (!IsAdmin()) return StatusCode(403, new ProblemDetails { Title = "Cancelling a project needs an administrator", Status = 403 });
                var openCustody = await _db.Set<CustodyAssignment>().CountAsync(c =>
                    (c.ProjectId == id || c.ScopeProjects.Any(sp => sp.ProjectId == id))
                    && c.Status != CustodyAssignmentStatus.Settled && c.Status != CustodyAssignmentStatus.Cancelled, ct);
                if (openCustody > 0)
                    return BadRequest(new ProblemDetails { Title = $"Cannot cancel — {openCustody} custody assignment(s) on this project are still unsettled. Settle or cancel them first." });
            }
            if (input.Status is ProjectStatus.Completed or ProjectStatus.Cancelled) p.EndDate ??= DateTime.UtcNow;
        }
        // Cost-control mode is a CONTROL decision (Track disables the budget gate — a PM must not be able
        // to switch off their own project's controls). Admin-only change.
        if (input.CostControlMode != p.CostControlMode)
        {
            if (!IsAdmin()) return StatusCode(403, new ProblemDetails { Title = "Changing a project's cost-control mode needs an administrator", Status = 403 });
            p.CostControlMode = input.CostControlMode;
        }
        p.Name = input.Name.Trim(); p.Location = input.Location?.Trim(); p.SiteAddress = input.SiteAddress?.Trim(); p.ScopeOfWork = input.ScopeOfWork;
        p.StartDate = input.StartDate; p.EndDate = input.EndDate ?? p.EndDate; p.Status = input.Status;
        p.ProjectManagerId = input.ProjectManagerId; p.RetentionPct = input.RetentionPct; p.AdvancePct = input.AdvancePct;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    // ── Team ──
    [HttpGet("{id:long}/members"), HasPermission("Projects.Read")]
    public async Task<IActionResult> Members(long id, CancellationToken ct)
    {
        if (!await CanAccess(id, ct)) return NotFound();
        var data = await _db.Set<ProjectMember>().Include(m => m.User).Where(m => m.ProjectId == id)
            .Select(m => new MemberDto(m.Id, m.UserId, m.User!.FullName, m.RoleOnProject)).ToListAsync(ct);
        return Ok(new { data });
    }

    [HttpPost("{id:long}/members"), HasPermission("Projects.Edit")]
    public async Task<IActionResult> AddMember(long id, [FromBody] MemberInput input, CancellationToken ct)
    {
        if (!await CanAccess(id, ct)) return NotFound();
        if (await _db.Set<ProjectMember>().AnyAsync(m => m.ProjectId == id && m.UserId == input.UserId, ct))
            return Conflict(new ProblemDetails { Title = "That user is already on the team" });
        _db.Set<ProjectMember>().Add(new ProjectMember { ProjectId = id, UserId = input.UserId, RoleOnProject = input.RoleOnProject });
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpDelete("{id:long}/members/{memberId:long}"), HasPermission("Projects.Edit")]
    public async Task<IActionResult> RemoveMember(long id, long memberId, CancellationToken ct)
    {
        if (!await CanAccess(id, ct)) return NotFound();
        var m = await _db.Set<ProjectMember>().FirstOrDefaultAsync(x => x.Id == memberId && x.ProjectId == id, ct);
        if (m is null) return NotFound();
        _db.Set<ProjectMember>().Remove(m);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    // ── Financial summary (the spine roll-up) ──
    [HttpGet("{id:long}/financials"), HasPermission("Projects.Read")]
    public async Task<IActionResult> Financials(long id, CancellationToken ct)
    {
        if (!await CanAccess(id, ct)) return NotFound();
        var p = await _db.Set<Project>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();

        var budgetTotal = await BudgetTotal(id, ct);
        var committed = await Committed(id, ct);
        var actual = await Actual(id, ct);
        var eac = actual + committed + Math.Max(0, budgetTotal - committed - actual);
        var billed = await _db.Set<Invoice>().Where(i => i.ProjectId == id && i.Status == DocumentStatus.Approved).SumAsync(i => (decimal?)i.GrandTotal, ct) ?? 0;
        var received = await _db.Set<Payment>().Where(x => x.ProjectId == id).SumAsync(x => (decimal?)x.Amount, ct) ?? 0;
        var retention = await _db.Set<Invoice>().Where(i => i.ProjectId == id && i.Status == DocumentStatus.Approved).SumAsync(i => (decimal?)i.RetentionAmount, ct) ?? 0;
        var revised = p.RevisedContractValue == 0 ? p.ContractValue : p.RevisedContractValue;
        var profit = revised - eac;
        var pendingItems = await _fin.PendingExposureAsync(id, ct);

        return Ok(new
        {
            contractValue = p.ContractValue,
            revisedContractValue = revised,
            budgetTotal, committed, actual, eac,
            pendingExposure = pendingItems.Sum(i => i.Amount),
            pendingBreakdown = pendingItems.Select(i => new { kind = i.Kind, count = i.Count, amount = i.Amount }).ToList(),
            costToComplete = Math.Max(0, eac - actual),
            projectedProfit = profit,
            marginPct = revised > 0 ? Math.Round(profit / revised * 100, 2) : 0,
            // No budget / PO / actual cost booked yet → EAC is 0, which makes profit look like the full
            // contract value (a misleading "100% margin"). This flag lets the UI show "No cost data" instead.
            hasCostData = eac > 0,
            billed, received, outstanding = billed - received, retentionHeld = retention,
            physicalProgressPct = p.PhysicalProgressPct, financialProgressPct = p.FinancialProgressPct,
        });
    }

    // ── Related records (Deep Linking engine): everything connected to this project, each deep-linkable ──
    [HttpGet("{id:long}/related"), HasPermission("Projects.Read")]
    public async Task<IActionResult> Related(long id, CancellationToken ct)
    {
        if (!await CanAccess(id, ct)) return NotFound();
        var p = await _db.Set<Project>().AsNoTracking().Include(x => x.Client).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();

        // Sales-funnel chain behind the project (source quotation → BOQ → inquiry).
        object? quotation = null, boq = null, inquiry = null;
        if (p.SourceQuotationId is { } qid)
        {
            var q = await _db.Set<Quotation>().AsNoTracking().Where(x => x.Id == qid)
                .Select(x => new { x.Id, x.QuotationNo, x.BoqId }).FirstOrDefaultAsync(ct);
            if (q is not null)
            {
                quotation = new { id = q.Id, no = q.QuotationNo, slug = "quotations" };
                var b = await _db.Set<Boq>().AsNoTracking().Where(x => x.Id == q.BoqId)
                    .Select(x => new { x.Id, x.BoqNo, x.InquiryId }).FirstOrDefaultAsync(ct);
                if (b is not null)
                {
                    boq = new { id = b.Id, no = b.BoqNo, slug = "boq" };
                    var i = await _db.Set<Inquiry>().AsNoTracking().Where(x => x.Id == b.InquiryId)
                        .Select(x => new { x.Id, x.InquiryNo }).FirstOrDefaultAsync(ct);
                    if (i is not null) inquiry = new { id = i.Id, no = i.InquiryNo, slug = "inquiries" };
                }
            }
        }

        // Document groups — count + the latest few, every item deep-linkable via its slug.
        async Task<RelatedGroup> GroupAsync<T>(string label, string slug, IQueryable<T> q, System.Linq.Expressions.Expression<Func<T, RelatedItem>> sel) where T : class
            => new(label, slug, await q.CountAsync(ct), await q.OrderByDescending(x => EF.Property<long>(x, "Id")).Take(5).Select(sel).ToListAsync(ct));

        var groups = new List<RelatedGroup>
        {
            await GroupAsync("Purchase orders", "purchase-orders", _db.Set<PurchaseOrder>().AsNoTracking().Where(x => x.ProjectId == id), x => new RelatedItem(x.Id, x.PoNo)),
            await GroupAsync("Vendor invoices", "vendor-invoices", _db.Set<VendorInvoice>().AsNoTracking().Where(x => x.ProjectId == id), x => new RelatedItem(x.Id, x.VendorInvNo)),
            await GroupAsync("Expenses", "expenses", _db.Set<Expense>().AsNoTracking().Where(x => x.ProjectId == id), x => new RelatedItem(x.Id, x.ExpenseNo)),
            await GroupAsync("Client invoices", "invoices", _db.Set<Invoice>().AsNoTracking().Where(x => x.ProjectId == id), x => new RelatedItem(x.Id, x.InvoiceNo)),
            await GroupAsync("Client payments", "payments", _db.Set<Payment>().AsNoTracking().Where(x => x.ProjectId == id), x => new RelatedItem(x.Id, x.PaymentNo)),
            await GroupAsync("Change orders", "change-orders", _db.Set<ChangeOrder>().AsNoTracking().Where(x => x.ProjectId == id), x => new RelatedItem(x.Id, x.ChangeOrderNo)),
            await GroupAsync("Custody", "custody", _db.Set<CustodyAssignment>().AsNoTracking().Where(x => x.ProjectId == id || x.ScopeProjects.Any(sp => sp.ProjectId == id)), x => new RelatedItem(x.Id, x.AssignmentNo)),
        };

        return Ok(new
        {
            client = p.Client is null ? null : new { id = p.ClientId, no = p.Client.Name, slug = "clients" },
            quotation, boq, inquiry,
            groups = groups.Where(g => g.Count > 0).ToList(),
        });
    }
    private sealed record RelatedItem(long Id, string? No);
    private sealed record RelatedGroup(string Label, string Slug, int Count, List<RelatedItem> Items);

    // ── Cost ledger: per cost code × type → Budget · Committed · Actual · Remaining · EAC · Variance ──
    [HttpGet("{id:long}/cost-ledger"), HasPermission("Projects.Read")]
    public async Task<IActionResult> CostLedger(long id, CancellationToken ct)
    {
        if (!await CanAccess(id, ct)) return NotFound();
        var budget = await _db.Set<Budget>().Include(b => b.Lines).ThenInclude(l => l.CostCode)
            .AsNoTracking().Where(b => b.ProjectId == id && b.IsActive).OrderByDescending(b => b.Revision).FirstOrDefaultAsync(ct);

        var poLines = await _db.Set<PoLine>().Where(l => l.PurchaseOrder!.ProjectId == id && l.PurchaseOrder.Status == DocumentStatus.Approved)
            .GroupBy(l => new { l.CostCodeId, l.CostType }).Select(g => new { g.Key.CostCodeId, g.Key.CostType, Sum = g.Sum(x => x.Amount) }).ToListAsync(ct);
        var costEntries = await _db.Set<CostEntry>().Where(e => e.ProjectId == id && !e.IsReversal)
            .GroupBy(e => new { e.CostCodeId, e.CostType }).Select(g => new { g.Key.CostCodeId, g.Key.CostType, Sum = g.Sum(x => x.Amount) }).ToListAsync(ct);
        // Amounts already billed against a PO line — relieve them from the committed figure.
        var relief = await _db.Set<CostEntry>().Where(e => e.ProjectId == id && !e.IsReversal && e.PoLineId != null)
            .GroupBy(e => new { e.CostCodeId, e.CostType }).Select(g => new { g.Key.CostCodeId, g.Key.CostType, Sum = g.Sum(x => x.Amount) }).ToListAsync(ct);

        // Row universe = budget lines PLUS any (code, type) that has actuals/commitments without a budget
        // line — unbudgeted spend must be VISIBLE on the ledger (Procore model), not silently absent.
        var budgetLines = budget?.Lines ?? new List<BudgetLine>();
        var budgetKeys = budgetLines.Select(l => (l.CostCodeId, l.CostType)).ToHashSet();
        var extraKeys = costEntries.Select(x => (x.CostCodeId, x.CostType))
            .Concat(poLines.Select(x => (x.CostCodeId, x.CostType)))
            .Distinct().Where(k => !budgetKeys.Contains(k)).ToList();
        var extraCodeIds = extraKeys.Select(k => k.CostCodeId).Distinct().ToList();
        var extraCodeNames = await _db.Set<CostCode>().AsNoTracking().Where(c => extraCodeIds.Contains(c.Id))
            .Select(c => new { c.Id, Label = c.Code + " · " + c.Name }).ToDictionaryAsync(c => c.Id, c => c.Label, ct);

        object RowOf(long codeId, CostType ctype, decimal b, string label, bool unbudgeted)
        {
            var committedGross = poLines.Where(x => x.CostCodeId == codeId && x.CostType == ctype).Sum(x => x.Sum);
            var reliefAmt = relief.Where(x => x.CostCodeId == codeId && x.CostType == ctype).Sum(x => x.Sum);
            var committed = Math.Max(0, committedGross - reliefAmt);
            var actual = costEntries.Where(x => x.CostCodeId == codeId && x.CostType == ctype).Sum(x => x.Sum);
            var remaining = b - committed - actual;
            var eac = actual + committed + Math.Max(0, remaining);
            return new
            {
                costCodeId = codeId, costCode = label, costType = ctype.ToString(),
                budget = b, committed, actual, remaining, eac, variance = b - eac, unbudgeted,
            };
        }
        var rows = budgetLines
            .Select(l => RowOf(l.CostCodeId, l.CostType, l.RevisedAmount, l.CostCode == null ? "" : (l.CostCode.Code + " · " + l.CostCode.Name), false))
            .Concat(extraKeys.Select(k => RowOf(k.CostCodeId, k.CostType, 0, extraCodeNames.GetValueOrDefault(k.CostCodeId, $"cost code #{k.CostCodeId}"), true)))
            .Cast<dynamic>().ToList();

        return Ok(new { data = rows, totals = new { budget = rows.Sum(r => (decimal)r.budget), committed = rows.Sum(r => (decimal)r.committed), actual = rows.Sum(r => (decimal)r.actual), eac = rows.Sum(r => (decimal)r.eac), variance = rows.Sum(r => (decimal)r.variance) } });
    }

    // ── Live Budget / Committed / Actual / Remaining for a COST CODE (overspend visibility on entry).
    //    2026-07-08: aggregated across cost TYPES — the gate controls at summary level, so the hint must
    //    show the same figure the gate uses (a Material PO on a code budgeted as "Other" is fine). ──
    [HttpGet("{id:long}/budget-remaining"), HasPermission("Projects.Read")]
    public async Task<IActionResult> BudgetRemaining(long id, [FromQuery] long costCodeId, [FromQuery] CostType? costType, CancellationToken ct)
    {
        if (!await CanAccess(id, ct)) return NotFound();
        var budget = await _db.Set<BudgetLine>().Include(b => b.Budget)
            .Where(b => b.Budget!.ProjectId == id && b.Budget.IsActive && b.CostCodeId == costCodeId)
            .SumAsync(b => (decimal?)b.RevisedAmount, ct) ?? 0;
        var committedGross = await _db.Set<PoLine>().Where(l => l.PurchaseOrder!.ProjectId == id && l.PurchaseOrder.Status == DocumentStatus.Approved && l.CostCodeId == costCodeId).SumAsync(l => (decimal?)l.Amount, ct) ?? 0;
        var actual = await _db.Set<CostEntry>().Where(e => e.ProjectId == id && e.CostCodeId == costCodeId && !e.IsReversal).SumAsync(e => (decimal?)e.Amount, ct) ?? 0;
        var relief = await _db.Set<CostEntry>().Where(e => e.ProjectId == id && e.CostCodeId == costCodeId && !e.IsReversal && e.PoLineId != null).SumAsync(e => (decimal?)e.Amount, ct) ?? 0;
        var committed = Math.Max(0, committedGross - relief);
        return Ok(new { budget, committed, actual, remaining = budget - committed - actual });
    }

    // Spine helpers now delegate to the shared service so every screen reports identical figures.
    private Task<decimal> BudgetTotal(long id, CancellationToken ct) => _fin.BudgetTotalAsync(id, ct);
    private Task<decimal> Committed(long id, CancellationToken ct) => _fin.CommittedAsync(id, ct);
    private Task<decimal> Actual(long id, CancellationToken ct) => _fin.ActualAsync(id, ct);

    // ── S-curve + Earned Value (EVM) ──
    [HttpGet("{id:long}/s-curve"), HasPermission("Projects.Read")]
    public async Task<IActionResult> SCurve(long id, CancellationToken ct)
    {
        if (!await CanAccess(id, ct)) return NotFound();
        var p = await _db.Set<Project>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();

        // EVM needs a cost BASELINE (the budget). No contract-value fallback — that would size EV/EAC to
        // revenue and disagree with every budget-anchored figure on the other screens.
        var bac = await _fin.BudgetTotalAsync(id, ct);
        var hasBaseline = bac > 0;
        var ac = await _fin.ActualAsync(id, ct);
        var ev = bac * (p.PhysicalProgressPct / 100m);                  // earned value from physical progress

        decimal plannedPct = 0;
        if (p.StartDate is DateTime sd && p.EndDate is DateTime ed && ed > sd)
            plannedPct = (decimal)Math.Clamp((DateTime.UtcNow - sd).TotalDays / (ed - sd).TotalDays, 0, 1);
        var pv = bac * plannedPct;                                      // planned value from schedule elapsed
        // null CPI/SPI mean "no data yet" (AC=0 or PV=0) — distinct from genuine zero performance.
        decimal? cpi = ac > 0 ? Math.Round(ev / ac, 3) : (decimal?)null;
        decimal? spi = pv > 0 ? Math.Round(ev / pv, 3) : (decimal?)null;
        // CPI-based forecast; with no cost yet the neutral estimate is BAC (never BAC-EV).
        var eac = (cpi is decimal c && c > 0) ? bac / c : Math.Max(bac, ac);

        var costs = await _db.Set<CostEntry>().Where(e => e.ProjectId == id && !e.IsReversal).Select(e => new { e.EntryDate, e.Amount }).ToListAsync(ct);
        var invs = await _db.Set<Invoice>().Where(i => i.ProjectId == id && i.Status == DocumentStatus.Approved).Select(i => new { i.InvoiceDate, i.GrandTotal }).ToListAsync(ct);
        var pays = await _db.Set<Payment>().Where(x => x.ProjectId == id).Select(x => new { x.ReceivedDate, x.Amount }).ToListAsync(ct);

        static string M(DateTime d) => d.ToString("yyyy-MM");
        var months = costs.Select(c => M(c.EntryDate)).Concat(invs.Select(i => M(i.InvoiceDate))).Concat(pays.Select(x => M(x.ReceivedDate))).ToList();
        if (p.StartDate is DateTime s2 && p.EndDate is DateTime e2 && e2 >= s2)
            for (var d = new DateTime(s2.Year, s2.Month, 1); d <= e2; d = d.AddMonths(1)) months.Add(M(d));
        var ordered = months.Distinct().OrderBy(x => x).ToList();

        decimal ca = 0, cb = 0, cc = 0;
        var series = ordered.Select(m =>
        {
            ca += costs.Where(c => M(c.EntryDate) == m).Sum(c => c.Amount);
            cb += invs.Where(i => M(i.InvoiceDate) == m).Sum(i => i.GrandTotal);
            cc += pays.Where(x => M(x.ReceivedDate) == m).Sum(x => x.Amount);
            decimal? planned = null;
            if (p.StartDate is DateTime sd2 && p.EndDate is DateTime ed2 && ed2 > sd2)
            {
                var parts = m.Split('-');
                var monthEnd = new DateTime(int.Parse(parts[0]), int.Parse(parts[1]), 1).AddMonths(1).AddDays(-1);
                planned = bac * (decimal)Math.Clamp((monthEnd - sd2).TotalDays / (ed2 - sd2).TotalDays, 0, 1);
            }
            return new { period = m, plannedCum = planned, actualCum = ca, billedCum = cb, collectedCum = cc };
        }).ToList();

        return Ok(new
        {
            hasBaseline, bac, ev = Math.Round(ev, 3), pv = Math.Round(pv, 3), ac, percentComplete = p.PhysicalProgressPct,
            cpi, spi, cv = Math.Round(ev - ac, 3), sv = Math.Round(ev - pv, 3),
            // CPI-based forecast (distinct from the budget-anchored EAC on the hub/portfolio cards).
            eacForecast = Math.Round(eac, 3), etc = Math.Round(Math.Max(0, eac - ac), 3), vac = Math.Round(bac - eac, 3), series,
        });
    }

    // ── Closeout readiness (ONE definition shared by the checklist + the close gate so they can never drift) ──
    private async Task<(object[] checks, bool canClose)> ComputeReadinessAsync(long id, CancellationToken ct)
    {
        var netBilled = await _db.Set<Invoice>().Where(i => i.ProjectId == id && i.Status == DocumentStatus.Approved).SumAsync(i => (decimal?)i.NetPayable, ct) ?? 0;
        var outstanding = netBilled - await _fin.ReceivedAsync(id, ct);
        var retReleased = await _db.Set<RetentionRelease>().Where(r => r.ProjectId == id && r.Status == DocumentStatus.Approved).SumAsync(r => (decimal?)r.Amount, ct) ?? 0;
        var retOutstanding = await _fin.RetentionHeldAsync(id, ct) - retReleased;
        var advance = (await _db.Set<AdvancePayment>().Where(a => a.ProjectId == id && a.Status == DocumentStatus.Approved).Select(a => a.Amount - a.RecoveredToDate).ToListAsync(ct)).Sum();
        var openPunch = await _db.Set<PunchItem>().CountAsync(x => x.ProjectId == id && x.Status == PunchStatus.Open, ct);
        var openRfi = await _db.Set<Rfi>().CountAsync(r => r.ProjectId == id && r.Status != RfiStatus.Closed, ct);
        var budgetTotal = await _fin.BudgetTotalAsync(id, ct);
        var actual = await _fin.ActualAsync(id, ct);
        var overBudget = budgetTotal > 0 && actual > budgetTotal + 0.01m;
        // Phase 2: no project closes while entrusted money is still out there — every custody must be
        // Settled (fully accounted) or Cancelled first. Counts single-anchor AND multi-project-scoped
        // custody; a general custody (no project) never blocks a specific project's closure.
        var openCustody = await _db.Set<CustodyAssignment>().CountAsync(c =>
            (c.ProjectId == id || c.ScopeProjects.Any(sp => sp.ProjectId == id))
            && c.Status != CustodyAssignmentStatus.Settled && c.Status != CustodyAssignmentStatus.Cancelled, ct);
        var ok = new[] { outstanding <= 0.01m, retOutstanding <= 0.01m, advance <= 0.01m, openPunch == 0, openRfi == 0, !overBudget, openCustody == 0 };
        var checks = new object[]
        {
            new { key = "billing", label = "Client billing fully collected", ok = ok[0], detail = $"{outstanding:0.###} KD outstanding" },
            new { key = "retention", label = "Retention released", ok = ok[1], detail = $"{retOutstanding:0.###} KD held" },
            new { key = "advance", label = "Advance fully recovered", ok = ok[2], detail = $"{advance:0.###} KD outstanding" },
            new { key = "punch", label = "Punch list cleared", ok = ok[3], detail = $"{openPunch} open" },
            new { key = "rfi", label = "RFIs closed", ok = ok[4], detail = $"{openRfi} open" },
            new { key = "budget", label = "Within budget", ok = ok[5], detail = overBudget ? $"over by {actual - budgetTotal:0.###} KD" : "within budget" },
            new { key = "custody", label = "Custody settled", ok = ok[6], detail = $"{openCustody} unsettled" },
        };
        return (checks, ok.All(x => x));
    }

    [HttpGet("{id:long}/closeout-readiness"), HasPermission("Projects.Read")]
    public async Task<IActionResult> CloseoutReadiness(long id, CancellationToken ct)
    {
        if (!await CanAccess(id, ct)) return NotFound();
        var p = await _db.Set<Project>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        var (checks, canClose) = await ComputeReadinessAsync(id, ct);
        return Ok(new { projectId = p.Id, projectNo = p.ProjectNo, status = p.Status.ToString(), canClose, checks });
    }

    // ── Lifecycle transitions ──
    [HttpPost("{id:long}/complete"), HasPermission("Projects.Edit")]
    public async Task<IActionResult> Complete(long id, CancellationToken ct)
    {
        if (!await CanAccess(id, ct)) return NotFound();
        var p = await _db.Set<Project>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (p.Status is ProjectStatus.Closed or ProjectStatus.Cancelled) return BadRequest(new ProblemDetails { Title = $"Project is already {p.Status}" });
        // State machine: completion means work finished — the project must actually be running first.
        if (p.Status is not ProjectStatus.InProgress)
            return BadRequest(new ProblemDetails { Title = $"Only an InProgress project can be marked Completed (this one is {p.Status}) — start it first." });
        p.Status = ProjectStatus.Completed;
        p.EndDate ??= DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok(new { p.Id, status = p.Status.ToString() });
    }

    [HttpPost("{id:long}/close"), HasPermission("Projects.Approve")]
    public async Task<IActionResult> Close(long id, [FromQuery] bool force, CancellationToken ct)
    {
        if (!await CanAccess(id, ct)) return NotFound();
        var p = await _db.Set<Project>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (p.Status is ProjectStatus.Closed or ProjectStatus.Cancelled) return BadRequest(new ProblemDetails { Title = $"Project is already {p.Status}" });
        // State machine: closure is the FINANCIAL end of a project whose WORK already ended.
        if (p.Status is not ProjectStatus.Completed)
            return BadRequest(new ProblemDetails { Title = $"Only a Completed project can be closed (this one is {p.Status}) — mark it Completed first." });
        var (_, canClose) = await ComputeReadinessAsync(id, ct);   // same rule as the checklist (incl. over-budget)
        if (!canClose && !force) return BadRequest(new ProblemDetails { Title = "Not ready to close — clear the outstanding items first, or force-close." });
        if (!canClose && !IsAdmin()) return StatusCode(403, new ProblemDetails { Title = "Force-closing a project with open items needs an administrator", Status = 403 });

        p.Status = ProjectStatus.Closed;
        p.EndDate ??= DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok(new { p.Id, status = p.Status.ToString(), forced = !canClose });
    }
}
