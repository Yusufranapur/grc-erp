using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GRC.Web.Services;

/// <summary>One project's cost-risk picture. Flags are independent; Score ranks severity for the widget.</summary>
public sealed record ProjectRiskRow(
    long Id, string ProjectNo, string Name, string? ClientName, string Status,
    decimal Budget, decimal Committed, decimal Actual, decimal Pending,
    decimal UsedPct, decimal ProgressPct, decimal? Cpi, decimal EacForecast, decimal Vac,
    bool OverBudget, bool PendingOverrun, bool NearBudget, bool BurnAhead, bool Unbudgeted, decimal Score);

/// <summary>
/// Smart cost-risk analysis (2026-07-09, benchmarked on Procore "Over/Under" + EVM CPI practice):
///   • Pending exposure — money in the approval pipeline that Committed/Actual can't see yet.
///   • Burn vs progress — earned value (budget × physical %) against actual cost → CPI; CPI &lt; threshold
///     means the job is burning money faster than it produces work.
///   • Forecast at completion — EAC = Budget ÷ CPI (the standard EVM projection), VAC = Budget − EAC.
/// One analyzer feeds BOTH the executive "Projects at risk" widget and the background PM alert scan,
/// so the dashboard and the notifications can never disagree.
/// Thresholds are AppSettings (no code change to tune): CostRisk.CpiAlertThreshold (default 0.90),
/// CostRisk.MinSpendPct (default 5 — CPI is noise until ~5% of the budget is spent).
/// Track-mode (cost-to-cost) projects are excluded — budget flags are meaningless there by design.
/// </summary>
public interface ICostRiskAnalyzer
{
    Task<(List<ProjectRiskRow> Rows, decimal WarnPct, decimal CpiThreshold)> AnalyzeAsync(
        IReadOnlyCollection<long> projectIds, bool onlyFlagged, CancellationToken ct = default);

    /// <summary>Notify each PM whose active project burns ahead of progress (CPI below threshold). Returns alerts sent.</summary>
    Task<int> RunAlertScanAsync(CancellationToken ct = default);
}

public sealed class CostRiskAnalyzer : ICostRiskAnalyzer
{
    private readonly IAppDbContext _db;
    public CostRiskAnalyzer(IAppDbContext db) => _db = db;

    private static readonly DocumentStatus[] Pend = { DocumentStatus.Submitted, DocumentStatus.UnderReview };
    private static readonly ProjectStatus[] Terminal = { ProjectStatus.Completed, ProjectStatus.Closed, ProjectStatus.Cancelled };

