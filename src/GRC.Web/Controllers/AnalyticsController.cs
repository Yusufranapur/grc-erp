using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// Company-wide analytics. Every figure is scoped to the projects the caller may see, so a
// project manager's portfolio only reflects their own jobs while an admin sees the whole company.
[ApiController]
[Route("api/v1/analytics")]
public class AnalyticsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _current;
    public AnalyticsController(IAppDbContext db, ICurrentUser current) { _db = db; _current = current; }

    private async Task<List<long>> VisibleProjectIdsAsync(CancellationToken ct)
    {
        var q = _db.Set<Project>().AsNoTracking().AsQueryable();
        if (!(_current.IsSuperAdmin || _current.HasPermission("Projects.FullControl")))
        {
            var uid = _current.UserId;
            q = q.Where(p => p.ProjectManagerId == uid || _db.Set<ProjectMember>().Any(m => m.ProjectId == p.Id && m.UserId == uid));
        }
        return await q.Select(p => p.Id).ToListAsync(ct);
    }

    /// <summary>Executive portfolio roll-up: KPIs, status mix, AR position, pending approvals, and a per-project table.</summary>
    [HttpGet("portfolio"), HasPermission("Reports.Read")]
    public async Task<IActionResult> Portfolio(CancellationToken ct)
    {
        var ids = await VisibleProjectIdsAsync(ct);
        var projects = await _db.Set<Project>().AsNoTracking().Where(p => ids.Contains(p.Id)).Include(p => p.Client).ToListAsync(ct);

        // Grouped one-shot aggregates (avoid N×6 per-project queries).
        var budgetByProj = (await _db.Set<BudgetLine>().Where(l => l.Budget!.IsActive && ids.Contains(l.Budget.ProjectId))
            .Select(l => new { l.Budget!.ProjectId, Amt = l.RevisedAmount }).ToListAsync(ct))
            .GroupBy(x => x.ProjectId).ToDictionary(g => g.Key, g => g.Sum(x => x.Amt));
        var actualByProj = (await _db.Set<CostEntry>().Where(e => ids.Contains(e.ProjectId) && !e.IsReversal).GroupBy(e => e.ProjectId).Select(g => new { ProjectId = g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).ToDictionary(x => x.ProjectId, x => x.Amt);
        var poByProj = (await _db.Set<PoLine>().Where(l => ids.Contains(l.PurchaseOrder!.ProjectId) && l.PurchaseOrder.Status == DocumentStatus.Approved).GroupBy(l => l.PurchaseOrder!.ProjectId).Select(g => new { ProjectId = g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).ToDictionary(x => x.ProjectId, x => x.Amt);
        var reliefByProj = (await _db.Set<CostEntry>().Where(e => ids.Contains(e.ProjectId) && !e.IsReversal && e.PoLineId != null).GroupBy(e => e.ProjectId).Select(g => new { ProjectId = g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).ToDictionary(x => x.ProjectId, x => x.Amt);
        var billedByProj = (await _db.Set<Invoice>().Where(i => ids.Contains(i.ProjectId) && i.Status == DocumentStatus.Approved).GroupBy(i => i.ProjectId).Select(g => new { ProjectId = g.Key, Amt = g.Sum(x => x.GrandTotal) }).ToListAsync(ct)).ToDictionary(x => x.ProjectId, x => x.Amt);
        // Net (collectible) billing for the AR position — GrandTotal less retention/advance, matching ar-aging.
        var netByProj = (await _db.Set<Invoice>().Where(i => ids.Contains(i.ProjectId) && i.Status == DocumentStatus.Approved).GroupBy(i => i.ProjectId).Select(g => new { ProjectId = g.Key, Amt = g.Sum(x => x.NetPayable) }).ToListAsync(ct)).ToDictionary(x => x.ProjectId, x => x.Amt);
        var recvByProj = (await _db.Set<Payment>().Where(x => ids.Contains(x.ProjectId) && x.Status == DocumentStatus.Approved).GroupBy(x => x.ProjectId).Select(g => new { ProjectId = g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).ToDictionary(x => x.ProjectId, x => x.Amt);

        decimal D(Dictionary<long, decimal> m, long k) => m.TryGetValue(k, out var v) ? v : 0;
        var rows = projects.Select(p =>
        {
            var revised = p.RevisedContractValue == 0 ? p.ContractValue : p.RevisedContractValue;
            var budget = D(budgetByProj, p.Id);
            var actual = D(actualByProj, p.Id);
            var committed = Math.Max(0, D(poByProj, p.Id) - D(reliefByProj, p.Id));
            var eac = actual + committed + Math.Max(0, budget - committed - actual);
            return new
            {
                id = p.Id, projectNo = p.ProjectNo, name = p.Name, clientName = p.Client?.Name, status = p.Status.ToString(),
                contractValue = revised, budget, committed, actual, eac, margin = revised - eac,
                marginPct = revised > 0 ? Math.Round((revised - eac) / revised * 100, 1) : 0,
                // eac = 0 → no cost side entered yet; margin would read a misleading 100%. UI shows "No cost data".
                hasCostData = eac > 0,
                billed = D(billedByProj, p.Id), netBilled = D(netByProj, p.Id), received = D(recvByProj, p.Id),
                physicalProgressPct = p.PhysicalProgressPct,
            };
        }).OrderByDescending(r => r.contractValue).ToList();

        // Scope the pending-approval KPI to the caller's visible projects (project-less requests still count),
        // so a scoped PM doesn't see the company-wide total.
        var pendingApprovals = await _db.Set<ApprovalRequest>()
            .CountAsync(r => r.Status == ApprovalRequestStatus.Pending && (r.ProjectId == null || ids.Contains(r.ProjectId.Value)), ct);
        var statusMix = projects.GroupBy(p => p.Status.ToString()).Select(g => new { status = g.Key, count = g.Count() }).ToList();

        return Ok(new
        {
            projectCount = projects.Count,
            activeCount = projects.Count(p => p.Status is ProjectStatus.InProgress or ProjectStatus.Approved),
            totalContractValue = rows.Sum(r => r.contractValue),
            totalBudget = rows.Sum(r => r.budget),
            totalCommitted = rows.Sum(r => r.committed),
            totalActual = rows.Sum(r => r.actual),
            totalEac = rows.Sum(r => r.eac),
            projectedMargin = rows.Sum(r => r.margin),
            totalBilled = rows.Sum(r => r.billed),
            totalReceived = rows.Sum(r => r.received),
            totalOutstanding = rows.Sum(r => Math.Max(0, r.netBilled - r.received)),   // collectible AR (net of retention/advance)
            pendingApprovals, statusMix, projects = rows,
        });
    }

    /// <summary>Projects at risk: pending exposure + EVM burn-vs-progress (CPI/EAC) + budget flags,
    /// scoped to the caller's visible projects. Drives the Executive Dashboard widget.</summary>
    [HttpGet("projects-at-risk"), HasPermission("Reports.Read")]
    public async Task<IActionResult> ProjectsAtRisk([FromServices] ICostRiskAnalyzer risk, CancellationToken ct)
    {
        var ids = await VisibleProjectIdsAsync(ct);
        var (rows, warnPct, cpiThreshold) = await risk.AnalyzeAsync(ids, onlyFlagged: true, ct);
        return Ok(new { warnPct, cpiThreshold, count = rows.Count, projects = rows });
    }

    /// <summary>Super Admin: run the burn-vs-progress alert scan on demand (it also runs automatically every 6 hours).</summary>
    [HttpPost("run-cost-risk-scan")]
    public async Task<IActionResult> RunCostRiskScan([FromServices] ICostRiskAnalyzer risk, CancellationToken ct)
    {
        if (!_current.IsSuperAdmin) return StatusCode(403, new ProblemDetails { Title = "Only a Super Admin can run the cost-risk scan", Status = 403 });
        var n = await risk.RunAlertScanAsync(ct);
        return Ok(new { alerted = n });
    }

    /// <summary>Accounts-receivable aging: per-invoice amount due (NetPayable − payments) bucketed by invoice age.</summary>
    [HttpGet("ar-aging"), HasPermission("Reports.Read")]
    public async Task<IActionResult> ArAging(CancellationToken ct)
    {
        var ids = await VisibleProjectIdsAsync(ct);
        var invoices = await _db.Set<Invoice>().AsNoTracking().Where(i => ids.Contains(i.ProjectId) && i.Status == DocumentStatus.Approved)
            .Select(i => new { i.Id, i.NetPayable, i.InvoiceDate }).ToListAsync(ct);
        var paid = (await _db.Set<Payment>().AsNoTracking().Where(x => ids.Contains(x.ProjectId) && x.Status == DocumentStatus.Approved).GroupBy(x => x.InvoiceId).Select(g => new { g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).ToDictionary(x => x.Key, x => x.Amt);
        return Ok(Bucketize(invoices.Select(i => (i.NetPayable - (paid.TryGetValue(i.Id, out var pp) ? pp : 0), i.InvoiceDate))));
    }

    /// <summary>Accounts-payable aging: per vendor-invoice amount owed (Total − payments) bucketed by invoice age.</summary>
    [HttpGet("ap-aging"), HasPermission("Reports.Read")]
    public async Task<IActionResult> ApAging(CancellationToken ct)
    {
        var ids = await VisibleProjectIdsAsync(ct);
        var invoices = await _db.Set<VendorInvoice>().AsNoTracking().Where(i => ids.Contains(i.ProjectId) && i.Status == DocumentStatus.Approved)
            .Select(i => new { i.Id, i.Total, i.InvoiceDate }).ToListAsync(ct);
        var paid = (await _db.Set<VendorPayment>().AsNoTracking().Where(vp => ids.Contains(vp.VendorInvoice!.ProjectId) && vp.Status == DocumentStatus.Approved).GroupBy(vp => vp.VendorInvoiceId).Select(g => new { g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).ToDictionary(x => x.Key, x => x.Amt);
        return Ok(Bucketize(invoices.Select(i => (i.Total - (paid.TryGetValue(i.Id, out var pp) ? pp : 0), i.InvoiceDate))));
    }

    private static object Bucketize(IEnumerable<(decimal outstanding, DateTime date)> items)
    {
        var now = DateTime.UtcNow;
        decimal b0 = 0, b1 = 0, b2 = 0, b3 = 0;
        foreach (var (outstanding, date) in items)
        {
            if (outstanding <= 0.01m) continue;
            var age = (now - date).TotalDays;
            if (age <= 30) b0 += outstanding; else if (age <= 60) b1 += outstanding; else if (age <= 90) b2 += outstanding; else b3 += outstanding;
        }
        return new { current = b0, d31to60 = b1, d61to90 = b2, over90 = b3, total = b0 + b1 + b2 + b3 };
    }

    /// <summary>Monthly cash view: billed vs collected (inflow) vs vendor payments (outflow), with running net.</summary>
    [HttpGet("cash-flow"), HasPermission("Reports.Read")]
    public async Task<IActionResult> CashFlow(CancellationToken ct)
    {
        var ids = await VisibleProjectIdsAsync(ct);
        // Net (collectible) invoicing so billed and collected sit on the same basis.
        var billed = await _db.Set<Invoice>().AsNoTracking().Where(i => ids.Contains(i.ProjectId) && i.Status == DocumentStatus.Approved).Select(i => new { i.InvoiceDate, Amt = i.NetPayable }).ToListAsync(ct);
        var collected = await _db.Set<Payment>().AsNoTracking().Where(x => ids.Contains(x.ProjectId) && x.Status == DocumentStatus.Approved).Select(x => new { x.ReceivedDate, x.Amount }).ToListAsync(ct);
        var outflow = await _db.Set<VendorPayment>().AsNoTracking().Where(vp => ids.Contains(vp.VendorInvoice!.ProjectId) && vp.Status == DocumentStatus.Approved).Select(vp => new { vp.PaidDate, vp.Amount }).ToListAsync(ct);

        // QA P-9: single pass per list — pre-group into month buckets instead of re-scanning (and re-formatting)
        // every row for every month (was O(months × rows) with a ToString per comparison).
        static string M(DateTime d) => d.ToString("yyyy-MM");
        var biByM = billed.GroupBy(x => M(x.InvoiceDate)).ToDictionary(g => g.Key, g => g.Sum(x => x.Amt));
        var coByM = collected.GroupBy(x => M(x.ReceivedDate)).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));
        var ouByM = outflow.GroupBy(x => M(x.PaidDate)).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));
        var months = biByM.Keys.Concat(coByM.Keys).Concat(ouByM.Keys).Distinct().OrderBy(x => x).ToList();
        decimal net = 0;
        var series = months.Select(m =>
        {
            var bi = biByM.TryGetValue(m, out var b) ? b : 0;
            var co = coByM.TryGetValue(m, out var c) ? c : 0;
            var ou = ouByM.TryGetValue(m, out var o) ? o : 0;
            net += co - ou;
            return new { period = m, billed = bi, collected = co, outflow = ou, netCumulative = net };
        }).ToList();
        return Ok(new { data = series });
    }

    // ───────────────────────── Finance dashboard ─────────────────────────
    [HttpGet("finance"), HasPermission("Reports.Read")]
    public async Task<IActionResult> Finance(CancellationToken ct)
    {
        var ids = await VisibleProjectIdsAsync(ct);
        var invoices = await _db.Set<Invoice>().AsNoTracking().Where(i => ids.Contains(i.ProjectId) && i.Status == DocumentStatus.Approved)
            .Select(i => new { i.Id, i.ClientId, i.GrandTotal, i.NetPayable, i.RetentionAmount, i.InvoiceDate }).ToListAsync(ct);
        var paidByInv = (await _db.Set<Payment>().AsNoTracking().Where(p => ids.Contains(p.ProjectId) && p.Status == DocumentStatus.Approved).GroupBy(p => p.InvoiceId).Select(g => new { g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).ToDictionary(x => x.Key, x => x.Amt);
        decimal Paid(long id) => paidByInv.TryGetValue(id, out var v) ? v : 0;

        var vinv = await _db.Set<VendorInvoice>().AsNoTracking().Where(v => ids.Contains(v.ProjectId) && v.Status == DocumentStatus.Approved).Select(v => new { v.Id, v.Total, v.InvoiceDate }).ToListAsync(ct);
        var vpaidByInv = (await _db.Set<VendorPayment>().AsNoTracking().Where(vp => ids.Contains(vp.VendorInvoice!.ProjectId) && vp.Status == DocumentStatus.Approved).GroupBy(vp => vp.VendorInvoiceId).Select(g => new { g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).ToDictionary(x => x.Key, x => x.Amt);
        decimal VPaid(long id) => vpaidByInv.TryGetValue(id, out var v) ? v : 0;

        var retentionReleased = await _db.Set<RetentionRelease>().Where(r => ids.Contains(r.ProjectId) && r.Status == DocumentStatus.Approved).SumAsync(r => (decimal?)r.Amount, ct) ?? 0;
        var advanceOutstanding = (await _db.Set<AdvancePayment>().Where(a => ids.Contains(a.ProjectId) && a.Status == DocumentStatus.Approved).Select(a => a.Amount - a.RecoveredToDate).ToListAsync(ct)).Sum();
        var invMix = await _db.Set<Invoice>().AsNoTracking().Where(i => ids.Contains(i.ProjectId)).GroupBy(i => i.Status).Select(g => new { status = g.Key.ToString(), count = g.Count(), value = g.Sum(x => x.GrandTotal) }).ToListAsync(ct);

        var debt = invoices.GroupBy(i => i.ClientId).Select(g => new { clientId = g.Key, outstanding = g.Sum(i => Math.Max(0, i.NetPayable - Paid(i.Id))) }).Where(x => x.outstanding > 0.01m).OrderByDescending(x => x.outstanding).Take(5).ToList();
        var debtIds = debt.Select(d => d.clientId).ToList();
        var clientNames = await _db.Set<Client>().AsNoTracking().Where(c => debtIds.Contains(c.Id)).Select(c => new { c.Id, c.Name }).ToListAsync(ct);

        // ── Custody snapshot (mini bank-account roll-up) — scoped exactly like the custody module itself ──
        var custodyIds = await CustodyAccess.VisibleIdsAsync(_db, _current, ct);
        var custody = await _db.Set<CustodyAssignment>().AsNoTracking()
            .Where(a => custodyIds.Contains(a.Id) && a.Status != CustodyAssignmentStatus.Cancelled)
            .Select(a => new { a.ParentAssignmentId, a.Status, a.AssignedAmount, a.SpentAmount, a.ReturnedAmount, a.AvailableAmount, Holder = a.Assignee!.FullName })
            .ToListAsync(ct);
        // Issued/returned counted at ROOT only (treasury boundary) — a sub-assignment re-counts money already issued.
        var roots = custody.Where(a => a.ParentAssignmentId == null).ToList();
        var pendingExp = await _db.Set<CustodyExpense>().AsNoTracking()
            .Where(e => custodyIds.Contains(e.CustodyAssignmentId) && (e.Status == DocumentStatus.Submitted || e.Status == DocumentStatus.UnderReview))
            .Select(e => e.Amount).ToListAsync(ct);
        var appExp = _db.Set<CustodyExpense>().AsNoTracking().Where(e => custodyIds.Contains(e.CustodyAssignmentId) && e.Status == DocumentStatus.Approved);
        var cuLines = await appExp.SelectMany(e => e.Lines.Select(l => new { No = l.Project!.ProjectNo, l.Project.Name, l.Amount })).ToListAsync(ct);
        var cuHeads = await appExp.Where(e => !e.Lines.Any()).Select(e => new { No = e.Project!.ProjectNo, e.Project.Name, e.Amount }).ToListAsync(ct);
        var cuByProject = cuLines.Concat(cuHeads).GroupBy(x => new { x.No, x.Name })
            .Select(g => new { projectNo = g.Key.No, name = g.Key.Name, spend = g.Sum(x => x.Amount) })
            .OrderByDescending(x => x.spend).Take(5).ToList();
        var topHolders = custody.Where(a => a.Status is CustodyAssignmentStatus.Active or CustodyAssignmentStatus.Suspended)
            .GroupBy(a => a.Holder)
            .Select(g => new { name = g.Key, available = g.Sum(x => x.AvailableAmount), spent = g.Sum(x => x.SpentAmount) })
            .OrderByDescending(x => x.available).Take(5).ToList();

        return Ok(new
        {
            billed = invoices.Sum(i => i.GrandTotal),
            collected = paidByInv.Values.Sum(),
            outstanding = invoices.Sum(i => Math.Max(0, i.NetPayable - Paid(i.Id))),
            retentionHeld = invoices.Sum(i => i.RetentionAmount) - retentionReleased,
            advanceOutstanding,
            apOutstanding = vinv.Sum(v => Math.Max(0, v.Total - VPaid(v.Id))),
            netCashPosition = paidByInv.Values.Sum() - vpaidByInv.Values.Sum(),
            invoiceMix = invMix,
            topDebtors = debt.Select(d => new { name = clientNames.FirstOrDefault(c => c.Id == d.clientId)?.Name ?? "—", d.outstanding }),
            arAging = Bucketize(invoices.Select(i => (i.NetPayable - Paid(i.Id), i.InvoiceDate))),
            apAging = Bucketize(vinv.Select(v => (v.Total - VPaid(v.Id), v.InvoiceDate))),
            custody = new
            {
                issued = roots.Sum(a => a.AssignedAmount),
                spent = custody.Sum(a => a.SpentAmount),                 // spending happens at every node of the chain
                remaining = custody.Sum(a => a.AvailableAmount),          // cash physically in holders' hands right now
                returned = roots.Sum(a => a.ReturnedAmount),
                activeCount = custody.Count(a => a.Status is CustodyAssignmentStatus.Active or CustodyAssignmentStatus.Suspended),
                pendingCount = pendingExp.Count,
                pendingAmount = pendingExp.Sum(),
                topHolders,
                byProject = cuByProject,
            },
        });
    }

    // ───────────────────────── Procurement dashboard ─────────────────────────
    [HttpGet("procurement"), HasPermission("Reports.Read")]
    public async Task<IActionResult> Procurement(CancellationToken ct)
    {
        var ids = await VisibleProjectIdsAsync(ct);
        var pos = await _db.Set<PurchaseOrder>().AsNoTracking().Where(p => ids.Contains(p.ProjectId)).Select(p => new { p.Status, p.Total, p.VendorId }).ToListAsync(ct);
        var vinv = await _db.Set<VendorInvoice>().AsNoTracking().Where(v => ids.Contains(v.ProjectId) && v.Status == DocumentStatus.Approved).Select(v => new { v.Id, v.Total, v.VendorId }).ToListAsync(ct);
        var vpaid = (await _db.Set<VendorPayment>().AsNoTracking().Where(vp => ids.Contains(vp.VendorInvoice!.ProjectId) && vp.Status == DocumentStatus.Approved).GroupBy(vp => vp.VendorInvoiceId).Select(g => new { g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).ToDictionary(x => x.Key, x => x.Amt);
        decimal VPaid(long id) => vpaid.TryGetValue(id, out var v) ? v : 0;

        var spend = vinv.GroupBy(v => v.VendorId).Select(g => new { vendorId = g.Key, spend = g.Sum(v => v.Total) }).OrderByDescending(x => x.spend).Take(5).ToList();
        var spendIds = spend.Select(s => s.vendorId).ToList();
        var vendorNames = await _db.Set<Vendor>().AsNoTracking().Where(v => spendIds.Contains(v.Id)).Select(v => new { v.Id, v.Name }).ToListAsync(ct);

        // ── RFQ sourcing cockpit (Phase 3): pipeline counts, response rate, cycle time, savings, aging ──
        var rfqs = await _db.Set<Rfq>().AsNoTracking().Where(r => r.ProjectId == null || ids.Contains(r.ProjectId.Value))
            .Select(r => new { r.Id, r.Status, r.CreatedAtUtc, r.UpdatedAtUtc,
                QuoteCount = r.Quotations.Count, VendorCount = r.Vendors.Count,
                Estimate = r.Lines.Sum(l => (decimal?)(l.Quantity * (l.EstimatedUnitCost ?? 0))) ?? 0 })
            .ToListAsync(ct);
        var rfqIds = rfqs.Select(r => r.Id).ToList();
        var rvs = await _db.Set<RfqVendor>().AsNoTracking().Where(v => rfqIds.Contains(v.RfqId) && v.Sent)
            .Select(v => new { v.RfqId, v.Responded, v.SentAtUtc, v.RespondedAtUtc }).ToListAsync(ct);
        // Realised savings = Σ (scope estimate − winning landed bid) over awarded RFQs that HAVE an estimate.
        var wins = await _db.Set<VendorQuotation>().AsNoTracking()
            .Where(q => rfqIds.Contains(q.RfqId) && q.Status == DocumentStatus.Approved && q.Rfq!.Status == DocumentStatus.Approved)
            .Select(q => new { q.RfqId, Awarded = q.GrandTotal > 0 ? q.GrandTotal : q.Total }).ToListAsync(ct);
        var savings = wins.Join(rfqs.Where(r => r.Estimate > 0), w => w.RfqId, r => r.Id, (w, r) => r.Estimate - w.Awarded).Sum();
        // Cycle time = first issue → award (UpdatedAtUtc of the approved RFQ ≈ the award finalization moment).
        var firstSent = rvs.Where(v => v.SentAtUtc.HasValue).GroupBy(v => v.RfqId).ToDictionary(g => g.Key, g => g.Min(v => v.SentAtUtc!.Value));
        var cycles = rfqs.Where(r => r.Status == DocumentStatus.Approved && r.UpdatedAtUtc.HasValue && firstSent.ContainsKey(r.Id))
            .Select(r => (r.UpdatedAtUtc!.Value - firstSent[r.Id]).TotalDays).Where(d => d >= 0).ToList();
        var now = DateTime.UtcNow;
        var openRfqs = rfqs.Where(r => r.Status is DocumentStatus.Draft or DocumentStatus.Submitted or DocumentStatus.Returned or DocumentStatus.UnderReview).ToList();
        int[] AgeBuckets() { var b = new int[4]; foreach (var r in openRfqs) { var d = (now - r.CreatedAtUtc).TotalDays; b[d <= 7 ? 0 : d <= 14 ? 1 : d <= 30 ? 2 : 3]++; } return b; }
        var aging = AgeBuckets();

        return Ok(new
        {
            rfq = new
            {
                open = openRfqs.Count,
                awaitingResponses = rfqs.Count(r => r.Status == DocumentStatus.Submitted && r.QuoteCount < r.VendorCount && r.QuoteCount == 0),
                awaitingEvaluation = rfqs.Count(r => r.Status == DocumentStatus.Submitted && r.QuoteCount > 0),
                awarded = rfqs.Count(r => r.Status == DocumentStatus.Approved),
                responseRatePct = rvs.Count > 0 ? Math.Round(rvs.Count(v => v.Responded) * 100.0 / rvs.Count, 1) : 0,
                avgCycleDays = cycles.Count > 0 ? Math.Round(cycles.Average(), 1) : 0,
                savings,
                aging = new { w1 = aging[0], w2 = aging[1], m1 = aging[2], older = aging[3] },
            },
            committed = pos.Where(p => p.Status == DocumentStatus.Approved).Sum(p => p.Total),
            poCount = pos.Count,
            vendorInvoiceTotal = vinv.Sum(v => v.Total),
            apOutstanding = vinv.Sum(v => Math.Max(0, v.Total - VPaid(v.Id))),
            grnCount = await _db.Set<GoodsReceipt>().CountAsync(g => ids.Contains(g.ProjectId), ct),
            mrCount = await _db.Set<MaterialRequest>().CountAsync(m => ids.Contains(m.ProjectId), ct),
            poByStatus = pos.GroupBy(p => p.Status).Select(g => new { status = g.Key.ToString(), count = g.Count(), value = g.Sum(x => x.Total) }),
            topVendors = spend.Select(s => new { name = vendorNames.FirstOrDefault(v => v.Id == s.vendorId)?.Name ?? "—", s.spend }),
        });
    }

    // ───────────────────────── Equipment dashboard ─────────────────────────
    [HttpGet("equipment"), HasPermission("Reports.Read")]
    public async Task<IActionResult> Equipment(CancellationToken ct)
    {
        var ids = await VisibleProjectIdsAsync(ct);
        var isAdmin = _current.IsSuperAdmin || _current.HasPermission("Projects.FullControl");
        // Fleet master is a company asset (not project-bound) — counts are global.
        var fleet = await _db.Set<Equipment>().AsNoTracking().Include(e => e.Category)
            .Select(e => new { e.Status, CatName = e.Category!.Name, e.CurrentValue }).ToListAsync(ct);

        // Only APPROVED fuel/maintenance count toward cost KPIs — matches the cost ledger and the Maintenance-centre
        // overview, so a Draft/Rejected order can't inflate the Equipment dashboard.
        var fuelQ = _db.Set<FuelLog>().AsNoTracking().Where(f => f.Status == DocumentStatus.Approved);
        var maintQ = _db.Set<MaintenanceOrder>().AsNoTracking().Where(m => m.Status == DocumentStatus.Approved);
        var ecQ = _db.Set<EquipmentCost>().AsNoTracking().Where(c => c.Status == DocumentStatus.Approved);
        var utilQ = _db.Set<EquipmentUtilization>().AsNoTracking().AsQueryable();
        if (!isAdmin)
        {
            fuelQ = fuelQ.Where(f => f.ProjectId != null && ids.Contains(f.ProjectId.Value));
            maintQ = maintQ.Where(m => m.ProjectId != null && ids.Contains(m.ProjectId.Value));
            ecQ = ecQ.Where(c => ids.Contains(c.ProjectId));
            utilQ = utilQ.Where(u => u.ProjectId != null && ids.Contains(u.ProjectId.Value));
        }
        // QA P-11: bound + aggregate in SQL — the dashboard shows a utilization RATIO; it must not materialize
        // every daily log ever recorded (~100k rows at scale). Last 12 months tells the same story.
        var utilSince = DateTime.UtcNow.AddMonths(-12);
        var utilAgg = await utilQ.Where(u => u.LogDate >= utilSince)
            .GroupBy(_ => 1)
            .Select(g => new
            {
                W = g.Sum(x => x.WorkingHours), I = g.Sum(x => x.IdleHours),
                D = g.Sum(x => x.DowntimeHours), B = g.Sum(x => x.BreakdownHours),
            }).FirstOrDefaultAsync(ct);
        var util = new { W = utilAgg?.W ?? 0, I = utilAgg?.I ?? 0, D = utilAgg?.D ?? 0, B = utilAgg?.B ?? 0 };
        var totalHours = util.W + util.I + util.D + util.B;
        var perProject = await ecQ.GroupBy(c => c.ProjectId).Select(g => new { g.Key, cost = g.Sum(x => x.Amount) }).OrderByDescending(x => x.cost).Take(8).ToListAsync(ct);
        var ppIds = perProject.Select(x => x.Key).ToList();
        var projNames = await _db.Set<Project>().AsNoTracking().Where(p => ppIds.Contains(p.Id)).Select(p => new { p.Id, Label = p.ProjectNo + " · " + p.Name }).ToListAsync(ct);

        return Ok(new
        {
            totalEquipment = fleet.Count,
            available = fleet.Count(e => e.Status == EquipmentStatus.Available),
            assigned = fleet.Count(e => e.Status == EquipmentStatus.Assigned),
            underMaintenance = fleet.Count(e => e.Status == EquipmentStatus.UnderMaintenance),
            fleetValue = fleet.Sum(e => e.CurrentValue),
            fuelCost = await fuelQ.SumAsync(f => (decimal?)f.TotalCost, ct) ?? 0,
            maintenanceCost = await maintQ.SumAsync(m => (decimal?)m.Cost, ct) ?? 0,
            equipmentCostPosted = await ecQ.SumAsync(c => (decimal?)c.Amount, ct) ?? 0,
            utilizationPct = totalHours > 0 ? Math.Round(util.W / totalHours * 100, 1) : 0,
            statusMix = fleet.GroupBy(e => e.Status).Select(g => new { status = g.Key.ToString(), count = g.Count() }),
            byCategory = fleet.GroupBy(e => e.CatName).Select(g => new { category = g.Key, count = g.Count(), value = g.Sum(x => x.CurrentValue) }).OrderByDescending(x => x.count),
            maintByType = await maintQ.GroupBy(m => m.Type).Select(g => new { type = g.Key.ToString(), count = g.Count(), cost = g.Sum(x => x.Cost) }).ToListAsync(ct),
            perProjectCost = perProject.Select(x => new { project = projNames.FirstOrDefault(p => p.Id == x.Key)?.Label ?? "—", x.cost }),
        });
    }
}
