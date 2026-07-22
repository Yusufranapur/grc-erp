using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Services;

/// <summary>The cost-spine roll-up for a project, computed once and reused by every analytics surface.</summary>
public sealed record FinancialSummary(
    decimal ContractValue, decimal RevisedContractValue, decimal BudgetTotal, decimal Committed, decimal Actual,
    decimal Eac, decimal CostToComplete, decimal ProjectedProfit, decimal MarginPct,
    decimal Billed, decimal Received, decimal Outstanding, decimal RetentionHeld,
    decimal PhysicalProgressPct, decimal FinancialProgressPct);

/// <summary>One slice of a project's pending exposure: money sitting in the approval pipeline, by document kind.</summary>
public sealed record PendingExposureItem(string Kind, int Count, decimal Amount);

/// <summary>
/// Single source of truth for the financial spine (Budget → Committed → Actual → EAC) and the
/// billing/collection figures. The Projects controller and all Phase-8 analytics depend on this so
/// the numbers can never drift between screens.
/// </summary>
public interface IProjectFinancials
{
    Task<decimal> BudgetTotalAsync(long projectId, CancellationToken ct = default);
    Task<decimal> CommittedAsync(long projectId, CancellationToken ct = default);
    Task<decimal> ActualAsync(long projectId, CancellationToken ct = default);
    Task<decimal> BilledAsync(long projectId, CancellationToken ct = default);
    Task<decimal> ReceivedAsync(long projectId, CancellationToken ct = default);
    Task<decimal> RetentionHeldAsync(long projectId, CancellationToken ct = default);
    Task<FinancialSummary?> SummaryAsync(long projectId, CancellationToken ct = default);

    /// <summary>Money awaiting approval (Submitted/UnderReview) that is NOT yet in Committed/Actual —
    /// the true forward exposure of the project. Off-PO invoice lines only (on-PO ones would double-count the PO).</summary>
    Task<List<PendingExposureItem>> PendingExposureAsync(long projectId, CancellationToken ct = default);
}

public sealed class ProjectFinancials : IProjectFinancials
{
    private readonly IAppDbContext _db;
    public ProjectFinancials(IAppDbContext db) => _db = db;

    public async Task<decimal> BudgetTotalAsync(long id, CancellationToken ct = default)
    {
        var b = await _db.Set<Budget>().Include(x => x.Lines).AsNoTracking()
            .Where(x => x.ProjectId == id && x.IsActive).OrderByDescending(x => x.Revision).FirstOrDefaultAsync(ct);
        return b?.Lines.Sum(l => l.RevisedAmount) ?? 0;
    }

    public async Task<decimal> CommittedAsync(long id, CancellationToken ct = default)
    {
        var gross = await _db.Set<PoLine>().Where(l => l.PurchaseOrder!.ProjectId == id && l.PurchaseOrder.Status == DocumentStatus.Approved).SumAsync(l => (decimal?)l.Amount, ct) ?? 0;
        var relief = await _db.Set<CostEntry>().Where(e => e.ProjectId == id && !e.IsReversal && e.PoLineId != null).SumAsync(e => (decimal?)e.Amount, ct) ?? 0;
        return Math.Max(0, gross - relief);
    }

    public async Task<decimal> ActualAsync(long id, CancellationToken ct = default) =>
        await _db.Set<CostEntry>().Where(e => e.ProjectId == id && !e.IsReversal).SumAsync(e => (decimal?)e.Amount, ct) ?? 0;

    public async Task<decimal> BilledAsync(long id, CancellationToken ct = default) =>
        await _db.Set<Invoice>().Where(i => i.ProjectId == id && i.Status == DocumentStatus.Approved).SumAsync(i => (decimal?)i.GrandTotal, ct) ?? 0;

    public async Task<decimal> ReceivedAsync(long id, CancellationToken ct = default) =>
        // Only APPROVED receipts count as money-in (matches the Executive/Finance dashboards and the maker-checker
        // rule) — a Draft or Rejected receipt must never inflate Received / deflate Outstanding.
        await _db.Set<Payment>().Where(x => x.ProjectId == id && x.Status == DocumentStatus.Approved).SumAsync(x => (decimal?)x.Amount, ct) ?? 0;

    public async Task<decimal> RetentionHeldAsync(long id, CancellationToken ct = default)
    {
        // Held = Σ retention withheld on approved invoices − Σ APPROVED retention releases (money already paid back).
        var withheld = await _db.Set<Invoice>().Where(i => i.ProjectId == id && i.Status == DocumentStatus.Approved).SumAsync(i => (decimal?)i.RetentionAmount, ct) ?? 0;
        var released = await _db.Set<RetentionRelease>().Where(r => r.ProjectId == id && r.Status == DocumentStatus.Approved).SumAsync(r => (decimal?)r.Amount, ct) ?? 0;
        return Math.Max(0, withheld - released);
    }

    // Net billed = Σ NetPayable (GrandTotal − retention − advance recovered) — the amount the client actually owes
    // now. Outstanding (AR) is measured against this, NOT gross GrandTotal, so retention/advance don't inflate AR.
    public async Task<decimal> NetBilledAsync(long id, CancellationToken ct = default) =>
        await _db.Set<Invoice>().Where(i => i.ProjectId == id && i.Status == DocumentStatus.Approved).SumAsync(i => (decimal?)i.NetPayable, ct) ?? 0;

    // Submitted + UnderReview = "in the approval pipeline". Draft is not exposure (freely editable/deletable);
    // Approved is already inside Committed/Actual; Rejected/Returned/Cancelled never post.
    private static readonly DocumentStatus[] PendingStatuses = { DocumentStatus.Submitted, DocumentStatus.UnderReview };