    private async Task<decimal> SettingAsync(string key, decimal fallback, CancellationToken ct)
    {
        var raw = await _db.Set<AppSetting>().AsNoTracking().Where(s => s.Key == key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        return decimal.TryParse(raw, out var v) && v > 0 ? v : fallback;
    }

    public async Task<(List<ProjectRiskRow>, decimal, decimal)> AnalyzeAsync(
        IReadOnlyCollection<long> projectIds, bool onlyFlagged, CancellationToken ct = default)
    {
        var company = await _db.Set<CompanyProfile>().AsNoTracking().OrderBy(x => x.Id)
            .Select(p => new { p.BudgetControlMode, p.BudgetWarnThresholdPct }).FirstOrDefaultAsync(ct);
        var warnPct = Math.Clamp(company?.BudgetWarnThresholdPct is > 0 and <= 100 ? company.BudgetWarnThresholdPct : 80, 1, 100);
        var cpiThreshold = await SettingAsync("CostRisk.CpiAlertThreshold", 0.90m, ct);
        var minSpendPct = await SettingAsync("CostRisk.MinSpendPct", 5m, ct);

        var projects = await _db.Set<Project>().AsNoTracking().Include(p => p.Client)
            .Where(p => projectIds.Contains(p.Id) && !Terminal.Contains(p.Status)).ToListAsync(ct);
        // Track = cost-to-cost job: it is over budget by definition, so risk flags would only be noise.
        bool IsTrack(Project p) => p.CostControlMode == CostControlMode.Track
            || (p.CostControlMode == CostControlMode.Default && company?.BudgetControlMode == CostControlMode.Track);
        projects = projects.Where(p => !IsTrack(p)).ToList();
        var ids = projects.Select(p => p.Id).ToList();
        if (ids.Count == 0) return (new List<ProjectRiskRow>(), warnPct, cpiThreshold);

        // Grouped one-shot aggregates over the whole visible set (same shapes as the Portfolio endpoint).
        var budgetBy = (await _db.Set<BudgetLine>().Where(l => l.Budget!.IsActive && ids.Contains(l.Budget.ProjectId))
            .GroupBy(l => l.Budget!.ProjectId).Select(g => new { g.Key, Amt = g.Sum(x => x.RevisedAmount) }).ToListAsync(ct)).ToDictionary(x => x.Key, x => x.Amt);
        var actualBy = (await _db.Set<CostEntry>().Where(e => ids.Contains(e.ProjectId) && !e.IsReversal)
            .GroupBy(e => e.ProjectId).Select(g => new { g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).ToDictionary(x => x.Key, x => x.Amt);
        var poBy = (await _db.Set<PoLine>().Where(l => ids.Contains(l.PurchaseOrder!.ProjectId) && l.PurchaseOrder.Status == DocumentStatus.Approved)
            .GroupBy(l => l.PurchaseOrder!.ProjectId).Select(g => new { g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).ToDictionary(x => x.Key, x => x.Amt);
        var reliefBy = (await _db.Set<CostEntry>().Where(e => ids.Contains(e.ProjectId) && !e.IsReversal && e.PoLineId != null)
            .GroupBy(e => e.ProjectId).Select(g => new { g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).ToDictionary(x => x.Key, x => x.Amt);
        var pendingBy = await PendingByProjectAsync(ids, ct);

        decimal D(Dictionary<long, decimal> m, long k) => m.TryGetValue(k, out var v) ? v : 0;
        var rows = new List<ProjectRiskRow>();
        foreach (var p in projects)
        {
            var budget = D(budgetBy, p.Id);
            var actual = D(actualBy, p.Id);
            var committed = Math.Max(0, D(poBy, p.Id) - D(reliefBy, p.Id));
            var pending = D(pendingBy, p.Id);
            var usedPct = budget > 0 ? Math.Round((actual + committed) / budget * 100, 1) : 0;
            var progress = p.PhysicalProgressPct;

            // EVM: EV = BAC × %complete; CPI = EV ÷ AC; EAC = BAC ÷ CPI (needs real spend to be meaningful).
            var ev = budget * progress / 100m;
            decimal? cpi = budget > 0 && actual > 0 ? Math.Round(ev / actual, 2) : null;
            var eacForecast = cpi is > 0 ? Math.Round(budget / cpi.Value, 3) : Math.Max(budget, actual + committed);
            var vac = budget - eacForecast;

            var overBudget = budget > 0 && actual + committed > budget + 0.0005m;
            var pendingOverrun = budget > 0 && !overBudget && actual + committed + pending > budget + 0.0005m;
            var nearBudget = budget > 0 && !overBudget && !pendingOverrun && usedPct >= warnPct;
            var burnAhead = budget > 0 && progress < 100 && actual >= budget * minSpendPct / 100m && cpi is { } c && c < cpiThreshold;
            var unbudgeted = budget <= 0 && actual + committed + pending > 0;
            var score = (overBudget ? 3m : 0) + (pendingOverrun ? 2.5m : 0) + (burnAhead ? 2m : 0) + (unbudgeted ? 1.5m : 0) + (nearBudget ? 1m : 0);

            if (onlyFlagged && score == 0) continue;
            rows.Add(new ProjectRiskRow(p.Id, p.ProjectNo, p.Name, p.Client?.Name, p.Status.ToString(),
                budget, committed, actual, pending, usedPct, progress, cpi, eacForecast, vac,
                overBudget, pendingOverrun, nearBudget, burnAhead, unbudgeted, score));
        }
        return (rows.OrderByDescending(r => r.Score).ThenByDescending(r => r.Budget).ToList(), warnPct, cpiThreshold);
    }

    /// <summary>Σ pending (Submitted/UnderReview) money per project across every path that will post on approval.
    /// Mirrors ProjectFinancials.PendingExposureAsync, grouped so the dashboard costs O(sources) queries, not O(projects).</summary>
    private async Task<Dictionary<long, decimal>> PendingByProjectAsync(List<long> ids, CancellationToken ct)
    {
        var total = new Dictionary<long, decimal>();
        void Add(IEnumerable<(long Pid, decimal Amt)> part)
        { foreach (var (pid, amt) in part) total[pid] = (total.TryGetValue(pid, out var v) ? v : 0) + amt; }

        Add((await _db.Set<PoLine>().Where(l => ids.Contains(l.PurchaseOrder!.ProjectId) && Pend.Contains(l.PurchaseOrder.Status))
            .GroupBy(l => l.PurchaseOrder!.ProjectId).Select(g => new { g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).Select(x => (x.Key, x.Amt)));
        Add((await _db.Set<Expense>().Where(x => ids.Contains(x.ProjectId) && Pend.Contains(x.Status))
            .GroupBy(x => x.ProjectId).Select(g => new { g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).Select(x => (x.Key, x.Amt)));
        Add((await _db.Set<VendorInvoiceLine>().Where(l => l.PoLineId == null && ids.Contains(l.VendorInvoice!.ProjectId) && Pend.Contains(l.VendorInvoice.Status))
            .GroupBy(l => l.VendorInvoice!.ProjectId).Select(g => new { g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).Select(x => (x.Key, x.Amt)));
        Add((await _db.Set<CustodyExpenseLine>().Where(l => ids.Contains(l.ProjectId) && Pend.Contains(l.CustodyExpense!.Status))
            .GroupBy(l => l.ProjectId).Select(g => new { g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).Select(x => (x.Key, x.Amt)));
        Add((await _db.Set<CustodyExpense>().Where(x => ids.Contains(x.ProjectId) && Pend.Contains(x.Status) && !x.Lines.Any())
            .GroupBy(x => x.ProjectId).Select(g => new { g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).Select(x => (x.Key, x.Amt)));
        Add((await _db.Set<EquipmentCost>().Where(x => ids.Contains(x.ProjectId) && Pend.Contains(x.Status))
            .GroupBy(x => x.ProjectId).Select(g => new { g.Key, Amt = g.Sum(x => x.Amount) }).ToListAsync(ct)).Select(x => (x.Key, x.Amt)));
        Add((await _db.Set<FuelLog>().Where(x => x.ProjectId != null && ids.Contains(x.ProjectId.Value) && x.CostCodeId != null && Pend.Contains(x.Status))
            .GroupBy(x => x.ProjectId!.Value).Select(g => new { g.Key, Amt = g.Sum(x => x.TotalCost) }).ToListAsync(ct)).Select(x => (x.Key, x.Amt)));
        Add((await _db.Set<MaintenanceOrder>().Where(x => x.ProjectId != null && ids.Contains(x.ProjectId.Value) && x.CostCodeId != null && Pend.Contains(x.Status))
            .GroupBy(x => x.ProjectId!.Value).Select(g => new { g.Key, Amt = g.Sum(x => x.Cost) }).ToListAsync(ct)).Select(x => (x.Key, x.Amt)));
        return total;
    }

    public async Task<int> RunAlertScanAsync(CancellationToken ct = default)
    {
        // Alert only on jobs that are actually running — Planning/OnHold burn nothing new, terminal is history.
        var active = await _db.Set<Project>().AsNoTracking()
            .Where(p => (p.Status == ProjectStatus.Approved || p.Status == ProjectStatus.InProgress) && p.ProjectManagerId != null)
            .Select(p => p.Id).ToListAsync(ct);
        if (active.Count == 0) return 0;
        var (rows, _, cpiThreshold) = await AnalyzeAsync(active, onlyFlagged: true, ct);

        var pmBy = await _db.Set<Project>().AsNoTracking().Where(p => active.Contains(p.Id))
            .Select(p => new { p.Id, p.ProjectManagerId }).ToDictionaryAsync(p => p.Id, p => p.ProjectManagerId, ct);
        const string title = "Cost burn ahead of progress";
        var since = DateTime.UtcNow.AddHours(-24);
        var sent = 0;
        foreach (var r in rows.Where(x => x.BurnAhead))
        {
            if (!pmBy.TryGetValue(r.Id, out var pmId) || pmId is not { } uid) continue;
            // Dedupe on title+project marker within 24h — the numbers in the body change every pass.
            var marker = $"[{r.ProjectNo}]";
            if (await _db.Set<Notification>().AnyAsync(n => n.UserId == uid && n.Title == title && n.Body.Contains(marker) && n.CreatedAtUtc >= since, ct))
                continue;
            _db.Set<Notification>().Add(new Notification
            {
                UserId = uid, Title = title,
                Body = $"{marker} {r.Name}: physical progress is {r.ProgressPct:0.#}% but {r.UsedPct:0.#}% of the budget is already used (CPI {r.Cpi:0.00}, alert below {cpiThreshold:0.00}). " +
                       $"At this efficiency the forecast cost at completion is {r.EacForecast:0.###} KD against a budget of {r.Budget:0.###} KD ({r.Vac:0.###} KD variance). " +
                       "Review progress reporting, remaining work, or raise a Change Order.",
                Link = DeepLinks.For("Project", r.Id) ?? "#projects", Type = NotificationType.Alert, EmailEligible = true, CreatedAtUtc = DateTime.UtcNow,
            });
            sent++;
        }
        if (sent > 0) await _db.SaveChangesAsync(ct);
        return sent;
    }
}

/// <summary>Background timer for the burn-vs-progress alert scan (every 6 hours; cheap grouped queries).</summary>
public sealed class CostRiskScanHostedService : BackgroundService
{
    private readonly IServiceProvider _sp;
    private readonly ILogger<CostRiskScanHostedService> _log;
    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);
    public CostRiskScanHostedService(IServiceProvider sp, ILogger<CostRiskScanHostedService> log) { _sp = sp; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(45), stoppingToken); } catch { return; } // let startup + migrations finish
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _sp.CreateScope();
                var risk = scope.ServiceProvider.GetRequiredService<ICostRiskAnalyzer>();
                var n = await risk.RunAlertScanAsync(stoppingToken);
                if (n > 0) _log.LogInformation("Cost-risk scan: alerted {Count} project manager(s) about burn ahead of progress.", n);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogError(ex, "Cost-risk scan pass failed."); }
            try { await Task.Delay(Interval, stoppingToken); } catch { break; }
        }
    }
}
