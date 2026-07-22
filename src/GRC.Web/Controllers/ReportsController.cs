using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// Tabular, filterable business reports with a branded XLSX export. Every figure is scoped to the
// projects the caller may see (mirrors AnalyticsController), so a PM only exports their own jobs.
[ApiController]
[Route("api/v1/reports")]
public class ReportsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _current;
    private readonly IXlsxWriter _xlsx;
    private readonly IPdfReportWriter _pdf;
    public ReportsController(IAppDbContext db, ICurrentUser current, IXlsxWriter xlsx, IPdfReportWriter pdf) { _db = db; _current = current; _xlsx = xlsx; _pdf = pdf; }

    /// <summary>BI R1 drill-down: clicking a row runs <see cref="Report"/> with the value of the row's
    /// hidden column <see cref="FromCol"/> passed as query parameter <see cref="Param"/> (current filters carry over).</summary>
    public record ReportDrill(string Report, string Param, string FromCol);
    public record ReportDef(string Key, string Title, string Group, string[] Filters, string Description = "", ReportDrill? Drill = null);

    // Registry — drives the Reporting Center (categories, descriptions, filters, drill paths).
    // internal: the scheduled-report admin/runner validate keys against it.
    internal static readonly ReportDef[] Catalog =
    {
        new("project-financials", "Project Financial Summary", "Executive", new[] { "project" },
            "Every project's contract, budget, committed, actual, EAC, margin, billing and collections. Click a row to drill into that project's budget.",
            new ReportDrill("budget-vs-actual", "projectId", "projectNoId")),
        new("budget-vs-actual",   "Budget vs Actual (by cost code)", "Projects", new[] { "project" },
            "Budget, committed and actual per cost code with variance and utilisation. Click a row to see its ledger transactions.",
            new ReportDrill("cost-ledger", "refId", "costCodeId")),
        new("cost-ledger",        "Cost Ledger (transactions)", "Projects", new[] { "project", "dateRange" },
            "The transaction-level cost spine: every posted cost with its date, code, type and source."),
        new("client-invoices",    "Client Invoice Register", "Finance", new[] { "project", "status", "dateRange" },
            "All client invoices with retention, net payable, collections and outstanding balance."),
        new("ar-aging-detail",    "AR Aging (what clients owe us)", "Finance", new[] { "project" },
            "Unpaid client invoices bucketed by age (0–30 / 31–60 / 61–90 / 90+)."),
        new("expenses",           "Expense Register", "Finance", new[] { "project", "status", "dateRange" },
            "All expenses with category, cost code and approval status."),
        new("po-register",        "Purchase Order Register", "Procurement", new[] { "project", "status", "dateRange" },
            "All purchase orders with vendor, amounts and status."),
        new("vendor-invoices",    "Vendor Invoice Register (AP)", "Procurement", new[] { "project", "status", "dateRange" },
            "All vendor invoices with payments and outstanding balance."),
        new("ap-aging-detail",    "AP Aging (what we owe vendors)", "Procurement", new[] { "project" },
            "Unpaid vendor invoices bucketed by age — the payables pressure list."),
        new("rfq-register",       "RFQ Register & Aging", "Procurement", new[] { "project", "status", "dateRange" },
            "Every price request: invited vs responded vendors, estimates vs awarded, and how long it has been open."),
        new("rfq-savings",        "RFQ Savings (estimate vs awarded)", "Procurement", new[] { "project" },
            "What sourcing saved: the winning landed price against the internal estimate, per award."),
        new("vendor-performance", "Vendor Performance Scorecard", "Procurement", Array.Empty<string>(),
            "Live-computed vendor track record: response rate, turnaround, win rate, price competitiveness, on-time delivery and score."),

        // ── BI R2: Executive / Project / Financial pack ──
        new("company-performance", "Company Performance", "Executive", new[] { "project" },
            "The whole company on one page: billing, collections, receivables, actual cost, payables and profit per project - delayed projects flagged. Click a row for that project's cost breakdown.",
            new ReportDrill("project-cost-breakdown", "projectId", "projectNoId")),
        new("project-summary",    "Project Summary (dates, team, money)", "Projects", new[] { "project" },
            "One line per project: client, project manager, dates, status, progress and the headline budget figures."),
        new("project-cost-breakdown", "Project Cost Breakdown (by cost center)", "Projects", new[] { "project" },
            "Each cost center's allocation, committed, actual and remaining - the control view. Click a row to see that center's cost codes.",
            new ReportDrill("budget-vs-actual", "refId", "costCenterId")),
        new("project-profitability", "Project Profitability (contract vs cost types)", "Projects", new[] { "project" },
            "Contract plus approved variations against cost split by type (material, labour, equipment, subcontract, overhead) = gross profit and margin."),
        new("boq-vs-actual",      "BOQ vs Actual (sourcing outcome per line)", "Projects", new[] { "project" },
            "Each BOQ line's quantity and internal estimate against the awarded landed price from sourcing - the estimate-accuracy report."),
        new("quotation-margins",  "Quotation Margin Register", "Sales", new[] { "status", "dateRange" },
            "Every quotation's value, internal cost, margin and how many lines were costed from real RFQ prices."),
        new("revenue",            "Revenue Register (billing & collections)", "Finance", new[] { "project", "dateRange" },
            "Approved client invoices with collections, by month. Group by Month, Client or Project for the three classic revenue views."),
        new("cash-flow",          "Cash Flow (in / out / commitments)", "Finance", new[] { "project", "dateRange" },
            "Money in (client receipts) vs money out (vendor payments + expenses) per month, plus the open PO balance still committed for the future."),

        // ── BI R3: Procurement+ / Cost Center / Custody / Equipment / Vendor pack ──
        new("cost-center-transactions", "Cost Center Transactions (unified ledger)", "Projects", new[] { "project", "dateRange" },
            "Every posted cost with its cost center, code, type and a clickable link to the source document (expense, vendor invoice, custody, fuel, maintenance)."),
        new("custody-summary",    "Custody Summary (who holds what)", "Custody", Array.Empty<string>(),
            "Each custody assignment's holder, scope, assigned, sub-assigned, spent, returned and available balance. Click a row for its full movement ledger.",
            new ReportDrill("custody-ledger", "refId", "assignmentNoId")),
        new("custody-ledger",     "Custody Ledger (running balance)", "Custody", new[] { "dateRange" },
            "The append-only custody movement trail: every assignment, top-up, expense and return with a running balance after each movement."),
        new("custody-transactions", "Custody Transactions (full detail)", "Custody", new[] { "dateRange", "status" },
            "Every custody spend line with its category, vendor, project, cost center, cost code and BOQ item - the complete where-did-the-money-go register."),
        new("custody-by-project", "Custody Spend by Project", "Custody", Array.Empty<string>(),
            "Approved custody spend totalled per project - which jobs consumed the floats."),
        new("custody-by-cost-center", "Custody Spend by Cost Center", "Custody", Array.Empty<string>(),
            "Approved custody spend totalled per cost center - where the entrusted money landed in the budget structure."),
        new("custody-audit",      "Custody Audit (approvals trail)", "Custody", new[] { "dateRange" },
            "Every approval decision on custody expenses: who submitted, who decided, when, and any comments."),
        new("equipment-utilization", "Equipment Utilization & Running Cost", "Equipment", new[] { "dateRange" },
            "Working vs idle vs downtime hours per equipment with utilization %, internal charge, fuel and maintenance cost."),
        new("equipment-cost",     "Equipment Cost (by project)", "Equipment", new[] { "project", "dateRange" },
            "What each equipment cost each project: fuel, maintenance and periodic equipment charges."),
        new("vendor-spend",       "Vendor Spend (POs, invoices, payments)", "Procurement", new[] { "dateRange" },
            "Per vendor: orders placed, invoiced, paid, what we still owe and what is still committed on open POs. Click a row for that vendor's purchase orders.",
            new ReportDrill("po-register", "refId", "vendorId")),
        new("vendor-comparison",  "Vendor Comparison (bids per RFQ)", "Procurement", new[] { "project", "status", "dateRange" },
            "All bids side by side: landed price, rank, % above the lowest bid, delivery, warranty and payment terms."),

        // ── BI R4: Governance pack ──
        new("approval-analytics", "Approval Analytics (how fast we decide)", "Governance", new[] { "project", "dateRange" },
            "Per document type: pending / approved / rejected counts, the average time from submission to final decision, and the oldest item still waiting."),
        new("user-activity",      "User Activity", "Governance", new[] { "dateRange" },
            "Per user: logins, failed logins, records created / updated / deleted, approval decisions made and when they were last seen."),
        new("audit-detail",       "Audit Detail (record changes)", "Governance", new[] { "dateRange" },
            "The raw audit trail - who did what, when and from which address - with links to the affected records. Latest 10,000 entries."),
    };

    [HttpGet, HasPermission("Reports.Read")]
    public IActionResult List() => Ok(new { data = Catalog });

    [HttpGet("{key}"), HasPermission("Reports.Read")]
    public async Task<IActionResult> Preview(string key, [FromQuery] long? projectId, [FromQuery] DateTime? from,
        [FromQuery] DateTime? to, [FromQuery] string? status, [FromQuery] long? refId, CancellationToken ct)
    {
        var rep = await BuildAsync(key, projectId, from, to, status, refId, ct);
        if (rep is null) return NotFound(new ProblemDetails { Title = "Unknown report", Status = 404 });
        const int cap = 2000; // keep the on-screen preview light; the XLSX export carries every row
        var rows = rep.Rows.Count > cap ? rep.Rows.Take(cap).ToList() : rep.Rows;
        return Ok(new { rep.Key, rep.Title, columns = rep.Columns, rows, total = rep.Rows.Count, truncated = rep.Rows.Count > cap });
    }

    [HttpGet("{key}/xlsx"), HasPermission("Reports.Read")]
    public async Task<IActionResult> Xlsx(string key, [FromQuery] long? projectId, [FromQuery] DateTime? from,
        [FromQuery] DateTime? to, [FromQuery] string? status, [FromQuery] long? refId, CancellationToken ct)
    {
        var rep = await BuildAsync(key, projectId, from, to, status, refId, ct);
        if (rep is null) return NotFound(new ProblemDetails { Title = "Unknown report", Status = 404 });
        var bytes = await _xlsx.WriteAsync(rep, ct);
        var name = $"{rep.Key}-{DateTime.UtcNow:yyyyMMdd-HHmm}.xlsx";
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name);
    }

    /// <summary>BI R1: branded PDF export — the same report, print-ready.</summary>
    [HttpGet("{key}/pdf"), HasPermission("Reports.Read")]
    public async Task<IActionResult> Pdf(string key, [FromQuery] long? projectId, [FromQuery] DateTime? from,
        [FromQuery] DateTime? to, [FromQuery] string? status, [FromQuery] long? refId, CancellationToken ct)
    {
        var rep = await BuildAsync(key, projectId, from, to, status, refId, ct);
        if (rep is null) return NotFound(new ProblemDetails { Title = "Unknown report", Status = 404 });
        var bytes = await _pdf.WriteAsync(rep, ct);
        return File(bytes, "application/pdf", $"{rep.Key}-{DateTime.UtcNow:yyyyMMdd-HHmm}.pdf");
    }

    // ───────────────────────── scoping + helpers ─────────────────────────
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

    // Honour an explicit project filter only if the caller may see it; otherwise fall back to their whole scope.
    private async Task<List<long>> ScopeAsync(long? projectId, CancellationToken ct)
    {
        var ids = await VisibleProjectIdsAsync(ct);
        if (projectId is long p) return ids.Contains(p) ? new List<long> { p } : new List<long>();
        return ids;
    }

    private static DocumentStatus? ParseStatus(string? s) =>
        !string.IsNullOrWhiteSpace(s) && Enum.TryParse<DocumentStatus>(s, true, out var v) ? v : null;

    private static ReportColumn C(string key, string label, ColKind kind) => new(key, label, kind);

    // internal: the scheduled-report runner builds reports outside the HTTP pipeline (system scope).
    internal Task<ReportResult?> BuildAsync(string key, long? projectId, DateTime? from, DateTime? to, string? status, long? refId, CancellationToken ct) => key switch
    {
        "project-financials" => WrapAsync(ProjectFinancialsAsync(projectId, ct)),
        "budget-vs-actual"   => WrapAsync(BudgetVsActualAsync(projectId, refId, ct)),
        "cost-ledger"        => WrapAsync(CostLedgerAsync(projectId, from, to, refId, ct)),
        "client-invoices"    => WrapAsync(ClientInvoicesAsync(projectId, from, to, status, ct)),
        "ar-aging-detail"    => WrapAsync(ArAgingDetailAsync(projectId, ct)),
        "expenses"           => WrapAsync(ExpensesAsync(projectId, from, to, status, ct)),
        "po-register"        => WrapAsync(PoRegisterAsync(projectId, from, to, status, refId, ct)),
        "vendor-invoices"    => WrapAsync(VendorInvoicesAsync(projectId, from, to, status, ct)),
        "ap-aging-detail"    => WrapAsync(ApAgingDetailAsync(projectId, ct)),
        "rfq-register"       => WrapAsync(RfqRegisterAsync(projectId, from, to, status, ct)),
        "rfq-savings"        => WrapAsync(RfqSavingsAsync(projectId, ct)),
        "vendor-performance" => WrapAsync(VendorPerformanceAsync(ct)),
        "company-performance"    => WrapAsync(CompanyPerformanceAsync(projectId, ct)),
        "project-summary"        => WrapAsync(ProjectSummaryAsync(projectId, ct)),
        "project-cost-breakdown" => WrapAsync(ProjectCostBreakdownAsync(projectId, ct)),
        "project-profitability"  => WrapAsync(ProjectProfitabilityAsync(projectId, ct)),
        "boq-vs-actual"          => WrapAsync(BoqVsActualAsync(projectId, ct)),
        "quotation-margins"      => WrapAsync(QuotationMarginsAsync(from, to, status, ct)),
        "revenue"                => WrapAsync(RevenueAsync(projectId, from, to, ct)),
        "cash-flow"              => WrapAsync(CashFlowAsync(projectId, from, to, ct)),
        "cost-center-transactions" => WrapAsync(CostCenterTransactionsAsync(projectId, from, to, ct)),
        "custody-summary"        => WrapAsync(CustodySummaryAsync(ct)),
        "custody-ledger"         => WrapAsync(CustodyLedgerAsync(from, to, refId, ct)),
        "custody-transactions"   => WrapAsync(CustodyTransactionsAsync(from, to, status, ct)),
        "custody-by-project"     => WrapAsync(CustodyGroupAsync(true, ct)),
        "custody-by-cost-center" => WrapAsync(CustodyGroupAsync(false, ct)),
        "custody-audit"          => WrapAsync(CustodyAuditAsync(from, to, ct)),
        "equipment-utilization"  => WrapAsync(EquipmentUtilizationReportAsync(from, to, ct)),
        "equipment-cost"         => WrapAsync(EquipmentCostReportAsync(projectId, from, to, ct)),
        "vendor-spend"           => WrapAsync(VendorSpendAsync(from, to, ct)),
        "vendor-comparison"      => WrapAsync(VendorComparisonAsync(projectId, from, to, status, ct)),
        "approval-analytics"     => WrapAsync(ApprovalAnalyticsAsync(projectId, from, to, ct)),
        "user-activity"          => WrapAsync(UserActivityAsync(from, to, ct)),
        "audit-detail"           => WrapAsync(AuditDetailAsync(from, to, ct)),
        _ => Task.FromResult<ReportResult?>(null),
    };
    private static async Task<ReportResult?> WrapAsync(Task<ReportResult> t) => await t;

    private static DateTime? EndExclusive(DateTime? to) => to?.Date.AddDays(1);

    // ───────────────────────── reports ─────────────────────────

    private async Task<ReportResult> ProjectFinancialsAsync(long? projectId, CancellationToken ct)
    {
        var ids = await ScopeAsync(projectId, ct);
        var projects = await _db.Set<Project>().AsNoTracking().Where(p => ids.Contains(p.Id)).Include(p => p.Client).ToListAsync(ct);

        var budgetByProj = (await _db.Set<BudgetLine>().Where(l => l.Budget!.IsActive && ids.Contains(l.Budget.ProjectId))
            .Select(l => new { l.Budget!.ProjectId, Amt = l.RevisedAmount }).ToListAsync(ct))
            .GroupBy(x => x.ProjectId).ToDictionary(g => g.Key, g => g.Sum(x => x.Amt));
        var actualByProj = (await _db.Set<CostEntry>().Where(e => ids.Contains(e.ProjectId) && !e.IsReversal).GroupBy(e => e.ProjectId).Select(g => new { ProjectId = g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).ToDictionary(x => x.ProjectId, x => x.Amt);
        var poByProj = (await _db.Set<PoLine>().Where(l => ids.Contains(l.PurchaseOrder!.ProjectId) && l.PurchaseOrder.Status == DocumentStatus.Approved).GroupBy(l => l.PurchaseOrder!.ProjectId).Select(g => new { ProjectId = g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).ToDictionary(x => x.ProjectId, x => x.Amt);
        var reliefByProj = (await _db.Set<CostEntry>().Where(e => ids.Contains(e.ProjectId) && !e.IsReversal && e.PoLineId != null).GroupBy(e => e.ProjectId).Select(g => new { ProjectId = g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).ToDictionary(x => x.ProjectId, x => x.Amt);
        var netByProj = (await _db.Set<Invoice>().Where(i => ids.Contains(i.ProjectId) && i.Status == DocumentStatus.Approved).GroupBy(i => i.ProjectId).Select(g => new { ProjectId = g.Key, Amt = g.Sum(x => x.NetPayable) }).ToListAsync(ct)).ToDictionary(x => x.ProjectId, x => x.Amt);
        var recvByProj = (await _db.Set<Payment>().Where(x => ids.Contains(x.ProjectId) && x.Status == DocumentStatus.Approved).GroupBy(x => x.ProjectId).Select(g => new { ProjectId = g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).ToDictionary(x => x.ProjectId, x => x.Amt);

        decimal D(Dictionary<long, decimal> m, long k) => m.TryGetValue(k, out var v) ? v : 0;
        var rows = projects.Select(p =>
        {
            var contract = p.RevisedContractValue == 0 ? p.ContractValue : p.RevisedContractValue;
            var budget = D(budgetByProj, p.Id);
            var actual = D(actualByProj, p.Id);
            var committed = Math.Max(0, D(poByProj, p.Id) - D(reliefByProj, p.Id));
            var eac = actual + committed + Math.Max(0, budget - committed - actual);
            var net = D(netByProj, p.Id);
            var recv = D(recvByProj, p.Id);
            return new object?[]
            {
                p.ProjectNo, p.Name, p.Client?.Name, p.Status.ToString(), contract, budget, committed, actual, eac,
                contract - eac, contract > 0 ? Math.Round((contract - eac) / contract * 100, 1) : 0m,
                net, recv, Math.Max(0, net - recv), p.PhysicalProgressPct, p.Id, p.ClientId,
            };
        }).OrderByDescending(r => (decimal)(r[4] ?? 0m)).ToList();

        return new ReportResult
        {
            Key = "project-financials", Title = "Project Financial Summary",
            Columns = new()
            {
                new("projectNo", "Project No", ColKind.Text, "projects"), C("name", "Project", ColKind.Text), new("client", "Client", ColKind.Text, "clients"),
                C("status", "Status", ColKind.Text), C("contract", "Contract", ColKind.Money), C("budget", "Budget", ColKind.Money),
                C("committed", "Committed", ColKind.Money), C("actual", "Actual", ColKind.Money), C("eac", "EAC", ColKind.Money),
                C("margin", "Margin", ColKind.Money), C("marginPct", "Margin %", ColKind.Percent),
                C("billed", "Net Billed", ColKind.Money), C("received", "Received", ColKind.Money),
                C("outstanding", "Outstanding", ColKind.Money), C("progress", "Progress %", ColKind.Percent),
                C("projectNoId", "", ColKind.Hidden), C("clientId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    private async Task<ReportResult> BudgetVsActualAsync(long? projectId, long? costCenterId, CancellationToken ct)
    {
        var ids = await ScopeAsync(projectId, ct);
        // QA P-6: aggregate per (project, cost code) IN SQL — never pull row-level lines/entries into memory
        // (at scale: ~100k CostEntries per run). Budget per (project, cost code); active baseline only.
        var budget = (await _db.Set<BudgetLine>().Where(l => l.Budget!.IsActive && ids.Contains(l.Budget.ProjectId))
            .GroupBy(l => new { l.Budget!.ProjectId, l.CostCodeId })
            .Select(g => new { g.Key.ProjectId, g.Key.CostCodeId, Amt = g.Sum(x => x.RevisedAmount) }).ToListAsync(ct))
            .ToDictionary(x => (x.ProjectId, x.CostCodeId), x => x.Amt);
        var committed = (await _db.Set<PoLine>().Where(l => ids.Contains(l.PurchaseOrder!.ProjectId) && l.PurchaseOrder.Status == DocumentStatus.Approved)
            .GroupBy(l => new { l.PurchaseOrder!.ProjectId, l.CostCodeId })
            .Select(g => new { g.Key.ProjectId, g.Key.CostCodeId, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct))
            .ToDictionary(x => (x.ProjectId, x.CostCodeId), x => x.Amt);
        var relief = (await _db.Set<CostEntry>().Where(e => ids.Contains(e.ProjectId) && !e.IsReversal && e.PoLineId != null)
            .GroupBy(e => new { e.ProjectId, e.CostCodeId })
            .Select(g => new { g.Key.ProjectId, g.Key.CostCodeId, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct))
            .ToDictionary(x => (x.ProjectId, x.CostCodeId), x => x.Amt);
        var actual = (await _db.Set<CostEntry>().Where(e => ids.Contains(e.ProjectId) && !e.IsReversal)
            .GroupBy(e => new { e.ProjectId, e.CostCodeId })
            .Select(g => new { g.Key.ProjectId, g.Key.CostCodeId, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct))
            .ToDictionary(x => (x.ProjectId, x.CostCodeId), x => x.Amt);

        var keys = budget.Keys.Concat(committed.Keys).Concat(actual.Keys).Distinct().ToList();
        var ccIds = keys.Select(k => k.CostCodeId).Distinct().ToList();
        var pIds = keys.Select(k => k.ProjectId).Distinct().ToList();
        // QA P-6: dictionary maps, not FirstOrDefault-per-row (O(n²) at hundreds of codes × rows).
        var ccMap = (await _db.Set<CostCode>().AsNoTracking().Where(c => ccIds.Contains(c.Id)).Select(c => new { c.Id, c.Code, c.Name, c.CostCenterId }).ToListAsync(ct)).ToDictionary(c => c.Id);
        // BI R2 drill: restrict to one cost center's codes when refId carries a CostCenterId.
        if (costCenterId is { } ccFilter) keys = keys.Where(k => ccMap.TryGetValue(k.CostCodeId, out var c) && c.CostCenterId == ccFilter).ToList();
        var centerIds = ccMap.Values.Where(c => c.CostCenterId != null).Select(c => c.CostCenterId!.Value).Distinct().ToList();
        var centers = (await _db.Set<CostCenter>().AsNoTracking().Where(c => centerIds.Contains(c.Id)).Select(c => new { c.Id, c.Name }).ToListAsync(ct)).ToDictionary(c => c.Id, c => c.Name);
        var pMap = (await _db.Set<Project>().AsNoTracking().Where(p => pIds.Contains(p.Id)).Select(p => new { p.Id, p.ProjectNo }).ToListAsync(ct)).ToDictionary(p => p.Id, p => p.ProjectNo);

        decimal G(Dictionary<(long, long), decimal> m, (long, long) k) => m.TryGetValue(k, out var v) ? v : 0;
        var rows = keys.Select(k =>
        {
            var b = G(budget, k);
            var com = Math.Max(0, G(committed, k) - G(relief, k));
            var act = G(actual, k);
            var used = act + com;
            var cc = ccMap.TryGetValue(k.CostCodeId, out var ccv) ? ccv : null;
            return new object?[]
            {
                pMap.TryGetValue(k.ProjectId, out var pn) ? pn : null,
                cc == null ? "—" : cc.Code + " · " + cc.Name,
                cc?.CostCenterId is { } ccenter && centers.TryGetValue(ccenter, out var cname) ? cname : "—",
                b, com, act, used, b - used, b > 0 ? Math.Round(used / b * 100, 1) : 0m,
                k.ProjectId, k.CostCodeId,
            };
        }).OrderBy(r => (string?)r[0]).ThenBy(r => (string?)r[1]).ToList();

        return new ReportResult
        {
            Key = "budget-vs-actual", Title = "Budget vs Actual (by cost code)",
            Columns = new()
            {
                new("projectNo", "Project No", ColKind.Text, "projects"), C("costCode", "Cost Code", ColKind.Text),
                C("costCenter", "Cost Center", ColKind.Text),
                C("budget", "Budget", ColKind.Money), C("committed", "Committed", ColKind.Money), C("actual", "Actual", ColKind.Money),
                C("used", "Committed+Actual", ColKind.Money), C("variance", "Variance", ColKind.Money), C("usedPct", "Used %", ColKind.Percent),
                C("projectNoId", "", ColKind.Hidden), C("costCodeId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    private async Task<ReportResult> CostLedgerAsync(long? projectId, DateTime? from, DateTime? to, long? costCodeId, CancellationToken ct)
    {
        var ids = await ScopeAsync(projectId, ct);
        var toEx = EndExclusive(to);
        var q = _db.Set<CostEntry>().AsNoTracking().Where(e => ids.Contains(e.ProjectId));
        if (costCodeId is { } ccId) q = q.Where(e => e.CostCodeId == ccId);   // BI drill: one cost code's transactions
        if (from is { } f) q = q.Where(e => e.EntryDate >= f);
        if (toEx is { } t) q = q.Where(e => e.EntryDate < t);
        // QA P-3: bound the fetch — newest 20k transactions (screen shows 2k; a bigger export needs a date filter).
        var list = await q.OrderByDescending(e => e.EntryDate).ThenByDescending(e => e.Id).Take(20000).Select(e => new
        {
            e.EntryDate, e.ProjectId, ProjectNo = e.Project!.ProjectNo, Code = e.CostCode!.Code, CodeName = e.CostCode.Name,
            e.CostType, e.Source, e.Amount, e.IsReversal, e.Description,
        }).ToListAsync(ct);

        var rows = list.Select(x => new object?[]
        {
            x.EntryDate, x.ProjectNo, x.Code + " · " + x.CodeName, x.CostType.ToString(), x.Source.ToString(), x.Description, x.Amount, x.IsReversal ? "Reversal" : "",
            x.ProjectId,
        }).ToList();

        return new ReportResult
        {
            Key = "cost-ledger", Title = "Cost Ledger",
            Columns = new()
            {
                C("date", "Date", ColKind.Date), new("projectNo", "Project", ColKind.Text, "projects"), C("costCode", "Cost Code", ColKind.Text),
                C("type", "Cost Type", ColKind.Text), C("source", "Source", ColKind.Text), C("description", "Description", ColKind.Text),
                C("amount", "Amount", ColKind.Money), C("reversal", "Reversal", ColKind.Text),
                C("projectNoId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    private async Task<ReportResult> ClientInvoicesAsync(long? projectId, DateTime? from, DateTime? to, string? status, CancellationToken ct)
    {
        var ids = await ScopeAsync(projectId, ct);
        var toEx = EndExclusive(to);
        var st = ParseStatus(status);
        var q = _db.Set<Invoice>().AsNoTracking().Where(i => ids.Contains(i.ProjectId));
        if (from is { } f) q = q.Where(i => i.InvoiceDate >= f);
        if (toEx is { } t) q = q.Where(i => i.InvoiceDate < t);
        if (st is { } s) q = q.Where(i => i.Status == s);
        var invoices = await q.OrderByDescending(i => i.InvoiceDate).Select(i => new
        {
            i.Id, i.InvoiceNo, i.InvoiceDate, i.ProjectId, ProjectNo = i.Project!.ProjectNo, i.ClientId, Client = i.Client!.Name, ClientRef = i.Client!.ClientCode,
            i.GrandTotal, i.RetentionAmount, i.NetPayable, i.Status,
        }).ToListAsync(ct);
        var paid = (await _db.Set<Payment>().AsNoTracking().Where(p => ids.Contains(p.ProjectId) && p.Status == DocumentStatus.Approved)
            .GroupBy(p => p.InvoiceId).Select(g => new { g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).ToDictionary(x => x.Key, x => x.Amt);

        var rows = invoices.Select(i =>
        {
            var pd = paid.TryGetValue(i.Id, out var v) ? v : 0;
            return new object?[]
            {
                i.InvoiceNo, i.InvoiceDate, i.ProjectNo, i.Client, i.ClientRef, i.GrandTotal, i.RetentionAmount, i.NetPayable, pd, Math.Max(0, i.NetPayable - pd), i.Status.ToString(),
                i.Id, i.ProjectId, i.ClientId,
            };
        }).ToList();

        return new ReportResult
        {
            Key = "client-invoices", Title = "Client Invoice Register",
            Columns = new()
            {
                new("invoiceNo", "Invoice No", ColKind.Text, "invoices"), C("date", "Date", ColKind.Date), new("projectNo", "Project", ColKind.Text, "projects"),
                new("client", "Client", ColKind.Text, "clients"), C("clientRef", "Client Ref", ColKind.Text), C("grandTotal", "Grand Total", ColKind.Money), C("retention", "Retention", ColKind.Money),
                C("netPayable", "Net Payable", ColKind.Money), C("paid", "Paid", ColKind.Money), C("outstanding", "Outstanding", ColKind.Money), C("status", "Status", ColKind.Text),
                C("invoiceNoId", "", ColKind.Hidden), C("projectNoId", "", ColKind.Hidden), C("clientId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    private async Task<ReportResult> ArAgingDetailAsync(long? projectId, CancellationToken ct)
    {
        var ids = await ScopeAsync(projectId, ct);
        var invoices = await _db.Set<Invoice>().AsNoTracking().Where(i => ids.Contains(i.ProjectId) && i.Status == DocumentStatus.Approved)
            .Select(i => new { i.Id, i.InvoiceNo, i.InvoiceDate, i.ProjectId, ProjectNo = i.Project!.ProjectNo, i.ClientId, Client = i.Client!.Name, i.NetPayable }).ToListAsync(ct);
        var paid = (await _db.Set<Payment>().AsNoTracking().Where(p => ids.Contains(p.ProjectId) && p.Status == DocumentStatus.Approved)
            .GroupBy(p => p.InvoiceId).Select(g => new { g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).ToDictionary(x => x.Key, x => x.Amt);

        var now = DateTime.UtcNow;
        var rows = new List<object?[]>();
        foreach (var i in invoices.OrderBy(i => i.InvoiceDate))
        {
            var pd = paid.TryGetValue(i.Id, out var v) ? v : 0;
            var outstanding = i.NetPayable - pd;
            if (outstanding <= 0.01m) continue;
            var age = (int)Math.Floor((now - i.InvoiceDate).TotalDays);
            var bucket = age <= 30 ? "0–30" : age <= 60 ? "31–60" : age <= 90 ? "61–90" : "90+";
            rows.Add(new object?[] { i.InvoiceNo, i.InvoiceDate, i.ProjectNo, i.Client, i.NetPayable, pd, outstanding, age, bucket, i.Id, i.ProjectId, i.ClientId });
        }
        rows = rows.OrderByDescending(r => (int)(r[7] ?? 0)).ToList();

        return new ReportResult
        {
            Key = "ar-aging-detail", Title = "AR Aging (detail)",
            Columns = new()
            {
                new("invoiceNo", "Invoice No", ColKind.Text, "invoices"), C("date", "Date", ColKind.Date), new("projectNo", "Project", ColKind.Text, "projects"),
                new("client", "Client", ColKind.Text, "clients"), C("netPayable", "Net Payable", ColKind.Money), C("paid", "Paid", ColKind.Money),
                C("outstanding", "Outstanding", ColKind.Money), C("age", "Age (days)", ColKind.Number), C("bucket", "Bucket", ColKind.Text),
                C("invoiceNoId", "", ColKind.Hidden), C("projectNoId", "", ColKind.Hidden), C("clientId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    /// <summary>AP aging (Phase 3): what we still OWE each vendor — approved vendor invoices minus approved
    /// vendor payments, bucketed by age. Mirrors the AR aging so both sides of the cash position exist.</summary>
    private async Task<ReportResult> ApAgingDetailAsync(long? projectId, CancellationToken ct)
    {
        var ids = await ScopeAsync(projectId, ct);
        var invoices = await _db.Set<VendorInvoice>().AsNoTracking().Where(i => ids.Contains(i.ProjectId) && i.Status == DocumentStatus.Approved)
            .Select(i => new { i.Id, i.VendorInvNo, i.InvoiceDate, i.ProjectId, ProjectNo = i.Project!.ProjectNo, i.VendorId, Vendor = i.Vendor!.Name, i.Total }).ToListAsync(ct);
        var invIds = invoices.Select(i => i.Id).ToList();
        var paid = (await _db.Set<VendorPayment>().AsNoTracking().Where(p => invIds.Contains(p.VendorInvoiceId) && p.Status == DocumentStatus.Approved)
            .GroupBy(p => p.VendorInvoiceId).Select(g => new { g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).ToDictionary(x => x.Key, x => x.Amt);

        var now = DateTime.UtcNow;
        var rows = new List<object?[]>();
        foreach (var i in invoices.OrderBy(i => i.InvoiceDate))
        {
            var pd = paid.TryGetValue(i.Id, out var v) ? v : 0;
            var outstanding = i.Total - pd;
            if (outstanding <= 0.01m) continue;
            var age = (int)Math.Floor((now - i.InvoiceDate).TotalDays);
            var bucket = age <= 30 ? "0–30" : age <= 60 ? "31–60" : age <= 90 ? "61–90" : "90+";
            rows.Add(new object?[] { i.VendorInvNo, i.InvoiceDate, i.ProjectNo, i.Vendor, i.Total, pd, outstanding, age, bucket, i.Id, i.ProjectId, i.VendorId });
        }
        rows = rows.OrderByDescending(r => (int)(r[7] ?? 0)).ToList();

        return new ReportResult
        {
            Key = "ap-aging-detail", Title = "AP Aging — Vendor Payables (detail)",
            Columns = new()
            {
                new("vendorInvNo", "Vendor Inv No", ColKind.Text, "vendor-invoices"), C("date", "Date", ColKind.Date), new("projectNo", "Project", ColKind.Text, "projects"),
                new("vendor", "Vendor", ColKind.Text, "vendors"), C("total", "Invoice Total", ColKind.Money), C("paid", "Paid", ColKind.Money),
                C("outstanding", "Outstanding", ColKind.Money), C("age", "Age (days)", ColKind.Number), C("bucket", "Bucket", ColKind.Text),
                C("vendorInvNoId", "", ColKind.Hidden), C("projectNoId", "", ColKind.Hidden), C("vendorId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    private async Task<ReportResult> ExpensesAsync(long? projectId, DateTime? from, DateTime? to, string? status, CancellationToken ct)
    {
        var ids = await ScopeAsync(projectId, ct);
        var toEx = EndExclusive(to);
        var st = ParseStatus(status);
        var q = _db.Set<Expense>().AsNoTracking().Where(e => ids.Contains(e.ProjectId));
        if (from is { } f) q = q.Where(e => e.ExpenseDate >= f);
        if (toEx is { } t) q = q.Where(e => e.ExpenseDate < t);
        if (st is { } s) q = q.Where(e => e.Status == s);
        var list = await q.OrderByDescending(e => e.ExpenseDate).Select(e => new
        {
            e.Id, e.ExpenseNo, e.ExpenseDate, e.ProjectId, ProjectNo = e.Project!.ProjectNo, Category = e.Category != null ? e.Category.Name : null,
            Code = e.CostCode!.Code, e.CostType, e.Amount, e.Status,
        }).ToListAsync(ct);

        var rows = list.Select(x => new object?[]
        {
            x.ExpenseNo, x.ExpenseDate, x.ProjectNo, x.Category ?? "—", x.Code, x.CostType.ToString(), x.Amount, x.Status.ToString(),
            x.Id, x.ProjectId,
        }).ToList();

        return new ReportResult
        {
            Key = "expenses", Title = "Expense Register",
            Columns = new()
            {
                new("expenseNo", "Expense No", ColKind.Text, "expenses"), C("date", "Date", ColKind.Date), new("projectNo", "Project", ColKind.Text, "projects"),
                C("category", "Category", ColKind.Text), C("costCode", "Cost Code", ColKind.Text), C("type", "Cost Type", ColKind.Text),
                C("amount", "Amount", ColKind.Money), C("status", "Status", ColKind.Text),
                C("expenseNoId", "", ColKind.Hidden), C("projectNoId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    private async Task<ReportResult> PoRegisterAsync(long? projectId, DateTime? from, DateTime? to, string? status, long? vendorId, CancellationToken ct)
    {
        var ids = await ScopeAsync(projectId, ct);
        var toEx = EndExclusive(to);
        var st = ParseStatus(status);
        var q = _db.Set<PurchaseOrder>().AsNoTracking().Where(p => ids.Contains(p.ProjectId));
        if (vendorId is { } vid) q = q.Where(p => p.VendorId == vid);   // BI drill: one vendor's orders
        if (from is { } f) q = q.Where(p => p.CreatedAtUtc >= f);
        if (toEx is { } t) q = q.Where(p => p.CreatedAtUtc < t);
        if (st is { } s) q = q.Where(p => p.Status == s);
        var list = await q.OrderByDescending(p => p.CreatedAtUtc).Select(p => new
        {
            p.Id, p.PoNo, p.CreatedAtUtc, p.ProjectId, ProjectNo = p.Project!.ProjectNo, p.VendorId, Vendor = p.Vendor!.Name, p.Status, p.SubTotal, p.Vat, p.Total,
        }).ToListAsync(ct);

        // Delivery status from accepted GRN quantities: Not delivered / Partial / Delivered.
        var poIds = list.Select(x => x.Id).ToList();
        var orderedQty = (await _db.Set<PoLine>().AsNoTracking().Where(l => poIds.Contains(l.PurchaseOrderId))
            .Select(l => new { l.PurchaseOrderId, l.Quantity }).ToListAsync(ct))
            .GroupBy(x => x.PurchaseOrderId).ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));
        var receivedQty = (await _db.Set<GrnLine>().AsNoTracking()
            .Where(l => poIds.Contains(l.PoLine!.PurchaseOrderId) && l.GoodsReceipt!.Status == DocumentStatus.Approved)
            .Select(l => new { l.PoLine!.PurchaseOrderId, l.QtyAccepted }).ToListAsync(ct))
            .GroupBy(x => x.PurchaseOrderId).ToDictionary(g => g.Key, g => g.Sum(x => x.QtyAccepted));

        var rows = list.Select(x =>
        {
            var ord = orderedQty.TryGetValue(x.Id, out var o) ? o : 0;
            var recv = receivedQty.TryGetValue(x.Id, out var rc) ? rc : 0;
            var delivery = x.Status != DocumentStatus.Approved ? "—"
                : recv <= 0 ? "Not delivered" : ord > 0 && recv < ord ? "Partial" : "Delivered";
            return new object?[]
            {
                x.PoNo, x.CreatedAtUtc, x.ProjectNo, x.Vendor, x.Status.ToString(), delivery, x.SubTotal, x.Vat, x.Total,
                x.Id, x.ProjectId, x.VendorId,
            };
        }).ToList();

        return new ReportResult
        {
            Key = "po-register", Title = "Purchase Order Register",
            Columns = new()
            {
                new("poNo", "PO No", ColKind.Text, "purchase-orders"), C("date", "Date", ColKind.Date), new("projectNo", "Project", ColKind.Text, "projects"),
                new("vendor", "Vendor", ColKind.Text, "vendors"), C("status", "Status", ColKind.Text), C("delivery", "Delivery", ColKind.Text),
                C("subTotal", "Subtotal", ColKind.Money),
                C("vat", "VAT", ColKind.Money), C("total", "Total", ColKind.Money),
                C("poNoId", "", ColKind.Hidden), C("projectNoId", "", ColKind.Hidden), C("vendorId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    private async Task<ReportResult> VendorInvoicesAsync(long? projectId, DateTime? from, DateTime? to, string? status, CancellationToken ct)
    {
        var ids = await ScopeAsync(projectId, ct);
        var toEx = EndExclusive(to);
        var st = ParseStatus(status);
        var q = _db.Set<VendorInvoice>().AsNoTracking().Where(v => ids.Contains(v.ProjectId));
        if (from is { } f) q = q.Where(v => v.InvoiceDate >= f);
        if (toEx is { } t) q = q.Where(v => v.InvoiceDate < t);
        if (st is { } s) q = q.Where(v => v.Status == s);
        var vinv = await q.OrderByDescending(v => v.InvoiceDate).Select(v => new
        {
            v.Id, v.VendorInvNo, v.InvoiceDate, v.ProjectId, ProjectNo = v.Project!.ProjectNo, v.VendorId, Vendor = v.Vendor!.Name, v.Amount, v.Vat, v.Total, v.Status,
        }).ToListAsync(ct);
        var paid = (await _db.Set<VendorPayment>().AsNoTracking().Where(vp => ids.Contains(vp.VendorInvoice!.ProjectId) && vp.Status == DocumentStatus.Approved)
            .GroupBy(vp => vp.VendorInvoiceId).Select(g => new { g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).ToDictionary(x => x.Key, x => x.Amt);

        var rows = vinv.Select(v =>
        {
            var pd = paid.TryGetValue(v.Id, out var p) ? p : 0;
            return new object?[]
            {
                v.VendorInvNo, v.InvoiceDate, v.ProjectNo, v.Vendor, v.Amount, v.Vat, v.Total, pd, Math.Max(0, v.Total - pd), v.Status.ToString(),
                v.Id, v.ProjectId, v.VendorId,
            };
        }).ToList();

        return new ReportResult
        {
            Key = "vendor-invoices", Title = "Vendor Invoice Register (AP)",
            Columns = new()
            {
                new("vendorInvNo", "Vendor Inv No", ColKind.Text, "vendor-invoices"), C("date", "Date", ColKind.Date), new("projectNo", "Project", ColKind.Text, "projects"),
                new("vendor", "Vendor", ColKind.Text, "vendors"), C("amount", "Amount", ColKind.Money), C("vat", "VAT", ColKind.Money),
                C("total", "Total", ColKind.Money), C("paid", "Paid", ColKind.Money), C("outstanding", "Outstanding", ColKind.Money), C("status", "Status", ColKind.Text),
                C("vendorInvNoId", "", ColKind.Hidden), C("projectNoId", "", ColKind.Hidden), C("vendorId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    // ── RFQ Register & Aging (Phase 3): pipeline state, response trail, age of every RFQ ──
    private async Task<ReportResult> RfqRegisterAsync(long? projectId, DateTime? from, DateTime? to, string? status, CancellationToken ct)
    {
        var ids = await ScopeAsync(projectId, ct);
        var st = ParseStatus(status);
        var q = _db.Set<Rfq>().AsNoTracking().Where(r => r.ProjectId == null || ids.Contains(r.ProjectId.Value));
        if (st is { } s) q = q.Where(r => r.Status == s);
        if (from is { } f) q = q.Where(r => r.CreatedAtUtc >= f);
        if (EndExclusive(to) is { } t) q = q.Where(r => r.CreatedAtUtc < t);
        var rfqs = await q.OrderByDescending(r => r.Id).Select(r => new
        {
            r.Id, r.RfqNo, r.ProjectId, ProjectNo = r.Project!.ProjectNo, r.Priority, r.Status, r.CreatedAtUtc, r.DueDate,
            Invited = r.Vendors.Count, Responded = r.Vendors.Count(v => v.Responded),
            FirstSent = r.Vendors.Min(v => v.SentAtUtc), Quotes = r.Quotations.Count,
            Estimate = r.Lines.Sum(l => (decimal?)(l.Quantity * (l.EstimatedUnitCost ?? 0))) ?? 0,
        }).ToListAsync(ct);
        var awarded = (await _db.Set<VendorQuotation>().AsNoTracking()
            .Where(v => v.Status == DocumentStatus.Approved && v.Rfq!.Status == DocumentStatus.Approved && (v.Rfq.ProjectId == null || ids.Contains(v.Rfq.ProjectId.Value)))
            .Select(v => new { v.RfqId, v.VendorId, Vendor = v.Vendor!.Name, Amt = v.GrandTotal > 0 ? v.GrandTotal : v.Total }).ToListAsync(ct))
            .GroupBy(x => x.RfqId).ToDictionary(g => g.Key, g => g.First());
        var now = DateTime.UtcNow;
        var rows = rfqs.Select(r =>
        {
            var aw = awarded.TryGetValue(r.Id, out var a) ? a : null;
            return new object?[]
            {
                r.RfqNo, r.ProjectNo, r.Priority.ToString(), r.Status.ToString(),
                r.FirstSent, r.DueDate, r.Invited, r.Responded,
                r.Invited > 0 ? Math.Round(r.Responded * 100m / r.Invited, 1) : 0m,
                r.Quotes, r.Estimate, aw?.Amt, aw?.Vendor,
                Math.Round((decimal)(now - r.CreatedAtUtc).TotalDays, 0),
                r.Id, r.ProjectId, aw?.VendorId,
            };
        }).ToList();
        return new ReportResult
        {
            Key = "rfq-register", Title = "RFQ Register & Aging",
            Columns = new()
            {
                new("rfqNo", "RFQ No", ColKind.Text, "rfqs"), new("projectNo", "Project", ColKind.Text, "projects"), C("priority", "Priority", ColKind.Text),
                C("status", "Status", ColKind.Text), C("issued", "Issued", ColKind.Date), C("due", "Response Due", ColKind.Date),
                C("invited", "Invited", ColKind.Number), C("responded", "Responded", ColKind.Number), C("responsePct", "Response %", ColKind.Percent),
                C("quotes", "Quotes", ColKind.Number), C("estimate", "Scope Estimate", ColKind.Money), C("awarded", "Awarded", ColKind.Money),
                new("awardedVendor", "Awarded Vendor", ColKind.Text, "vendors"),
                C("ageDays", "Age (days)", ColKind.Number),
                C("rfqNoId", "", ColKind.Hidden), C("projectNoId", "", ColKind.Hidden), C("awardedVendorId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    // ── RFQ Savings (Phase 3): awarded landed bid vs the scope estimate — the sourcing win/loss ledger ──
    private async Task<ReportResult> RfqSavingsAsync(long? projectId, CancellationToken ct)
    {
        var ids = await ScopeAsync(projectId, ct);
        var wins = await _db.Set<VendorQuotation>().AsNoTracking()
            .Where(v => v.Status == DocumentStatus.Approved && v.Rfq!.Status == DocumentStatus.Approved && (v.Rfq.ProjectId == null || ids.Contains(v.Rfq.ProjectId.Value)))
            .Select(v => new
            {
                v.RfqId, RfqNo = v.Rfq!.RfqNo, v.Rfq.ProjectId, ProjectNo = v.Rfq.Project!.ProjectNo, v.VendorId, Vendor = v.Vendor!.Name,
                Awarded = v.GrandTotal > 0 ? v.GrandTotal : v.Total,
                Estimate = v.Rfq.Lines.Sum(l => (decimal?)(l.Quantity * (l.EstimatedUnitCost ?? 0))) ?? 0,
                Bids = v.Rfq.Quotations.Count,
            }).ToListAsync(ct);
        var rows = wins.GroupBy(w => w.RfqId).Select(g => g.First()).Select(w => new object?[]
        {
            w.RfqNo, w.ProjectNo, w.Vendor, w.Bids, w.Estimate, w.Awarded,
            w.Estimate > 0 ? w.Estimate - w.Awarded : (decimal?)null,
            w.Estimate > 0 ? Math.Round((w.Estimate - w.Awarded) / w.Estimate * 100, 1) : (decimal?)null,
            w.RfqId, w.ProjectId, w.VendorId,
        }).ToList();
        return new ReportResult
        {
            Key = "rfq-savings", Title = "RFQ Savings (estimate vs awarded)",
            Columns = new()
            {
                new("rfqNo", "RFQ No", ColKind.Text, "rfqs"), new("projectNo", "Project", ColKind.Text, "projects"), new("vendor", "Awarded Vendor", ColKind.Text, "vendors"),
                C("bids", "Bids", ColKind.Number), C("estimate", "Scope Estimate", ColKind.Money), C("awarded", "Awarded (landed)", ColKind.Money),
                C("savings", "Savings", ColKind.Money), C("savingsPct", "Savings %", ColKind.Percent),
                C("rfqNoId", "", ColKind.Hidden), C("projectNoId", "", ColKind.Hidden), C("vendorId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    // ── Vendor Performance Scorecard (Phase 4): the computed vendor metrics, exportable ──
    private async Task<ReportResult> VendorPerformanceAsync(CancellationToken ct)
    {
        var perf = await VendorPerformanceEngine.ComputeAsync(_db, null, ct);
        var rows = perf.Select(p => new object?[]
        {
            p.VendorCode, p.Name, p.Score, p.ManualRating, p.Invited, p.Responded, p.ResponseRatePct,
            p.AvgTurnaroundDays, p.QuotesSubmitted, p.QuotesAwarded, p.WinRatePct, p.PriceIndexPct,
            p.OnTimePct, p.AwardedLast12M, p.VendorId,
        }).ToList();
        return new ReportResult
        {
            Key = "vendor-performance", Title = "Vendor Performance Scorecard",
            Columns = new()
            {
                C("code", "Vendor Code", ColKind.Text), new("name", "Vendor", ColKind.Text, "vendors"),
                C("score", "Score (0–5)", ColKind.Number), C("rating", "Manual Rating", ColKind.Number),
                C("invited", "Invited", ColKind.Number), C("responded", "Responded", ColKind.Number), C("responsePct", "Response %", ColKind.Percent),
                C("turnaround", "Avg Turnaround (d)", ColKind.Number), C("quotes", "Quotes", ColKind.Number), C("wins", "Wins", ColKind.Number),
                C("winPct", "Win %", ColKind.Percent), C("priceIdx", "Avg % Above Lowest Bid", ColKind.Percent),
                C("onTimePct", "On-time %", ColKind.Percent), C("awarded12m", "Awarded (12 mo)", ColKind.Money),
                C("nameId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    // ───────────────────────── BI R2: Executive / Project / Financial pack ─────────────────────────

    /// <summary>Company Performance - the whole portfolio's money picture, delayed projects flagged.</summary>
    private async Task<ReportResult> CompanyPerformanceAsync(long? projectId, CancellationToken ct)
    {
        var ids = await ScopeAsync(projectId, ct);
        var projects = await _db.Set<Project>().AsNoTracking().Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.ProjectNo, p.Name, p.Status, p.EndDate, p.PhysicalProgressPct }).ToListAsync(ct);
        var billed = (await _db.Set<Invoice>().AsNoTracking().Where(i => ids.Contains(i.ProjectId) && i.Status == DocumentStatus.Approved)
            .Select(i => new { i.ProjectId, Amt = i.NetPayable }).ToListAsync(ct)).GroupBy(x => x.ProjectId).ToDictionary(g => g.Key, g => g.Sum(x => x.Amt));
        var recv = (await _db.Set<Payment>().AsNoTracking().Where(x => ids.Contains(x.ProjectId) && x.Status == DocumentStatus.Approved)
            .Select(x => new { x.ProjectId, Amt = x.Amount }).ToListAsync(ct)).GroupBy(x => x.ProjectId).ToDictionary(g => g.Key, g => g.Sum(x => x.Amt));
        var cost = (await _db.Set<CostEntry>().AsNoTracking().Where(e => ids.Contains(e.ProjectId) && !e.IsReversal)
            .Select(e => new { e.ProjectId, Amt = e.Amount }).ToListAsync(ct)).GroupBy(x => x.ProjectId).ToDictionary(g => g.Key, g => g.Sum(x => x.Amt));
        var apInv = (await _db.Set<VendorInvoice>().AsNoTracking().Where(v => ids.Contains(v.ProjectId) && v.Status == DocumentStatus.Approved)
            .Select(v => new { v.ProjectId, Amt = v.Total }).ToListAsync(ct)).GroupBy(x => x.ProjectId).ToDictionary(g => g.Key, g => g.Sum(x => x.Amt));
        var apPaid = (await _db.Set<VendorPayment>().AsNoTracking().Where(v => v.Status == DocumentStatus.Approved && ids.Contains(v.VendorInvoice!.ProjectId))
            .Select(v => new { v.VendorInvoice!.ProjectId, Amt = v.Amount }).ToListAsync(ct)).GroupBy(x => x.ProjectId).ToDictionary(g => g.Key, g => g.Sum(x => x.Amt));

        decimal D(Dictionary<long, decimal> m, long k) => m.TryGetValue(k, out var v) ? v : 0;
        var today = DateTime.UtcNow.Date;
        var rows = projects.Select(p =>
        {
            var delayed = p.EndDate is { } end && end.Date < today
                && p.Status != ProjectStatus.Completed && p.Status != ProjectStatus.Closed && p.Status != ProjectStatus.Cancelled;
            var bAmt = D(billed, p.Id); var rAmt = D(recv, p.Id); var cAmt = D(cost, p.Id);
            return new object?[]
            {
                p.ProjectNo, p.Name, p.Status.ToString(), delayed ? "Delayed" : "On track",
                bAmt, rAmt, Math.Max(0, bAmt - rAmt), cAmt, bAmt - cAmt,
                Math.Max(0, D(apInv, p.Id) - D(apPaid, p.Id)), p.PhysicalProgressPct, p.Id,
            };
        }).OrderByDescending(r => (decimal)(r[4] ?? 0m)).ToList();

        return new ReportResult
        {
            Key = "company-performance", Title = "Company Performance",
            Columns = new()
            {
                new("projectNo", "Project No", ColKind.Text, "projects"), C("name", "Project", ColKind.Text),
                C("status", "Status", ColKind.Text), C("health", "Health", ColKind.Text),
                C("billed", "Net Billed", ColKind.Money), C("received", "Received", ColKind.Money), C("ar", "Receivable (AR)", ColKind.Money),
                C("cost", "Actual Cost", ColKind.Money), C("profit", "Profit (billed - cost)", ColKind.Money),
                C("ap", "Payable (AP)", ColKind.Money), C("progress", "Progress %", ColKind.Percent),
                C("projectNoId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    /// <summary>Project Summary - dates, team, status and the headline money per project.</summary>
    private async Task<ReportResult> ProjectSummaryAsync(long? projectId, CancellationToken ct)
    {
        var ids = await ScopeAsync(projectId, ct);
        var projects = await _db.Set<Project>().AsNoTracking().Where(p => ids.Contains(p.Id))
            .Select(p => new
            {
                p.Id, p.ProjectNo, p.Name, p.ClientId, Client = p.Client!.Name,
                Pm = p.ProjectManager != null ? p.ProjectManager.FullName : null,
                Members = p.Members.Count, p.StartDate, p.EndDate, p.Status, p.PhysicalProgressPct,
                Contract = p.RevisedContractValue == 0 ? p.ContractValue : p.RevisedContractValue,
            }).ToListAsync(ct);
        var budget = (await _db.Set<BudgetLine>().Where(l => l.Budget!.IsActive && ids.Contains(l.Budget.ProjectId))
            .Select(l => new { l.Budget!.ProjectId, Amt = l.RevisedAmount }).ToListAsync(ct))
            .GroupBy(x => x.ProjectId).ToDictionary(g => g.Key, g => g.Sum(x => x.Amt));
        var actual = (await _db.Set<CostEntry>().AsNoTracking().Where(e => ids.Contains(e.ProjectId) && !e.IsReversal)
            .Select(e => new { e.ProjectId, Amt = e.Amount }).ToListAsync(ct)).GroupBy(x => x.ProjectId).ToDictionary(g => g.Key, g => g.Sum(x => x.Amt));

        decimal D(Dictionary<long, decimal> m, long k) => m.TryGetValue(k, out var v) ? v : 0;
        var rows = projects.OrderBy(p => p.ProjectNo).Select(p =>
        {
            var b = D(budget, p.Id); var a = D(actual, p.Id);
            return new object?[]
            {
                p.ProjectNo, p.Name, p.Client, p.Pm ?? "—", p.Members, p.StartDate, p.EndDate,
                p.Status.ToString(), p.PhysicalProgressPct, p.Contract, b, a, b - a, p.Id, p.ClientId,
            };
        }).ToList();

        return new ReportResult
        {
            Key = "project-summary", Title = "Project Summary",
            Columns = new()
            {
                new("projectNo", "Project No", ColKind.Text, "projects"), C("name", "Project", ColKind.Text), new("client", "Client", ColKind.Text, "clients"),
                C("pm", "Project Manager", ColKind.Text), C("team", "Team Size", ColKind.Number),
                C("start", "Start", ColKind.Date), C("end", "End", ColKind.Date),
                C("status", "Status", ColKind.Text), C("progress", "Progress %", ColKind.Percent),
                C("contract", "Contract", ColKind.Money), C("budget", "Budget", ColKind.Money),
                C("actual", "Actual", ColKind.Money), C("remaining", "Budget Remaining", ColKind.Money),
                C("projectNoId", "", ColKind.Hidden), C("clientId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    /// <summary>Project Cost Breakdown - the cost-CENTER control view; drill into a center for its cost codes.</summary>
    private async Task<ReportResult> ProjectCostBreakdownAsync(long? projectId, CancellationToken ct)
    {
        var ids = await ScopeAsync(projectId, ct);
        // QA P-6: aggregate per (project, cost CENTER) in SQL via the CostCode→CostCenter navigation —
        // no row-level materialization, no in-memory code→center remapping.
        var alloc = (await _db.Set<BudgetLine>().Where(l => l.Budget!.IsActive && ids.Contains(l.Budget.ProjectId))
            .GroupBy(l => new { l.Budget!.ProjectId, l.CostCode!.CostCenterId })
            .Select(g => new { g.Key.ProjectId, g.Key.CostCenterId, Amt = g.Sum(x => x.RevisedAmount) }).ToListAsync(ct))
            .ToDictionary(x => (x.ProjectId, x.CostCenterId), x => x.Amt);
        var committed = (await _db.Set<PoLine>().Where(l => ids.Contains(l.PurchaseOrder!.ProjectId) && l.PurchaseOrder.Status == DocumentStatus.Approved)
            .GroupBy(l => new { l.PurchaseOrder!.ProjectId, l.CostCode!.CostCenterId })
            .Select(g => new { g.Key.ProjectId, g.Key.CostCenterId, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct))
            .ToDictionary(x => (x.ProjectId, x.CostCenterId), x => x.Amt);
        var relief = (await _db.Set<CostEntry>().Where(e => ids.Contains(e.ProjectId) && !e.IsReversal && e.PoLineId != null)
            .GroupBy(e => new { e.ProjectId, e.CostCode!.CostCenterId })
            .Select(g => new { g.Key.ProjectId, g.Key.CostCenterId, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct))
            .ToDictionary(x => (x.ProjectId, x.CostCenterId), x => x.Amt);
        var actual = (await _db.Set<CostEntry>().Where(e => ids.Contains(e.ProjectId) && !e.IsReversal)
            .GroupBy(e => new { e.ProjectId, e.CostCode!.CostCenterId })
            .Select(g => new { g.Key.ProjectId, g.Key.CostCenterId, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct))
            .ToDictionary(x => (x.ProjectId, x.CostCenterId), x => x.Amt);

        var keys = alloc.Keys.Concat(committed.Keys).Concat(actual.Keys).Distinct().ToList();
        var centerIds = keys.Where(k => k.Item2 != null).Select(k => k.Item2!.Value).Distinct().ToList();
        var pIds = keys.Select(k => k.Item1).Distinct().ToList();
        var centers = (await _db.Set<CostCenter>().AsNoTracking().Where(c => centerIds.Contains(c.Id)).Select(c => new { c.Id, c.Code, c.Name, c.Status }).ToListAsync(ct)).ToDictionary(c => c.Id);
        var pMap = (await _db.Set<Project>().AsNoTracking().Where(p => pIds.Contains(p.Id)).Select(p => new { p.Id, p.ProjectNo }).ToListAsync(ct)).ToDictionary(p => p.Id, p => p.ProjectNo);

        decimal G(Dictionary<(long, long?), decimal> m, (long, long?) k) => m.TryGetValue(k, out var v) ? v : 0;
        var rows = keys.Select(k =>
        {
            var a = G(alloc, k);
            var com = Math.Max(0, G(committed, k) - G(relief, k));
            var act = G(actual, k);
            var used = com + act;
            var center = k.Item2 is { } cid && centers.TryGetValue(cid, out var cv) ? cv : null;
            return new object?[]
            {
                pMap.TryGetValue(k.Item1, out var pn) ? pn : null,
                center == null ? "— Unassigned" : center.Code + " · " + center.Name,
                center?.Status.ToString() ?? "—",
                a, com, act, used, a - used, a > 0 ? Math.Round(used / a * 100, 1) : 0m,
                k.Item1, k.Item2,
            };
        }).OrderBy(r => (string?)r[0]).ThenBy(r => (string?)r[1]).ToList();

        return new ReportResult
        {
            Key = "project-cost-breakdown", Title = "Project Cost Breakdown (by cost center)",
            Columns = new()
            {
                new("projectNo", "Project No", ColKind.Text, "projects"), C("costCenter", "Cost Center", ColKind.Text),
                C("ccStatus", "Center Status", ColKind.Text),
                C("allocation", "Allocation", ColKind.Money), C("committed", "Committed", ColKind.Money), C("actual", "Actual", ColKind.Money),
                C("used", "Committed+Actual", ColKind.Money), C("remaining", "Remaining", ColKind.Money), C("usedPct", "Used %", ColKind.Percent),
                C("projectNoId", "", ColKind.Hidden), C("costCenterId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    /// <summary>Project Profitability - contract plus approved variations against cost split by type.</summary>
    private async Task<ReportResult> ProjectProfitabilityAsync(long? projectId, CancellationToken ct)
    {
        var ids = await ScopeAsync(projectId, ct);
        var projects = await _db.Set<Project>().AsNoTracking().Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.ProjectNo, p.Name, p.ContractValue }).ToListAsync(ct);
        var variations = (await _db.Set<ChangeOrder>().AsNoTracking()
            .Where(c => ids.Contains(c.ProjectId) && c.Status == DocumentStatus.Approved && c.Type == ChangeOrderType.Client)
            .Select(c => new { c.ProjectId, Amt = c.ContractValueDelta }).ToListAsync(ct))
            .GroupBy(x => x.ProjectId).ToDictionary(g => g.Key, g => g.Sum(x => x.Amt));
        var byType = (await _db.Set<CostEntry>().AsNoTracking().Where(e => ids.Contains(e.ProjectId) && !e.IsReversal)
            .Select(e => new { e.ProjectId, e.CostType, Amt = e.Amount }).ToListAsync(ct))
            .GroupBy(x => (x.ProjectId, x.CostType)).ToDictionary(g => g.Key, g => g.Sum(x => x.Amt));

        decimal T(long pid, CostType t) => byType.TryGetValue((pid, t), out var v) ? v : 0;
        var rows = projects.OrderBy(p => p.ProjectNo).Select(p =>
        {
            var vars = variations.TryGetValue(p.Id, out var v) ? v : 0;
            var revised = p.ContractValue + vars;
            var mat = T(p.Id, CostType.Material); var lab = T(p.Id, CostType.Labour);
            var eqp = T(p.Id, CostType.Equipment); var sub = T(p.Id, CostType.Subcontract);
            var ovh = T(p.Id, CostType.Overhead) + T(p.Id, CostType.Other);
            var total = mat + lab + eqp + sub + ovh;
            return new object?[]
            {
                p.ProjectNo, p.Name, p.ContractValue, vars, revised,
                mat, lab, eqp, sub, ovh, total, revised - total,
                revised > 0 ? Math.Round((revised - total) / revised * 100, 1) : 0m, p.Id,
            };
        }).ToList();

        return new ReportResult
        {
            Key = "project-profitability", Title = "Project Profitability",
            Columns = new()
            {
                new("projectNo", "Project No", ColKind.Text, "projects"), C("name", "Project", ColKind.Text),
                C("contract", "Contract (original)", ColKind.Money), C("variations", "Variations (approved)", ColKind.Money), C("revised", "Revised Contract", ColKind.Money),
                C("material", "Material", ColKind.Money), C("labour", "Labour", ColKind.Money), C("equipment", "Equipment", ColKind.Money),
                C("subcontract", "Subcontract", ColKind.Money), C("overhead", "Overhead & Other", ColKind.Money),
                C("totalCost", "Total Cost", ColKind.Money), C("grossProfit", "Gross Profit", ColKind.Money), C("marginPct", "Margin %", ColKind.Percent),
                C("projectNoId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    /// <summary>BOQ vs Actual - the internal estimate per BOQ line against the awarded landed price from sourcing.</summary>
    private async Task<ReportResult> BoqVsActualAsync(long? projectId, CancellationToken ct)
    {
        var ids = await ScopeAsync(projectId, ct);
        var projBoq = await _db.Set<Project>().AsNoTracking()
            .Where(p => ids.Contains(p.Id) && p.SourceQuotationId != null)
            .Select(p => new { p.Id, p.ProjectNo, QuotationId = p.SourceQuotationId!.Value, p.SourceQuotation!.BoqId }).ToListAsync(ct);
        var boqIds = projBoq.Select(x => x.BoqId).Distinct().ToList();
        var lines = await _db.Set<BoqLine>().AsNoTracking().Where(l => boqIds.Contains(l.BoqId))
            .Select(l => new { l.Id, l.BoqId, l.ItemNo, l.Description, l.Quantity, l.Unit }).OrderBy(l => l.BoqId).ThenBy(l => l.ItemNo).ToListAsync(ct);
        var qIds = projBoq.Select(x => x.QuotationId).Distinct().ToList();
        var est = (await _db.Set<QuotationLine>().AsNoTracking().Where(l => qIds.Contains(l.QuotationId) && l.BoqLineId != null)
            .Select(l => new { BoqLineId = l.BoqLineId!.Value, l.UnitCost, l.CostSource }).ToListAsync(ct))
            .GroupBy(x => x.BoqLineId).ToDictionary(g => g.Key, g => g.First());
        var lineIds = lines.Select(l => l.Id).ToList();
        // Awarded landed amount per BOQ line: approved winning bid lines traced via RfqLine.BoqLineId,
        // scaled to landed by the bid's GrandTotal/Total factor (same rule the costing loop uses).
        var awarded = (await _db.Set<VendorQuotationLine>().AsNoTracking()
            .Where(l => l.RfqLineId != null && l.RfqLine!.BoqLineId != null && lineIds.Contains(l.RfqLine.BoqLineId.Value)
                && l.VendorQuotation!.Status == DocumentStatus.Approved && l.VendorQuotation.Rfq!.Status == DocumentStatus.Approved)
            .Select(l => new { BoqLineId = l.RfqLine!.BoqLineId!.Value, l.Amount, VqTotal = l.VendorQuotation!.Total, VqGrand = l.VendorQuotation.GrandTotal }).ToListAsync(ct))
            .GroupBy(x => x.BoqLineId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount * (x.VqTotal > 0 && x.VqGrand > 0 ? x.VqGrand / x.VqTotal : 1m)));

        var rows = lines.Select(l =>
        {
            var pb = projBoq.FirstOrDefault(x => x.BoqId == l.BoqId);
            var e = est.TryGetValue(l.Id, out var ev) ? ev : null;
            var estTotal = e == null ? (decimal?)null : Math.Round(e.UnitCost * l.Quantity, 3);
            var aw = awarded.TryGetValue(l.Id, out var av) ? (decimal?)Math.Round(av, 3) : null;
            return new object?[]
            {
                pb?.ProjectNo, l.ItemNo, l.Description, l.Quantity, l.Unit,
                e?.UnitCost, estTotal, aw,
                estTotal != null && aw != null ? estTotal - aw : null,
                estTotal is { } et && et > 0 && aw != null ? Math.Round((et - aw.Value) / et * 100, 1) : (decimal?)null,
                aw != null ? "RFQ awarded" : (e != null ? e.CostSource.ToString() : "—"),
                pb?.Id,
            };
        }).ToList();

        return new ReportResult
        {
            Key = "boq-vs-actual", Title = "BOQ vs Actual (sourcing outcome per line)",
            Columns = new()
            {
                new("projectNo", "Project No", ColKind.Text, "projects"), C("itemNo", "Item", ColKind.Number), C("description", "Description", ColKind.Text),
                C("qty", "Qty", ColKind.Number), C("unit", "Unit", ColKind.Text),
                C("estUnit", "Est. Unit Cost", ColKind.Money), C("estTotal", "Est. Total", ColKind.Money),
                C("awarded", "Awarded (landed)", ColKind.Money), C("variance", "Variance", ColKind.Money), C("variancePct", "Variance %", ColKind.Percent),
                C("source", "Cost Source", ColKind.Text),
                C("projectNoId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    /// <summary>Quotation Margin Register - value vs internal cost per quotation, with RFQ-costed line coverage.</summary>
    private async Task<ReportResult> QuotationMarginsAsync(DateTime? from, DateTime? to, string? status, CancellationToken ct)
    {
        var st = ParseStatus(status);
        var toEx = EndExclusive(to);
        var q = _db.Set<Quotation>().AsNoTracking().AsQueryable();
        if (st is { } s) q = q.Where(x => x.Status == s);
        if (from is { } f) q = q.Where(x => x.CreatedAtUtc >= f);
        if (toEx is { } t) q = q.Where(x => x.CreatedAtUtc < t);
        // Scope: only a FULL-CONTROL holder sees the whole register (matches the Quotations module, which restricts a
        // plain Quotations.Read user to their own owner chain). Everyone else sees quotations they created OR that are
        // tied to a project they can see — never colleagues' margins.
        if (!(_current.IsSuperAdmin || _current.HasPermission("Projects.FullControl") || _current.HasPermission("Quotations.FullControl")))
        {
            var uid = _current.UserId ?? 0;
            var vis = await VisibleProjectIdsAsync(ct);
            var myQuotes = _db.Set<Project>().Where(p => vis.Contains(p.Id) && p.SourceQuotationId != null).Select(p => p.SourceQuotationId!.Value);
            q = q.Where(x => x.CreatedById == uid || myQuotes.Contains(x.Id));
        }
        var list = await q.OrderByDescending(x => x.Id).Select(x => new
        {
            x.Id, x.QuotationNo, x.ClientId, Client = x.Client!.Name, x.Revision, x.Status, x.CreatedAtUtc,
            Value = x.SubTotal,
            Cost = x.Lines.Sum(l => (decimal?)(l.UnitCost * l.Quantity)) ?? 0,
            RfqCosted = x.Lines.Count(l => l.CostSource == QuotationCostSource.Rfq),
            LineCount = x.Lines.Count,
        }).ToListAsync(ct);

        var rows = list.Select(x => new object?[]
        {
            x.QuotationNo, x.Client, x.CreatedAtUtc, x.Revision, x.Status.ToString(),
            x.Value, x.Cost, x.Value - x.Cost,
            x.Value > 0 ? Math.Round((x.Value - x.Cost) / x.Value * 100, 1) : 0m,
            x.RfqCosted + "/" + x.LineCount,
            x.Id, x.ClientId,
        }).ToList();

        return new ReportResult
        {
            Key = "quotation-margins", Title = "Quotation Margin Register",
            Columns = new()
            {
                new("quotationNo", "Quotation No", ColKind.Text, "quotations"), new("client", "Client", ColKind.Text, "clients"),
                C("date", "Date", ColKind.Date), C("revision", "Rev", ColKind.Number), C("status", "Status", ColKind.Text),
                C("value", "Value (excl. VAT)", ColKind.Money), C("cost", "Internal Cost", ColKind.Money),
                C("margin", "Margin", ColKind.Money), C("marginPct", "Margin %", ColKind.Percent),
                C("rfqCosted", "Lines costed from RFQ", ColKind.Text),
                C("quotationNoId", "", ColKind.Hidden), C("clientId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    /// <summary>Revenue Register - approved client invoices with collections, by month/client/project.</summary>
    private async Task<ReportResult> RevenueAsync(long? projectId, DateTime? from, DateTime? to, CancellationToken ct)
    {
        var ids = await ScopeAsync(projectId, ct);
        var toEx = EndExclusive(to);
        var q = _db.Set<Invoice>().AsNoTracking().Where(i => ids.Contains(i.ProjectId) && i.Status == DocumentStatus.Approved);
        if (from is { } f) q = q.Where(i => i.InvoiceDate >= f);
        if (toEx is { } t) q = q.Where(i => i.InvoiceDate < t);
        var invoices = await q.OrderBy(i => i.InvoiceDate).Select(i => new
        {
            i.Id, i.InvoiceNo, i.InvoiceDate, i.BillingType, i.ProjectId, ProjectNo = i.Project!.ProjectNo,
            i.ClientId, Client = i.Client!.Name, i.NetPayable,
        }).ToListAsync(ct);
        var paid = (await _db.Set<Payment>().AsNoTracking().Where(p => ids.Contains(p.ProjectId) && p.Status == DocumentStatus.Approved)
            .GroupBy(p => p.InvoiceId).Select(g => new { g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).ToDictionary(x => x.Key, x => x.Amt);

        var rows = invoices.Select(i =>
        {
            var pd = paid.TryGetValue(i.Id, out var v) ? v : 0;
            return new object?[]
            {
                i.InvoiceDate.ToString("yyyy-MM"), i.InvoiceNo, i.Client, i.ProjectNo, i.BillingType.ToString(),
                i.NetPayable, pd, Math.Max(0, i.NetPayable - pd),
                i.Id, i.ProjectId, i.ClientId,
            };
        }).ToList();

        return new ReportResult
        {
            Key = "revenue", Title = "Revenue Register",
            Columns = new()
            {
                C("month", "Month", ColKind.Text), new("invoiceNo", "Invoice No", ColKind.Text, "invoices"),
                new("client", "Client", ColKind.Text, "clients"), new("projectNo", "Project", ColKind.Text, "projects"),
                C("type", "Billing Type", ColKind.Text),
                C("net", "Net Billed", ColKind.Money), C("received", "Received", ColKind.Money), C("outstanding", "Outstanding", ColKind.Money),
                C("invoiceNoId", "", ColKind.Hidden), C("projectNoId", "", ColKind.Hidden), C("clientId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    /// <summary>Cash Flow - client receipts vs vendor payments + expenses per month, plus the open PO commitment.</summary>
    private async Task<ReportResult> CashFlowAsync(long? projectId, DateTime? from, DateTime? to, CancellationToken ct)
    {
        var ids = await ScopeAsync(projectId, ct);
        var toEx = EndExclusive(to);

        var inQ = _db.Set<Payment>().AsNoTracking().Where(x => ids.Contains(x.ProjectId) && x.Status == DocumentStatus.Approved);
        if (from is { } f1) inQ = inQ.Where(x => x.ReceivedDate >= f1);
        if (toEx is { } t1) inQ = inQ.Where(x => x.ReceivedDate < t1);
        var ins = await inQ.Select(x => new { Date = x.ReceivedDate, x.Amount }).ToListAsync(ct);

        var vpQ = _db.Set<VendorPayment>().AsNoTracking().Where(v => v.Status == DocumentStatus.Approved && ids.Contains(v.VendorInvoice!.ProjectId));
        if (from is { } f2) vpQ = vpQ.Where(v => v.PaidDate >= f2);
        if (toEx is { } t2) vpQ = vpQ.Where(v => v.PaidDate < t2);
        var vendorOut = await vpQ.Select(v => new { Date = v.PaidDate, v.Amount }).ToListAsync(ct);

        var exQ = _db.Set<Expense>().AsNoTracking().Where(e => ids.Contains(e.ProjectId) && e.Status == DocumentStatus.Approved);
        if (from is { } f3) exQ = exQ.Where(e => e.ExpenseDate >= f3);
        if (toEx is { } t3) exQ = exQ.Where(e => e.ExpenseDate < t3);
        var expenseOut = await exQ.Select(e => new { Date = e.ExpenseDate, e.Amount }).ToListAsync(ct);

        var months = new SortedDictionary<string, (decimal In, decimal Out)>();
        void Add(DateTime d, decimal inAmt, decimal outAmt)
        {
            var k = d.ToString("yyyy-MM");
            months[k] = months.TryGetValue(k, out var v) ? (v.In + inAmt, v.Out + outAmt) : (inAmt, outAmt);
        }
        foreach (var x in ins) Add(x.Date, x.Amount, 0);
        foreach (var x in vendorOut) Add(x.Date, 0, x.Amount);
        foreach (var x in expenseOut) Add(x.Date, 0, x.Amount);

        var rows = new List<object?[]>();
        decimal cum = 0;
        foreach (var kv in months)
        {
            var net = kv.Value.In - kv.Value.Out;
            cum += net;
            rows.Add(new object?[] { kv.Key, kv.Value.In, kv.Value.Out, net, cum });
        }

        // NOTE: the open PO commitment (future money-out) is intentionally NOT appended here — mixing a forward
        // commitment into the historical money-in/out TOTAL and the Group-by-Month view distorts both. It's surfaced
        // as its own figure on Vendor Spend ("Open Commitment") and Project Financials (Committed) instead.

        return new ReportResult
        {
            Key = "cash-flow", Title = "Cash Flow",
            Columns = new()
            {
                C("month", "Month", ColKind.Text),
                C("moneyIn", "Money In", ColKind.Money), C("moneyOut", "Money Out", ColKind.Money),
                C("net", "Net", ColKind.Money), new("cumulative", "Cumulative", ColKind.Money, null, true),
            },
            Rows = rows,
        };
    }

    // ───────────────────────── BI R3: Procurement+ / Cost Center / Custody / Equipment / Vendor pack ─────────────────────────

    /// <summary>Cost Center Transactions - the unified actuals ledger with per-row links to source documents.</summary>
    private async Task<ReportResult> CostCenterTransactionsAsync(long? projectId, DateTime? from, DateTime? to, CancellationToken ct)
    {
        var ids = await ScopeAsync(projectId, ct);
        var toEx = EndExclusive(to);
        var q = _db.Set<CostEntry>().AsNoTracking().Where(e => ids.Contains(e.ProjectId));
        if (from is { } f) q = q.Where(e => e.EntryDate >= f);
        if (toEx is { } t) q = q.Where(e => e.EntryDate < t);
        // QA P-3: bound the fetch — newest 20k transactions (screen shows 2k; a bigger export needs a date filter).
        var list = await q.OrderByDescending(e => e.EntryDate).ThenByDescending(e => e.Id).Take(20000).Select(e => new
        {
            e.Id, e.EntryDate, e.ProjectId, ProjectNo = e.Project!.ProjectNo,
            Code = e.CostCode!.Code, CodeName = e.CostCode.Name, CcId = e.CostCode.CostCenterId,
            e.CostType, e.Source, e.SourceId, e.Amount, e.IsReversal, e.Description,
        }).ToListAsync(ct);
        var centerIds = list.Where(x => x.CcId != null).Select(x => x.CcId!.Value).Distinct().ToList();
        var centers = await _db.Set<CostCenter>().AsNoTracking().Where(c => centerIds.Contains(c.Id)).Select(c => new { c.Id, c.Name }).ToListAsync(ct);
        // Custody entries deep-link to their ASSIGNMENT page, so resolve expense id → assignment id.
        var cuxIds = list.Where(x => x.Source == CostEntrySource.Custody || x.Source == CostEntrySource.CustodyExpense).Select(x => x.SourceId).Distinct().ToList();
        var cuxMap = (await _db.Set<CustodyExpense>().AsNoTracking().Where(x => cuxIds.Contains(x.Id)).Select(x => new { x.Id, x.CustodyAssignmentId }).ToListAsync(ct))
            .ToDictionary(x => x.Id, x => x.CustodyAssignmentId);

        string SourceLabel(CostEntrySource src) => src switch
        {
            CostEntrySource.Expense => "Expense", CostEntrySource.VendorInvoice => "Vendor Invoice",
            CostEntrySource.Custody or CostEntrySource.CustodyExpense => "Custody Expense",
            CostEntrySource.Fuel => "Fuel Log", CostEntrySource.Maintenance => "Maintenance",
            CostEntrySource.Equipment => "Equipment Cost", CostEntrySource.MaterialConsumption => "Material Consumption",
            CostEntrySource.Timesheet => "Timesheet", _ => src.ToString(),
        };
        string? SourceHref(CostEntrySource src, long sid) => src switch
        {
            CostEntrySource.Expense => "expenses/" + sid,
            CostEntrySource.VendorInvoice => "vendor-invoices/" + sid,
            CostEntrySource.Custody or CostEntrySource.CustodyExpense => cuxMap.TryGetValue(sid, out var asg) ? "custody/" + asg : null,
            CostEntrySource.Fuel => "fuel/" + sid,
            CostEntrySource.Maintenance => "maintenance/" + sid,
            CostEntrySource.Equipment => "equipment-costs/" + sid,
            CostEntrySource.MaterialConsumption => "consumption/" + sid,
            CostEntrySource.Timesheet => "timesheets/" + sid,
            _ => null,
        };

        var rows = list.Select(x => new object?[]
        {
            x.EntryDate, x.ProjectNo,
            x.CcId == null ? "—" : (centers.FirstOrDefault(c => c.Id == x.CcId)?.Name ?? "—"),
            x.Code + " · " + x.CodeName, x.CostType.ToString(),
            SourceLabel(x.Source), x.Description, x.Amount, x.IsReversal ? "Reversal" : "",
            x.ProjectId, SourceHref(x.Source, x.SourceId),
        }).ToList();

        return new ReportResult
        {
            Key = "cost-center-transactions", Title = "Cost Center Transactions",
            Columns = new()
            {
                C("date", "Date", ColKind.Date), new("projectNo", "Project", ColKind.Text, "projects"),
                C("costCenter", "Cost Center", ColKind.Text), C("costCode", "Cost Code", ColKind.Text),
                C("type", "Cost Type", ColKind.Text),
                new("sourceDoc", "Source Document", ColKind.Text, "@"), C("description", "Description", ColKind.Text),
                C("amount", "Amount", ColKind.Money), C("reversal", "Reversal", ColKind.Text),
                C("projectNoId", "", ColKind.Hidden), C("sourceDocLink", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    // "Privileged" = sees EVERY holder's custody. Aligned to the Custody module's admin gate (Custody.FullControl):
    // a plain Custody.Read user is NOT privileged and gets only their own custody (as holder or assigner) below.
    private bool CustodyPrivileged() =>
        _current.IsSuperAdmin || _current.HasPermission("Projects.FullControl")
        || _current.HasPermission("Custody.FullControl");

    /// <summary>Custody Summary - who holds company money, how much is spent and what is still available.</summary>
    private async Task<ReportResult> CustodySummaryAsync(CancellationToken ct)
    {
        var uid = _current.UserId ?? 0;
        var q = _db.Set<CustodyAssignment>().AsNoTracking().AsQueryable();
        if (!CustodyPrivileged()) q = q.Where(a => a.AssigneeId == uid || a.AssignerId == uid);
        var list = await q.OrderByDescending(a => a.Id).Select(a => new
        {
            a.Id, a.AssignmentNo, Holder = a.Assignee!.FullName, Assigner = a.Assigner!.FullName,
            ProjectNo = a.Project != null ? a.Project.ProjectNo : null, ScopeCount = a.ScopeProjects.Count,
            a.Purpose, a.Status, a.AssignedAmount, a.SubAssignedAmount, a.SpentAmount, a.ReturnedAmount, a.AvailableAmount,
        }).ToListAsync(ct);

        var rows = list.Select(a => new object?[]
        {
            a.AssignmentNo, a.Holder, a.Assigner,
            a.ProjectNo ?? (a.ScopeCount > 0 ? a.ScopeCount + " projects" : "General"),
            a.Purpose, a.Status.ToString(),
            a.AssignedAmount, a.SubAssignedAmount, a.SpentAmount, a.ReturnedAmount, a.AvailableAmount,
            a.Id,
        }).ToList();

        return new ReportResult
        {
            Key = "custody-summary", Title = "Custody Summary",
            Columns = new()
            {
                new("assignmentNo", "Custody No", ColKind.Text, "custody"), C("holder", "Holder", ColKind.Text), C("assigner", "Assigned By", ColKind.Text),
                C("scope", "Scope", ColKind.Text), C("purpose", "Purpose", ColKind.Text), C("status", "Status", ColKind.Text),
                C("assigned", "Assigned", ColKind.Money), C("subAssigned", "Sub-assigned", ColKind.Money),
                C("spent", "Spent", ColKind.Money), C("returned", "Returned", ColKind.Money), C("available", "Available", ColKind.Money),
                C("assignmentNoId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    /// <summary>Custody Ledger - the append-only movement trail with a running balance per assignment.</summary>
    private async Task<ReportResult> CustodyLedgerAsync(DateTime? from, DateTime? to, long? assignmentId, CancellationToken ct)
    {
        var uid = _current.UserId ?? 0;
        var toEx = EndExclusive(to);
        var q = _db.Set<CustodyEntry>().AsNoTracking().AsQueryable();
        if (!CustodyPrivileged()) q = q.Where(e => e.CustodyAssignment!.AssigneeId == uid || e.CustodyAssignment.AssignerId == uid);
        if (assignmentId is { } aid) q = q.Where(e => e.CustodyAssignmentId == aid);
        if (from is { } f) q = q.Where(e => e.WhenUtc >= f);
        if (toEx is { } t) q = q.Where(e => e.WhenUtc < t);
        var list = await q.OrderBy(e => e.CustodyAssignmentId).ThenBy(e => e.WhenUtc).ThenBy(e => e.Id)
            .Select(e => new
            {
                e.Id, e.CustodyAssignmentId, No = e.CustodyAssignment!.AssignmentNo,
                Holder = e.CustodyAssignment.Assignee!.FullName, e.Type, e.Amount, e.WhenUtc, e.Note, e.ReversesEntryId,
            }).ToListAsync(ct);

        // A reversal moves money the OPPOSITE way of the entry it reverses - resolve those types (they may sit outside the window).
        var typeById = list.ToDictionary(x => x.Id, x => x.Type);
        var missing = list.Where(x => x.Type == CustodyEntryType.Reversal && x.ReversesEntryId != null && !typeById.ContainsKey(x.ReversesEntryId.Value))
            .Select(x => x.ReversesEntryId!.Value).Distinct().ToList();
        if (missing.Count > 0)
            foreach (var m in await _db.Set<CustodyEntry>().AsNoTracking().Where(e => missing.Contains(e.Id)).Select(e => new { e.Id, e.Type }).ToListAsync(ct))
                typeById[m.Id] = m.Type;
        decimal Dir(CustodyEntryType t) => t is CustodyEntryType.Assign or CustodyEntryType.TopUp or CustodyEntryType.Adjustment ? 1m : -1m;

        var rows = new List<object?[]>();
        long curAsg = 0; decimal bal = 0;
        foreach (var x in list)
        {
            if (x.CustodyAssignmentId != curAsg) { curAsg = x.CustodyAssignmentId; bal = 0; }
            var dir = x.Type == CustodyEntryType.Reversal
                ? -(x.ReversesEntryId != null && typeById.TryGetValue(x.ReversesEntryId.Value, out var rt) ? Dir(rt) : 1m)
                : Dir(x.Type);
            var delta = dir * x.Amount;
            bal += delta;
            rows.Add(new object?[]
            {
                x.WhenUtc, x.No, x.Holder, x.Type.ToString(), x.Note,
                delta > 0 ? delta : (decimal?)null, delta < 0 ? -delta : (decimal?)null, bal,
                x.CustodyAssignmentId,
            });
        }

        return new ReportResult
        {
            Key = "custody-ledger", Title = "Custody Ledger",
            Columns = new()
            {
                C("date", "Date", ColKind.Date), new("assignmentNo", "Custody No", ColKind.Text, "custody"), C("holder", "Holder", ColKind.Text),
                C("movement", "Movement", ColKind.Text), C("note", "Note", ColKind.Text),
                C("moneyIn", "In (+)", ColKind.Money), C("moneyOut", "Out (-)", ColKind.Money), new("balance", "Balance (running)", ColKind.Money, null, true),
                C("assignmentNoId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    private bool EquipmentPrivileged() =>
        _current.IsSuperAdmin || _current.HasPermission("Projects.FullControl")
        || _current.HasPermission("Equipment.FullControl") || _current.HasPermission("Equipment.Read");

    /// <summary>Equipment Utilization - hours split, utilization %, internal charge, fuel and maintenance cost.</summary>
    private async Task<ReportResult> EquipmentUtilizationReportAsync(DateTime? from, DateTime? to, CancellationToken ct)
    {
        var toEx = EndExclusive(to);
        var eq = _db.Set<Equipment>().AsNoTracking().AsQueryable();
        if (!EquipmentPrivileged())
        {
            var ids = await VisibleProjectIdsAsync(ct);
            eq = eq.Where(e => e.Allocations.Any(a => ids.Contains(a.ProjectId)));
        }
        var equipment = await eq.OrderBy(e => e.EquipmentCode)
            .Select(e => new { e.Id, e.EquipmentCode, e.Name, Category = e.Category!.Name, e.Status, e.HourlyRate }).ToListAsync(ct);
        var eqIds = equipment.Select(x => x.Id).ToList();

        // QA P-11: no explicit window → default to the last 12 months so the report never materializes
        // the entire daily-log history (the date filter is right there for a wider look-back).
        var uq = _db.Set<EquipmentUtilization>().AsNoTracking().Where(u => eqIds.Contains(u.EquipmentId));
        uq = from is { } f1 ? uq.Where(u => u.LogDate >= f1) : uq.Where(u => u.LogDate >= DateTime.UtcNow.AddMonths(-12));
        if (toEx is { } t1) uq = uq.Where(u => u.LogDate < t1);
        var util = (await uq.Select(u => new { u.EquipmentId, u.WorkingHours, u.IdleHours, u.DowntimeHours, u.BreakdownHours }).ToListAsync(ct))
            .GroupBy(x => x.EquipmentId)
            .ToDictionary(g => g.Key, g => new { W = g.Sum(x => x.WorkingHours), I = g.Sum(x => x.IdleHours), D = g.Sum(x => x.DowntimeHours + x.BreakdownHours) });

        var fq = _db.Set<FuelLog>().AsNoTracking().Where(x => eqIds.Contains(x.EquipmentId) && x.Status == DocumentStatus.Approved);
        if (from is { } f2) fq = fq.Where(x => x.Date >= f2);
        if (toEx is { } t2) fq = fq.Where(x => x.Date < t2);
        var fuel = (await fq.Select(x => new { x.EquipmentId, x.TotalCost }).ToListAsync(ct))
            .GroupBy(x => x.EquipmentId).ToDictionary(g => g.Key, g => g.Sum(x => x.TotalCost));

        var mq = _db.Set<MaintenanceOrder>().AsNoTracking().Where(x => eqIds.Contains(x.EquipmentId) && x.Status == DocumentStatus.Approved);
        if (from is { } f3) mq = mq.Where(x => x.ServiceDate >= f3);
        if (toEx is { } t3) mq = mq.Where(x => x.ServiceDate < t3);
        var maint = (await mq.Select(x => new { x.EquipmentId, x.Cost }).ToListAsync(ct))
            .GroupBy(x => x.EquipmentId).ToDictionary(g => g.Key, g => g.Sum(x => x.Cost));

        var current = (await _db.Set<EquipmentAllocation>().AsNoTracking()
            .Where(a => eqIds.Contains(a.EquipmentId) && a.Status == DocumentStatus.Approved && a.ActualReturnDate == null)
            .Select(a => new { a.EquipmentId, a.AllocationDate, a.ProjectId, ProjectNo = a.Project!.ProjectNo }).ToListAsync(ct))
            .GroupBy(x => x.EquipmentId).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.AllocationDate).First());

        var rows = equipment.Select(e =>
        {
            var u = util.TryGetValue(e.Id, out var uv) ? uv : null;
            var w = u?.W ?? 0; var i = u?.I ?? 0; var d = u?.D ?? 0;
            var totalHrs = w + i + d;
            var cur = current.TryGetValue(e.Id, out var cv) ? cv : null;
            return new object?[]
            {
                e.EquipmentCode, e.Name, e.Category, e.Status.ToString(), cur?.ProjectNo ?? "—",
                w, i, d, totalHrs > 0 ? Math.Round(w / totalHrs * 100, 1) : 0m,
                Math.Round(w * e.HourlyRate, 3),
                fuel.TryGetValue(e.Id, out var fv) ? fv : 0,
                maint.TryGetValue(e.Id, out var mv) ? mv : 0,
                e.Id, cur?.ProjectId,
            };
        }).ToList();

        return new ReportResult
        {
            Key = "equipment-utilization", Title = "Equipment Utilization & Running Cost",
            Columns = new()
            {
                new("code", "Code", ColKind.Text, "equipment"), C("name", "Equipment", ColKind.Text), C("category", "Category", ColKind.Text),
                C("status", "Status", ColKind.Text), new("currentProject", "Current Project", ColKind.Text, "projects"),
                C("working", "Working (h)", ColKind.Number), C("idle", "Idle (h)", ColKind.Number), C("down", "Down (h)", ColKind.Number),
                C("utilPct", "Utilization %", ColKind.Percent), C("charge", "Internal Charge", ColKind.Money),
                C("fuelCost", "Fuel Cost", ColKind.Money), C("maintCost", "Maintenance Cost", ColKind.Money),
                C("codeId", "", ColKind.Hidden), C("currentProjectId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    /// <summary>Equipment Cost by project - fuel + maintenance + periodic equipment charges per equipment × project.</summary>
    private async Task<ReportResult> EquipmentCostReportAsync(long? projectId, DateTime? from, DateTime? to, CancellationToken ct)
    {
        var ids = await ScopeAsync(projectId, ct);
        var toEx = EndExclusive(to);

        var fq = _db.Set<FuelLog>().AsNoTracking().Where(x => x.Status == DocumentStatus.Approved && x.ProjectId != null && ids.Contains(x.ProjectId.Value));
        if (from is { } f1) fq = fq.Where(x => x.Date >= f1);
        if (toEx is { } t1) fq = fq.Where(x => x.Date < t1);
        var fuel = (await fq.Select(x => new { x.EquipmentId, ProjectId = x.ProjectId!.Value, Amt = x.TotalCost }).ToListAsync(ct))
            .GroupBy(x => (x.EquipmentId, x.ProjectId)).ToDictionary(g => g.Key, g => g.Sum(x => x.Amt));

        var mq = _db.Set<MaintenanceOrder>().AsNoTracking().Where(x => x.Status == DocumentStatus.Approved && x.ProjectId != null && ids.Contains(x.ProjectId.Value));
        if (from is { } f2) mq = mq.Where(x => x.ServiceDate >= f2);
        if (toEx is { } t2) mq = mq.Where(x => x.ServiceDate < t2);
        var maint = (await mq.Select(x => new { x.EquipmentId, ProjectId = x.ProjectId!.Value, Amt = x.Cost }).ToListAsync(ct))
            .GroupBy(x => (x.EquipmentId, x.ProjectId)).ToDictionary(g => g.Key, g => g.Sum(x => x.Amt));

        var cq = _db.Set<EquipmentCost>().AsNoTracking().Where(x => x.Status == DocumentStatus.Approved && ids.Contains(x.ProjectId));
        if (from is { } f3) cq = cq.Where(x => x.PeriodTo >= f3);
        if (toEx is { } t3) cq = cq.Where(x => x.PeriodFrom < t3);
        var periodic = (await cq.Select(x => new { x.EquipmentId, x.ProjectId, Amt = x.Amount }).ToListAsync(ct))
            .GroupBy(x => (x.EquipmentId, x.ProjectId)).ToDictionary(g => g.Key, g => g.Sum(x => x.Amt));

        var keys = fuel.Keys.Concat(maint.Keys).Concat(periodic.Keys).Distinct().ToList();
        var eqIds = keys.Select(k => k.Item1).Distinct().ToList();
        var pIds = keys.Select(k => k.Item2).Distinct().ToList();
        var eqMap = await _db.Set<Equipment>().AsNoTracking().Where(e => eqIds.Contains(e.Id)).Select(e => new { e.Id, e.EquipmentCode, e.Name }).ToListAsync(ct);
        var pMap = await _db.Set<Project>().AsNoTracking().Where(p => pIds.Contains(p.Id)).Select(p => new { p.Id, p.ProjectNo }).ToListAsync(ct);

        decimal G(Dictionary<(long, long), decimal> m, (long, long) k) => m.TryGetValue(k, out var v) ? v : 0;
        var rows = keys.Select(k =>
        {
            var e = eqMap.FirstOrDefault(x => x.Id == k.Item1);
            var fv = G(fuel, k); var mv = G(maint, k); var pv = G(periodic, k);
            return new object?[]
            {
                e == null ? "—" : e.EquipmentCode + " · " + e.Name,
                pMap.FirstOrDefault(p => p.Id == k.Item2)?.ProjectNo,
                fv, mv, pv, fv + mv + pv,
                k.Item1, k.Item2,
            };
        }).OrderBy(r => (string?)r[0]).ThenBy(r => (string?)r[1]).ToList();

        return new ReportResult
        {
            Key = "equipment-cost", Title = "Equipment Cost (by project)",
            Columns = new()
            {
                new("equipment", "Equipment", ColKind.Text, "equipment"), new("projectNo", "Project", ColKind.Text, "projects"),
                C("fuelCost", "Fuel", ColKind.Money), C("maintCost", "Maintenance", ColKind.Money), C("periodic", "Periodic Charges", ColKind.Money),
                C("total", "Total", ColKind.Money),
                C("equipmentId", "", ColKind.Hidden), C("projectNoId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    /// <summary>Vendor Spend - orders, invoices, payments, balance owed and open commitment per vendor.</summary>
    private async Task<ReportResult> VendorSpendAsync(DateTime? from, DateTime? to, CancellationToken ct)
    {
        var ids = await VisibleProjectIdsAsync(ct);
        var toEx = EndExclusive(to);

        var pq = _db.Set<PurchaseOrder>().AsNoTracking().Where(p => ids.Contains(p.ProjectId) && p.Status == DocumentStatus.Approved);
        if (from is { } f1) pq = pq.Where(p => p.CreatedAtUtc >= f1);
        if (toEx is { } t1) pq = pq.Where(p => p.CreatedAtUtc < t1);
        var pos = (await pq.Select(p => new { p.VendorId, p.Total }).ToListAsync(ct))
            .GroupBy(x => x.VendorId).ToDictionary(g => g.Key, g => new { Count = g.Count(), Amt = g.Sum(x => x.Total) });

        var iq = _db.Set<VendorInvoice>().AsNoTracking().Where(v => ids.Contains(v.ProjectId) && v.Status == DocumentStatus.Approved);
        if (from is { } f2) iq = iq.Where(v => v.InvoiceDate >= f2);
        if (toEx is { } t2) iq = iq.Where(v => v.InvoiceDate < t2);
        var invoiced = (await iq.Select(v => new { v.VendorId, v.Total }).ToListAsync(ct))
            .GroupBy(x => x.VendorId).ToDictionary(g => g.Key, g => g.Sum(x => x.Total));

        var payq = _db.Set<VendorPayment>().AsNoTracking().Where(v => v.Status == DocumentStatus.Approved && ids.Contains(v.VendorInvoice!.ProjectId));
        if (from is { } f3) payq = payq.Where(v => v.PaidDate >= f3);
        if (toEx is { } t3) payq = payq.Where(v => v.PaidDate < t3);
        var paid = (await payq.Select(v => new { v.VendorInvoice!.VendorId, v.Amount }).ToListAsync(ct))
            .GroupBy(x => x.VendorId).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));

        var vendorIds = pos.Keys.Concat(invoiced.Keys).Concat(paid.Keys).Distinct().ToList();
        var vendors = await _db.Set<Vendor>().AsNoTracking().Where(v => vendorIds.Contains(v.Id)).Select(v => new { v.Id, v.VendorCode, v.Name }).ToListAsync(ct);

        var rows = vendors.OrderBy(v => v.Name).Select(v =>
        {
            var po = pos.TryGetValue(v.Id, out var pv) ? pv : null;
            var inv = invoiced.TryGetValue(v.Id, out var iv) ? iv : 0;
            var pd = paid.TryGetValue(v.Id, out var dv) ? dv : 0;
            return new object?[]
            {
                v.VendorCode, v.Name, po?.Count ?? 0, po?.Amt ?? 0, inv, pd,
                Math.Max(0, inv - pd), Math.Max(0, (po?.Amt ?? 0) - inv),
                v.Id,
            };
        }).ToList();

        return new ReportResult
        {
            Key = "vendor-spend", Title = "Vendor Spend",
            Columns = new()
            {
                C("vendorCode", "Vendor Code", ColKind.Text), new("vendor", "Vendor", ColKind.Text, "vendors"),
                C("poCount", "POs", ColKind.Number), C("poTotal", "Ordered (approved)", ColKind.Money),
                C("invoiced", "Invoiced", ColKind.Money), C("paid", "Paid", ColKind.Money),
                C("outstanding", "Outstanding (AP)", ColKind.Money), C("openCommitment", "Open Commitment", ColKind.Money),
                C("vendorId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    /// <summary>Vendor Comparison - every bid side by side with rank and % above the lowest landed bid.</summary>
    private async Task<ReportResult> VendorComparisonAsync(long? projectId, DateTime? from, DateTime? to, string? status, CancellationToken ct)
    {
        var ids = await ScopeAsync(projectId, ct);
        var st = ParseStatus(status);
        var toEx = EndExclusive(to);
        var q = _db.Set<VendorQuotation>().AsNoTracking().Where(v => v.Rfq!.ProjectId == null || ids.Contains(v.Rfq.ProjectId.Value));
        if (st is { } s) q = q.Where(v => v.Status == s);
        if (from is { } f) q = q.Where(v => v.CreatedAtUtc >= f);
        if (toEx is { } t) q = q.Where(v => v.CreatedAtUtc < t);
        var list = await q.OrderByDescending(v => v.RfqId).Select(v => new
        {
            v.Id, v.RfqId, RfqNo = v.Rfq!.RfqNo, v.VendorId, Vendor = v.Vendor!.Name, v.Status, v.CreatedAtUtc,
            Landed = v.GrandTotal > 0 ? v.GrandTotal : v.Total, v.DeliveryDays, v.WarrantyMonths, v.PaymentTerms,
        }).ToListAsync(ct);

        var pricesByRfq = list.GroupBy(x => x.RfqId)
            .ToDictionary(g => g.Key, g => g.Where(v => v.Landed > 0).Select(v => v.Landed).OrderBy(v => v).ToList());
        var rows = list.Select(x =>
        {
            var prices = pricesByRfq[x.RfqId];
            var lowest = prices.Count > 0 ? prices[0] : 0m;
            var rank = x.Landed > 0 ? prices.IndexOf(x.Landed) + 1 : (int?)null;
            return new object?[]
            {
                x.RfqNo, x.Vendor, x.CreatedAtUtc, x.Status == DocumentStatus.Approved ? "Awarded" : x.Status.ToString(),
                x.Landed, rank,
                x.Landed > 0 && lowest > 0 ? Math.Round((x.Landed - lowest) / lowest * 100, 1) : (decimal?)null,
                x.DeliveryDays, x.WarrantyMonths, x.PaymentTerms,
                x.RfqId, x.VendorId,
            };
        }).ToList();

        return new ReportResult
        {
            Key = "vendor-comparison", Title = "Vendor Comparison (bids per RFQ)",
            Columns = new()
            {
                new("rfqNo", "RFQ No", ColKind.Text, "rfqs"), new("vendor", "Vendor", ColKind.Text, "vendors"),
                C("date", "Bid Date", ColKind.Date), C("status", "Status", ColKind.Text),
                C("landed", "Landed Bid", ColKind.Money), C("rank", "Rank", ColKind.Number), C("aboveLowestPct", "% Above Lowest", ColKind.Percent),
                C("deliveryDays", "Delivery (days)", ColKind.Number), C("warranty", "Warranty (months)", ColKind.Number), C("paymentTerms", "Payment Terms", ColKind.Text),
                C("rfqNoId", "", ColKind.Hidden), C("vendorId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    // ───────────────────────── BI R4: Governance pack ─────────────────────────

    private bool GovernancePrivileged() =>
        _current.IsSuperAdmin || _current.HasPermission("Audit.Read") || _current.HasPermission("Audit.FullControl");

    /// <summary>Approval Analytics - decision speed and backlog per document type.</summary>
    private async Task<ReportResult> ApprovalAnalyticsAsync(long? projectId, DateTime? from, DateTime? to, CancellationToken ct)
    {
        var toEx = EndExclusive(to);
        var q = _db.Set<ApprovalRequest>().AsNoTracking().AsQueryable();
        if (projectId is { } pid) q = q.Where(r => r.ProjectId == pid);
        if (from is { } f) q = q.Where(r => r.CreatedAtUtc >= f);
        if (toEx is { } t) q = q.Where(r => r.CreatedAtUtc < t);
        if (!GovernancePrivileged())
        {
            var vis = await VisibleProjectIdsAsync(ct);
            var uid = _current.UserId ?? 0;
            q = q.Where(r => r.SubmittedById == uid || (r.ProjectId != null && vis.Contains(r.ProjectId.Value)));
        }
        var reqs = await q.Select(r => new
        {
            r.EntityType, r.Status, r.CreatedAtUtc,
            LastDecision = r.Steps.SelectMany(st => st.Decisions).Max(d => (DateTime?)d.DecidedAtUtc),
        }).ToListAsync(ct);

        var now = DateTime.UtcNow;
        var rows = reqs.GroupBy(r => r.EntityType).OrderBy(g => g.Key).Select(g =>
        {
            var done = g.Where(r => (r.Status == ApprovalRequestStatus.Approved || r.Status == ApprovalRequestStatus.Rejected) && r.LastDecision != null).ToList();
            var avgH = done.Count > 0 ? (decimal?)Math.Round((decimal)done.Average(r => (r.LastDecision!.Value - r.CreatedAtUtc).TotalHours), 1) : null;
            var pending = g.Where(r => r.Status == ApprovalRequestStatus.Pending).ToList();
            var oldest = pending.Count > 0 ? (decimal?)Math.Round((decimal)(now - pending.Min(r => r.CreatedAtUtc)).TotalDays, 1) : null;
            return new object?[]
            {
                g.Key, g.Count(), pending.Count,
                g.Count(r => r.Status == ApprovalRequestStatus.Approved),
                g.Count(r => r.Status == ApprovalRequestStatus.Rejected),
                g.Count(r => r.Status == ApprovalRequestStatus.Returned),
                avgH, oldest,
            };
        }).ToList();

        return new ReportResult
        {
            Key = "approval-analytics", Title = "Approval Analytics",
            Columns = new()
            {
                C("docType", "Document Type", ColKind.Text), C("total", "Requests", ColKind.Number),
                C("pending", "Pending", ColKind.Number), C("approved", "Approved", ColKind.Number),
                C("rejected", "Rejected", ColKind.Number), C("returned", "Returned", ColKind.Number),
                C("avgHours", "Avg Decision Time (h)", ColKind.Number), C("oldestPending", "Oldest Pending (days)", ColKind.Number),
            },
            Rows = rows,
        };
    }

    /// <summary>User Activity - logins, record changes and approval decisions per user, from the audit trail.</summary>
    private async Task<ReportResult> UserActivityAsync(DateTime? from, DateTime? to, CancellationToken ct)
    {
        var priv = GovernancePrivileged() || _current.HasPermission("Users.FullControl");
        var uid = _current.UserId ?? 0;
        var toEx = EndExclusive(to);
        var q = _db.Set<AuditLog>().AsNoTracking().Where(a => a.UserId != null);
        if (from is { } f) q = q.Where(a => a.WhenUtc >= f);
        if (toEx is { } t) q = q.Where(a => a.WhenUtc < t);
        if (!priv) q = q.Where(a => a.UserId == uid);
        // QA P-1: aggregate in SQL — never materialize the whole audit table (500k+ rows at scale) into memory.
        var logs = await q.GroupBy(a => a.UserId!.Value).Select(g => new
        {
            UserId = g.Key,
            Logins = g.Count(a => a.Module == "Auth" && a.Action == "Login"),
            Failed = g.Count(a => a.Module == "Auth" && a.Action == "LoginFailed"),
            Created = g.Count(a => a.Action == "Created"),
            Updated = g.Count(a => a.Action == "Updated"),
            Deleted = g.Count(a => a.Action == "Deleted"),
            LastSeen = g.Max(a => a.WhenUtc),
        }).ToListAsync(ct);

        var dq = _db.Set<ApprovalDecision>().AsNoTracking().AsQueryable();
        if (from is { } f2) dq = dq.Where(d => d.DecidedAtUtc >= f2);
        if (toEx is { } t2) dq = dq.Where(d => d.DecidedAtUtc < t2);
        if (!priv) dq = dq.Where(d => d.DeciderId == uid);
        var decisions = await dq.GroupBy(d => d.DeciderId)
            .Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.N, ct);

        var userIds = logs.Select(a => a.UserId).Concat(decisions.Keys).Distinct().ToList();
        var users = (await _db.Set<User>().AsNoTracking().Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, u.UserName, u.FullName }).ToListAsync(ct)).ToDictionary(u => u.Id);

        var byUser = logs.ToDictionary(a => a.UserId);
        var rows = userIds.Select(id =>
        {
            var u = users.TryGetValue(id, out var uv) ? uv : null;
            var mine = byUser.TryGetValue(id, out var lv) ? lv : null;
            return new object?[]
            {
                u?.UserName ?? ("#" + id), u?.FullName,
                mine?.Logins ?? 0, mine?.Failed ?? 0, mine?.Created ?? 0, mine?.Updated ?? 0, mine?.Deleted ?? 0,
                decisions.TryGetValue(id, out var dc) ? dc : 0,
                mine?.LastSeen,
                id,
            };
        }).OrderBy(r => (string?)r[0]).ToList();

        return new ReportResult
        {
            Key = "user-activity", Title = "User Activity",
            Columns = new()
            {
                new("userName", "Username", ColKind.Text, "users"), C("fullName", "Name", ColKind.Text),
                C("logins", "Logins", ColKind.Number), C("failedLogins", "Failed Logins", ColKind.Number),
                C("created", "Created", ColKind.Number), C("updated", "Updated", ColKind.Number), C("deleted", "Deleted", ColKind.Number),
                C("decisions", "Approval Decisions", ColKind.Number), C("lastSeen", "Last Seen", ColKind.Date),
                C("userNameId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    /// <summary>Audit Detail - the raw audit trail with per-row links to the affected records.</summary>
    private async Task<ReportResult> AuditDetailAsync(DateTime? from, DateTime? to, CancellationToken ct)
    {
        var uid = _current.UserId ?? 0;
        var toEx = EndExclusive(to);
        var q = _db.Set<AuditLog>().AsNoTracking().AsQueryable();
        if (from is { } f) q = q.Where(a => a.WhenUtc >= f);
        if (toEx is { } t) q = q.Where(a => a.WhenUtc < t);
        if (!GovernancePrivileged()) q = q.Where(a => a.UserId == uid);
        var list = await q.OrderByDescending(a => a.WhenUtc).Take(10000)
            .Select(a => new { a.WhenUtc, a.UserId, a.Module, a.Action, a.EntityType, a.EntityId, a.IpAddress }).ToListAsync(ct);
        var userIds = list.Where(a => a.UserId != null).Select(a => a.UserId!.Value).Distinct().ToList();
        var users = await _db.Set<User>().AsNoTracking().Where(u => userIds.Contains(u.Id)).Select(u => new { u.Id, u.UserName }).ToListAsync(ct);

        var rows = list.Select(a =>
        {
            var slug = ActivityController.Slug.TryGetValue(a.EntityType ?? "", out var sl) ? sl : null;
            var href = slug != null && long.TryParse(a.EntityId, out var eid) ? slug + "/" + eid : null;
            return new object?[]
            {
                AppTime.Fmt(a.WhenUtc, "yyyy-MM-dd HH:mm"),
                a.UserId == null ? "—" : (users.FirstOrDefault(u => u.Id == a.UserId)?.UserName ?? ("#" + a.UserId)),
                a.Module, a.Action,
                a.EntityType + " #" + a.EntityId,
                a.IpAddress,
                href,
            };
        }).ToList();

        return new ReportResult
        {
            Key = "audit-detail", Title = "Audit Detail",
            Columns = new()
            {
                C("when", "When (Kuwait)", ColKind.Text), C("user", "User", ColKind.Text),
                C("module", "Module", ColKind.Text), C("action", "Action", ColKind.Text),
                new("record", "Record", ColKind.Text, "@"), C("ip", "IP Address", ColKind.Text),
                C("recordLink", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    // ───────────────────────── Custody-transparency enhancement: report pack ─────────────────────────

    private IQueryable<CustodyExpense> CustodyExpScope()
    {
        var q = _db.Set<CustodyExpense>().AsNoTracking().AsQueryable();
        if (!CustodyPrivileged())
        {
            var uid = _current.UserId ?? 0;
            q = q.Where(e => e.CustodyAssignment!.AssigneeId == uid || e.CustodyAssignment.AssignerId == uid);
        }
        return q;
    }

    /// <summary>Custody Transactions - every spend line with full receipt metadata and links.</summary>
    private async Task<ReportResult> CustodyTransactionsAsync(DateTime? from, DateTime? to, string? status, CancellationToken ct)
    {
        var toEx = EndExclusive(to); var st = ParseStatus(status);
        var q = CustodyExpScope();
        if (from is { } f) q = q.Where(e => e.ExpenseDate >= f);
        if (toEx is { } t) q = q.Where(e => e.ExpenseDate < t);
        if (st is { } sv) q = q.Where(e => e.Status == sv);
        var list = await q.OrderByDescending(e => e.ExpenseDate).Take(20000).Select(e => new
        {
            e.Id, e.ExpenseNo, e.ExpenseDate, e.Description, e.Status, e.Amount,
            e.CustodyAssignmentId, No = e.CustodyAssignment!.AssignmentNo, Holder = e.CustodyAssignment.Assignee!.FullName,
            Category = e.Category != null ? e.Category.Name : null, e.VendorId, Vendor = e.Vendor != null ? e.Vendor.Name : null,
            Lines = e.Lines.Select(l => new { l.ProjectId, ProjectNo = l.Project!.ProjectNo, Code = l.CostCode!.Code,
                Cc = l.CostCode.CostCenter != null ? l.CostCode.CostCenter.Name : null, l.Amount,
                Boq = l.BoqLine != null ? "#" + l.BoqLine.ItemNo : null }).ToList(),
            HProjectId = e.ProjectId, HProjectNo = e.Project!.ProjectNo, HCode = e.CostCode!.Code,
            HCc = e.CostCode.CostCenter != null ? e.CostCode.CostCenter.Name : null,
        }).ToListAsync(ct);
        var rows = new List<object?[]>();
        foreach (var e in list)
        {
            var lines = e.Lines.Count > 0 ? e.Lines
                : new[] { new { ProjectId = e.HProjectId, ProjectNo = e.HProjectNo, Code = e.HCode, Cc = e.HCc, e.Amount, Boq = (string?)null } }.ToList();
            foreach (var l in lines)
                rows.Add(new object?[] { e.ExpenseDate, e.ExpenseNo, e.No, e.Holder, e.Description, e.Category ?? "—",
                    l.ProjectNo, l.Cc ?? "—", l.Code, l.Boq ?? "—", e.Vendor ?? "—", l.Amount, e.Status.ToString(),
                    e.CustodyAssignmentId, l.ProjectId, e.VendorId });
        }
        return new ReportResult
        {
            Key = "custody-transactions", Title = "Custody Transactions",
            Columns = new()
            {
                C("date", "Date", ColKind.Date), new("expenseNo", "Transaction", ColKind.Text, "custody"),
                C("custodyNo", "Custody", ColKind.Text), C("holder", "Holder", ColKind.Text),
                C("description", "Description", ColKind.Text), C("category", "Category", ColKind.Text),
                new("projectNo", "Project", ColKind.Text, "projects"), C("costCenter", "Cost Center", ColKind.Text),
                C("costCode", "Cost Code", ColKind.Text), C("boqItem", "BOQ Item", ColKind.Text),
                new("vendor", "Vendor", ColKind.Text, "vendors"), C("amount", "Amount", ColKind.Money), C("status", "Status", ColKind.Text),
                C("expenseNoId", "", ColKind.Hidden), C("projectNoId", "", ColKind.Hidden), C("vendorId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }

    /// <summary>Custody spend grouped by project (true) or cost center (false) - approved lines only.</summary>
    private async Task<ReportResult> CustodyGroupAsync(bool byProject, CancellationToken ct)
    {
        var q = CustodyExpScope().Where(e => e.Status == DocumentStatus.Approved);
        var lines = await q.SelectMany(e => e.Lines.Select(l => new
            { l.ProjectId, ProjectNo = l.Project!.ProjectNo, PName = l.Project.Name,
              CcId = l.CostCode!.CostCenterId, Cc = l.CostCode.CostCenter != null ? l.CostCode.CostCenter.Name : null, l.Amount }))
            .ToListAsync(ct);
        var heads = await q.Where(e => !e.Lines.Any()).Select(e => new
            { e.ProjectId, ProjectNo = e.Project!.ProjectNo, PName = e.Project.Name,
              CcId = e.CostCode!.CostCenterId, Cc = e.CostCode.CostCenter != null ? e.CostCode.CostCenter.Name : null, e.Amount })
            .ToListAsync(ct);
        var all = lines.Concat(heads).ToList();
        var rows = byProject
            ? all.GroupBy(x => new { x.ProjectId, x.ProjectNo, x.PName })
                .Select(g => new object?[] { g.Key.ProjectNo, g.Key.PName, g.Sum(x => x.Amount), g.Key.ProjectId })
                .OrderByDescending(r => (decimal)(r[2] ?? 0m)).ToList()
            : all.GroupBy(x => new { x.CcId, x.Cc })
                .Select(g => new object?[] { g.Key.Cc ?? "—", g.Count(), g.Sum(x => x.Amount) })
                .OrderByDescending(r => (decimal)(r[2] ?? 0m)).ToList();
        return byProject
            ? new ReportResult { Key = "custody-by-project", Title = "Custody Spend by Project",
                Columns = new() { new("projectNo", "Project No", ColKind.Text, "projects"), C("name", "Project", ColKind.Text),
                    C("amount", "Custody Spend", ColKind.Money), C("projectNoId", "", ColKind.Hidden) }, Rows = rows }
            : new ReportResult { Key = "custody-by-cost-center", Title = "Custody Spend by Cost Center",
                Columns = new() { C("costCenter", "Cost Center", ColKind.Text), C("lines", "Spend Lines", ColKind.Number),
                    C("amount", "Custody Spend", ColKind.Money) }, Rows = rows };
    }

    /// <summary>Custody Audit - every approval decision on custody expenses.</summary>
    private async Task<ReportResult> CustodyAuditAsync(DateTime? from, DateTime? to, CancellationToken ct)
    {
        var toEx = EndExclusive(to);
        var expIds = await CustodyExpScope().Select(e => e.Id).ToListAsync(ct);
        var q = _db.Set<ApprovalDecision>().AsNoTracking()
            .Where(d => d.ApprovalStep!.ApprovalRequest!.EntityType == DocTypes.CustodyExpense
                     && expIds.Contains(d.ApprovalStep.ApprovalRequest.EntityId));
        if (from is { } f) q = q.Where(d => d.DecidedAtUtc >= f);
        if (toEx is { } t) q = q.Where(d => d.DecidedAtUtc < t);
        var list = await q.OrderByDescending(d => d.DecidedAtUtc).Take(10000).Select(d => new
        {
            d.DecidedAtUtc, d.Action, Decider = d.Decider!.FullName, d.Comments,
            EntityId = d.ApprovalStep!.ApprovalRequest!.EntityId, Submitter = d.ApprovalStep.ApprovalRequest.SubmittedBy!.FullName,
            SubmittedAt = d.ApprovalStep.ApprovalRequest.CreatedAtUtc,
        }).ToListAsync(ct);
        var exps = (await _db.Set<CustodyExpense>().AsNoTracking().Where(e => expIds.Contains(e.Id))
            .Select(e => new { e.Id, e.ExpenseNo, e.Amount, e.CustodyAssignmentId }).ToListAsync(ct)).ToDictionary(e => e.Id);
        var rows = list.Select(d =>
        {
            var e = exps.TryGetValue(d.EntityId, out var ev) ? ev : null;
            return new object?[] { d.DecidedAtUtc, e?.ExpenseNo ?? ("#" + d.EntityId), e?.Amount,
                d.Submitter, d.SubmittedAt, d.Action.ToString(), d.Decider, d.Comments, e?.CustodyAssignmentId };
        }).ToList();
        return new ReportResult
        {
            Key = "custody-audit", Title = "Custody Audit",
            Columns = new()
            {
                C("decidedAt", "Decided", ColKind.Date), new("expenseNo", "Transaction", ColKind.Text, "custody"),
                C("amount", "Amount", ColKind.Money), C("submittedBy", "Submitted By", ColKind.Text),
                C("submittedAt", "Submitted", ColKind.Date), C("action", "Decision", ColKind.Text),
                C("decidedBy", "Decided By", ColKind.Text), C("comments", "Comments", ColKind.Text),
                C("expenseNoId", "", ColKind.Hidden),
            },
            Rows = rows,
        };
    }
}