    public async Task<List<PendingExposureItem>> PendingExposureAsync(long id, CancellationToken ct = default)
    {
        var items = new List<PendingExposureItem>();

        var poCnt = await _db.Set<PurchaseOrder>().CountAsync(x => x.ProjectId == id && PendingStatuses.Contains(x.Status), ct);
        if (poCnt > 0)
            items.Add(new("Purchase orders", poCnt, await _db.Set<PoLine>()
                .Where(l => l.PurchaseOrder!.ProjectId == id && PendingStatuses.Contains(l.PurchaseOrder.Status))
                .SumAsync(l => (decimal?)l.Amount, ct) ?? 0));

        var expCnt = await _db.Set<Expense>().CountAsync(x => x.ProjectId == id && PendingStatuses.Contains(x.Status), ct);
        if (expCnt > 0)
            items.Add(new("Expenses", expCnt, await _db.Set<Expense>()
                .Where(x => x.ProjectId == id && PendingStatuses.Contains(x.Status)).SumAsync(x => (decimal?)x.Amount, ct) ?? 0));

        // Off-PO lines only: an on-PO invoice line just converts existing commitment into actual — no NEW exposure.
        var viCnt = await _db.Set<VendorInvoice>().CountAsync(x => x.ProjectId == id && PendingStatuses.Contains(x.Status) && x.Lines.Any(l => l.PoLineId == null), ct);
        if (viCnt > 0)
            items.Add(new("Vendor invoices (off-PO)", viCnt, await _db.Set<VendorInvoiceLine>()
                .Where(l => l.PoLineId == null && l.VendorInvoice!.ProjectId == id && PendingStatuses.Contains(l.VendorInvoice.Status))
                .SumAsync(l => (decimal?)l.Amount, ct) ?? 0));

        // Custody: line-split docs count the lines that hit THIS project; legacy line-less docs count the header.
        var cuxLines = await _db.Set<CustodyExpenseLine>()
            .Where(l => l.ProjectId == id && PendingStatuses.Contains(l.CustodyExpense!.Status)).SumAsync(l => (decimal?)l.Amount, ct) ?? 0;
        var cuxHead = await _db.Set<CustodyExpense>()
            .Where(x => x.ProjectId == id && PendingStatuses.Contains(x.Status) && !x.Lines.Any()).SumAsync(x => (decimal?)x.Amount, ct) ?? 0;
        var cuxCnt = await _db.Set<CustodyExpense>()
            .CountAsync(x => PendingStatuses.Contains(x.Status) && (x.Lines.Any(l => l.ProjectId == id) || (!x.Lines.Any() && x.ProjectId == id)), ct);
        if (cuxCnt > 0) items.Add(new("Custody expenses", cuxCnt, cuxLines + cuxHead));

        var eqCnt = await _db.Set<EquipmentCost>().CountAsync(x => x.ProjectId == id && PendingStatuses.Contains(x.Status), ct);
        if (eqCnt > 0)
            items.Add(new("Equipment costs", eqCnt, await _db.Set<EquipmentCost>()
                .Where(x => x.ProjectId == id && PendingStatuses.Contains(x.Status)).SumAsync(x => (decimal?)x.Amount, ct) ?? 0));

        // Fuel/maintenance only post a CostEntry when project-attributed (ProjectId + CostCodeId set).
        var fuelCnt = await _db.Set<FuelLog>().CountAsync(x => x.ProjectId == id && x.CostCodeId != null && PendingStatuses.Contains(x.Status), ct);
        if (fuelCnt > 0)
            items.Add(new("Fuel logs", fuelCnt, await _db.Set<FuelLog>()
                .Where(x => x.ProjectId == id && x.CostCodeId != null && PendingStatuses.Contains(x.Status)).SumAsync(x => (decimal?)x.TotalCost, ct) ?? 0));

        var mntCnt = await _db.Set<MaintenanceOrder>().CountAsync(x => x.ProjectId == id && x.CostCodeId != null && PendingStatuses.Contains(x.Status), ct);
        if (mntCnt > 0)
            items.Add(new("Maintenance orders", mntCnt, await _db.Set<MaintenanceOrder>()
                .Where(x => x.ProjectId == id && x.CostCodeId != null && PendingStatuses.Contains(x.Status)).SumAsync(x => (decimal?)x.Cost, ct) ?? 0));

        return items.Where(i => i.Amount > 0).ToList();
    }

    public async Task<FinancialSummary?> SummaryAsync(long id, CancellationToken ct = default)
    {
        var p = await _db.Set<Project>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return null;
        var budgetTotal = await BudgetTotalAsync(id, ct);
        var committed = await CommittedAsync(id, ct);
        var actual = await ActualAsync(id, ct);
        var eac = actual + committed + Math.Max(0, budgetTotal - committed - actual);
        var billed = await BilledAsync(id, ct);
        var netBilled = await NetBilledAsync(id, ct);
        var received = await ReceivedAsync(id, ct);
        var retention = await RetentionHeldAsync(id, ct);
        var revised = p.RevisedContractValue == 0 ? p.ContractValue : p.RevisedContractValue;
        var profit = revised - eac;
        // Outstanding (AR) = net collectable billed − received (never gross, so retention/advance don't overstate it).
        return new FinancialSummary(p.ContractValue, revised, budgetTotal, committed, actual, eac,
            Math.Max(0, eac - actual), profit, revised > 0 ? Math.Round(profit / revised * 100, 2) : 0,
            billed, received, Math.Max(0, netBilled - received), retention, p.PhysicalProgressPct, p.FinancialProgressPct);
    }
}
