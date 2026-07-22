using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Services;

/// <summary>Which control stage a money document hits: a PO commits budget; everything else spends it.</summary>
public enum BudgetStage { Commitment = 1, Actual = 2 }

/// <summary>
/// THE single budget-control gate (Phase 1 of the workflow-architecture rework). Every money path —
/// PO, Vendor Invoice (off-PO lines), Expense, Equipment Cost, Timesheet, Material Consumption, Fuel,
/// Maintenance — must pass CheckAsync before its cost is committed/posted.
///
/// Control model: Cost Center = allocation + gate; Cost Code = detail. A center's figures are DERIVED
/// live from the same sources the ledger uses (no drift):
///   Allocated  = Σ active-budget BudgetLine.RevisedAmount whose cost code belongs to the center
///   Committed  = Σ approved PoLine.Amount (codes in center) − Σ CostEntry relief (PoLineId != null)
///   Consumed   = Σ CostEntry.Amount (!IsReversal, codes in center)
///   Available  = Allocated − Committed − Consumed
/// A cost code with no center yet (legacy data) is treated as belonging to the project's "General" center.
///
/// Policy (redesigned 2026-07-08 after benchmarking SAP PS / Oracle Fusion / Procore — user-approved):
///   • The gate works at COST-CENTER level only (SAP checks WBS elements, not the finest cell) — cost
///     TYPE is a reporting dimension and never blocks.
///   • Graduated control (Oracle levels): Block = hard stop past 100% · Advisory = allow + notify the
///     PM · Track = record only (cost-to-cost / cost-plus jobs). Company-wide default on the profile;
///     each project may override (Project.CostControlMode).
///   • Tolerance band (SAP): when a center passes the configurable warn threshold (default 80%), the
///     PM gets a bell notification — fired only when THIS transaction crosses the line (no spam).
///   • A project with NO budget is never stopped — the spend posts and the PM is alerted that
///     unbudgeted costs are accumulating (Procore model). Frozen/Closed centers still block (an
///     explicit admin action outranks Advisory).
///   • Super Admin retains the system-wide override.
/// </summary>
public interface IBudgetGuard
{
    /// <summary>Returns null when the spend is allowed, else a human-readable refusal. Read-only.</summary>
    /// <param name="excludePurchaseOrderId">For Commitment checks: the PO being approved (its own lines must not double-count as existing commitment).</param>
    Task<string?> CheckAsync(long projectId, IReadOnlyCollection<(long CostCodeId, decimal Amount)> lines, BudgetStage stage,
        bool isSuperAdmin, long? excludePurchaseOrderId = null, CancellationToken ct = default);

    /// <summary>Get-or-create the project's auto "General" cost center (CC-01).</summary>
    Task<CostCenter> EnsureGeneralAsync(long projectId, CancellationToken ct = default);

    /// <summary>Per-center live figures for the project (drives the Hub UI).</summary>
    Task<List<CostCenterFigures>> FiguresAsync(long projectId, CancellationToken ct = default);
}

public sealed record CostCenterFigures(long Id, string Code, string Name, long? ParentCostCenterId, string Status,
    bool IsAutoCreated, int CostCodeCount, decimal Allocated, decimal Committed, decimal Consumed, decimal Available);

public sealed class BudgetGuard : IBudgetGuard
{
    private readonly IAppDbContext _db;
    public BudgetGuard(IAppDbContext db) => _db = db;

    private const string GeneralName = "General";

    public async Task<string?> CheckAsync(long projectId, IReadOnlyCollection<(long CostCodeId, decimal Amount)> lines, BudgetStage stage,
        bool isSuperAdmin, long? excludePurchaseOrderId = null, CancellationToken ct = default)
    {
        if (lines is null || lines.Count == 0 || lines.Sum(l => l.Amount) <= 0) return null;
        if (isSuperAdmin) return null; // system-wide override, consistent with the approval engine's SoD override

        // Effective control mode: the project's own setting wins; Default inherits the company profile.
        var project = await _db.Set<Project>().AsNoTracking()
            .Where(p => p.Id == projectId)
            .Select(p => new { p.ProjectNo, p.Name, p.ProjectManagerId, p.CostControlMode }).FirstOrDefaultAsync(ct);
        var company = await _db.Set<CompanyProfile>().AsNoTracking().OrderBy(x => x.Id)
            .Select(p => new { p.BudgetControlMode, p.BudgetWarnThresholdPct }).FirstOrDefaultAsync(ct);
        var mode = project?.CostControlMode is { } pm && pm != CostControlMode.Default ? pm
            : company?.BudgetControlMode is CostControlMode.Advisory or CostControlMode.Track ? company.BudgetControlMode
            : CostControlMode.Block;
        if (mode == CostControlMode.Track) return null;    // cost-to-cost job: record everything, never interfere
        var warnPct = Math.Clamp(company?.BudgetWarnThresholdPct is > 0 and <= 100 ? company.BudgetWarnThresholdPct : 80, 1, 100);

        // No active budget → don't stop the work (Procore model): the cost posts and the PM is alerted once a day.
        var budget = await _db.Set<Budget>().Include(b => b.Lines).AsNoTracking()
            .Where(b => b.ProjectId == projectId && b.IsActive).OrderByDescending(b => b.Revision).FirstOrDefaultAsync(ct);
        if (budget is null || budget.Lines.Count == 0)
        {
            await NotifyPmAsync(project?.ProjectManagerId, "Unbudgeted project spending",
                $"Costs/commitments are being recorded on {project?.ProjectNo} · {project?.Name}, which has NO budget yet — nothing is being controlled. Set up the budget from the Project Hub.",
                dedupeHours: 24, ct, DeepLinks.For("Project", projectId));
            return null;
        }

        // Resolve every involved cost code to its center; null/unassigned codes count as the General center.
        var codeIds = lines.Select(l => l.CostCodeId).Distinct().ToList();
        var codeToCenter = await _db.Set<CostCode>().AsNoTracking().Where(c => codeIds.Contains(c.Id))
            .Select(c => new { c.Id, c.CostCenterId }).ToDictionaryAsync(c => c.Id, c => c.CostCenterId, ct);
        var centers = await _db.Set<CostCenter>().AsNoTracking().Where(c => c.ProjectId == projectId).ToListAsync(ct);
        var general = centers.FirstOrDefault(c => c.IsAutoCreated) ?? centers.FirstOrDefault(c => c.Name == GeneralName);
        long? CenterOf(long codeId) => (codeToCenter.TryGetValue(codeId, out var cc) ? cc : null) ?? general?.Id;

        // Frozen/Closed centers block regardless of amount.
        foreach (var g in lines.GroupBy(l => CenterOf(l.CostCodeId)))
        {
            var center = centers.FirstOrDefault(c => c.Id == g.Key);
            if (center is not null && center.Status != CostCenterStatus.Active)
                return $"Cost Center {center.Code} · {center.Name} is {center.Status} — no new transactions are allowed on it.";
        }

        // Live figures per involved center (same formulas as the ledger/PO gate — see class doc).
        var projectCodes = await _db.Set<CostCode>().AsNoTracking().Where(c => c.ProjectId == projectId)
            .Select(c => new { c.Id, c.CostCenterId }).ToListAsync(ct);
        var codesByCenter = projectCodes.GroupBy(c => c.CostCenterId ?? general?.Id ?? 0L)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Id).ToHashSet());

        var over = new List<string>();
        foreach (var g in lines.GroupBy(l => CenterOf(l.CostCodeId)))
        {
            var centerId = g.Key;
            var need = g.Sum(l => l.Amount);
            var center = centers.FirstOrDefault(c => c.Id == centerId);
            var centerCodes = centerId is not null && codesByCenter.TryGetValue(centerId.Value, out var set) ? set : g.Select(l => l.CostCodeId).ToHashSet();

            var allocated = budget.Lines.Where(l => centerCodes.Contains(l.CostCodeId)).Sum(l => l.RevisedAmount);
            var consumed = await _db.Set<CostEntry>().Where(e => e.ProjectId == projectId && !e.IsReversal && centerCodes.Contains(e.CostCodeId)).SumAsync(e => (decimal?)e.Amount, ct) ?? 0;
            var gross = await _db.Set<PoLine>().Where(l => l.PurchaseOrder!.ProjectId == projectId && l.PurchaseOrder.Status == DocumentStatus.Approved
                    && (excludePurchaseOrderId == null || l.PurchaseOrderId != excludePurchaseOrderId) && centerCodes.Contains(l.CostCodeId))
                .SumAsync(l => (decimal?)l.Amount, ct) ?? 0;
            var relief = await _db.Set<CostEntry>().Where(e => e.ProjectId == projectId && !e.IsReversal && e.PoLineId != null && centerCodes.Contains(e.CostCodeId)).SumAsync(e => (decimal?)e.Amount, ct) ?? 0;
            var committed = Math.Max(0, gross - relief);
            var available = allocated - committed - consumed;
            var label = center is null ? "General (unassigned codes)" : center.Code + " · " + center.Name;

            if (need > available + 0.0005m)
            {
                var msg = $"Cost Center {label}: needs {need:0.###} KD but only {(available < 0 ? 0 : available):0.###} KD is available (allocated {allocated:0.###} − committed {committed:0.###} − spent {consumed:0.###})";
                if (mode == CostControlMode.Block) { over.Add(msg); continue; }
                // Advisory: allow, but the PM hears about it (crossing 100% is always notified).
                await NotifyPmAsync(project?.ProjectManagerId, "Cost center OVER budget (advisory)",
                    $"{project?.ProjectNo} · {project?.Name}: {msg}. The document was allowed because this project runs in Advisory mode.",
                    dedupeHours: 4, ct, DeepLinks.For("Project", projectId));
                continue;
            }

            // Tolerance band (SAP-style): notify the PM when THIS transaction pushes the center past the
            // warn threshold — fires only on the crossing, so it can't spam.
            if (allocated > 0)
            {
                var usedBefore = (consumed + committed) / allocated * 100m;
                var usedAfter = (consumed + committed + need) / allocated * 100m;
                if (usedBefore < warnPct && usedAfter >= warnPct)
                    await NotifyPmAsync(project?.ProjectManagerId, "Cost center nearing its budget",
                        $"{project?.ProjectNo} · {project?.Name}: Cost Center {label} is now at {Math.Round(usedAfter)}% of its allocation ({allocated:0.###} KD). Review remaining work or raise a Change Order.",
                        dedupeHours: 0, ct, DeepLinks.For("Project", projectId));
            }
        }
        return over.Count == 0 ? null
            : "Over budget — raise a Change Order, reallocate budget between cost centers, or have an administrator approve. " + string.Join("; ", over);
    }

    /// <summary>Bell notification to the project manager (best-effort; deduped by identical title+recency so
    /// repeated documents don't flood the inbox). No-op when the project has no PM.</summary>
    private async Task NotifyPmAsync(long? pmId, string title, string body, int dedupeHours, CancellationToken ct, string? link = null)
    {
        if (pmId is not { } uid) return;
        if (dedupeHours > 0)
        {
            var since = DateTime.UtcNow.AddHours(-dedupeHours);
            if (await _db.Set<Notification>().AnyAsync(n => n.UserId == uid && n.Title == title && n.Body == body && n.CreatedAtUtc >= since, ct))
                return;
        }
        _db.Set<Notification>().Add(new Notification
        {
            UserId = uid, Title = title, Body = body, Link = link ?? "#budgets",
            Type = NotificationType.Alert, EmailEligible = true, CreatedAtUtc = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync(ct);
    }

    public async Task<CostCenter> EnsureGeneralAsync(long projectId, CancellationToken ct = default)
    {
        var existing = await _db.Set<CostCenter>().Where(c => c.ProjectId == projectId)
            .OrderByDescending(c => c.IsAutoCreated).ThenBy(c => c.Id).FirstOrDefaultAsync(c => c.IsAutoCreated || c.Name == GeneralName, ct);
        if (existing is not null) return existing;
        var count = await _db.Set<CostCenter>().CountAsync(c => c.ProjectId == projectId, ct);
        var cc = new CostCenter { ProjectId = projectId, Code = $"CC-{count + 1:00}", Name = GeneralName, IsAutoCreated = true, Status = CostCenterStatus.Active };
        _db.Set<CostCenter>().Add(cc);
        await _db.SaveChangesAsync(ct);
        return cc;
    }

    public async Task<List<CostCenterFigures>> FiguresAsync(long projectId, CancellationToken ct = default)
    {
        var centers = await _db.Set<CostCenter>().AsNoTracking().Where(c => c.ProjectId == projectId).OrderBy(c => c.Code).ToListAsync(ct);
        var general = centers.FirstOrDefault(c => c.IsAutoCreated) ?? centers.FirstOrDefault(c => c.Name == GeneralName);
        var budget = await _db.Set<Budget>().Include(b => b.Lines).AsNoTracking()
            .Where(b => b.ProjectId == projectId && b.IsActive).OrderByDescending(b => b.Revision).FirstOrDefaultAsync(ct);
        var codes = await _db.Set<CostCode>().AsNoTracking().Where(c => c.ProjectId == projectId)
            .Select(c => new { c.Id, c.CostCenterId }).ToListAsync(ct);
        // One pass over the ledger/PO data, grouped per cost code, then rolled up per center.
        var consumedByCode = await _db.Set<CostEntry>().Where(e => e.ProjectId == projectId && !e.IsReversal)
            .GroupBy(e => e.CostCodeId).Select(g => new { Code = g.Key, Amt = g.Sum(x => x.Amount) }).ToDictionaryAsync(x => x.Code, x => x.Amt, ct);
        var grossByCode = await _db.Set<PoLine>().Where(l => l.PurchaseOrder!.ProjectId == projectId && l.PurchaseOrder.Status == DocumentStatus.Approved)
            .GroupBy(l => l.CostCodeId).Select(g => new { Code = g.Key, Amt = g.Sum(x => x.Amount) }).ToDictionaryAsync(x => x.Code, x => x.Amt, ct);
        var reliefByCode = await _db.Set<CostEntry>().Where(e => e.ProjectId == projectId && !e.IsReversal && e.PoLineId != null)
            .GroupBy(e => e.CostCodeId).Select(g => new { Code = g.Key, Amt = g.Sum(x => x.Amount) }).ToDictionaryAsync(x => x.Code, x => x.Amt, ct);

        decimal D(Dictionary<long, decimal> m, long k) => m.TryGetValue(k, out var v) ? v : 0;
        var rows = new List<CostCenterFigures>();
        foreach (var center in centers)
        {
            var myCodes = codes.Where(c => (c.CostCenterId ?? general?.Id) == center.Id).Select(c => c.Id).ToHashSet();
            var allocated = budget?.Lines.Where(l => myCodes.Contains(l.CostCodeId)).Sum(l => l.RevisedAmount) ?? 0;
            var consumed = myCodes.Sum(c => D(consumedByCode, c));
            var committed = Math.Max(0, myCodes.Sum(c => D(grossByCode, c)) - myCodes.Sum(c => D(reliefByCode, c)));
            rows.Add(new CostCenterFigures(center.Id, center.Code, center.Name, center.ParentCostCenterId, center.Status.ToString(),
                center.IsAutoCreated, myCodes.Count, allocated, committed, consumed, allocated - committed - consumed));
        }
        return rows;
    }
}
