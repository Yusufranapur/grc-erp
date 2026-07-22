using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Services;

/// <summary>
/// Phase 5 — the missing cost-REVERSAL writer. Voiding an approved cost document must take its actuals
/// back out of the project ledger, not delete history.
///
/// Mechanics (dual exclusion — every existing reader stays correct with NO query changes):
///   • the ORIGINAL entry is flagged IsReversal=true → every "!IsReversal" sum drops it immediately;
///   • a NEGATIVE mirror entry (IsReversal=true, ReversesCostEntryId→original) is added for the audit
///     trail — any reader that ever sums without the filter still nets the pair to exactly zero.
/// Nothing is ever deleted; the ledger remains append-only history.
/// </summary>
public static class CostReversal
{
    /// <summary>Reverse every live cost entry a document posted. Returns the number of entries reversed
    /// and the total amount taken back out of the ledger (0 rows is fine — e.g. an unattributed fuel log).</summary>
    public static async Task<(int count, decimal amount)> ReverseAsync(
        IAppDbContext db, CostEntrySource source, long sourceId, string reason, CancellationToken ct)
    {
        var originals = await db.Set<CostEntry>()
            .Where(e => e.Source == source && e.SourceId == sourceId && !e.IsReversal)
            .ToListAsync(ct);
        decimal total = 0;
        foreach (var o in originals)
        {
            o.IsReversal = true; // excluded from every budget/actual sum from this moment
            db.Set<CostEntry>().Add(new CostEntry
            {
                ProjectId = o.ProjectId, CostCodeId = o.CostCodeId, CostType = o.CostType,
                EntryDate = DateTime.UtcNow, Amount = -o.Amount,
                Source = o.Source, SourceId = o.SourceId, SourceLineId = o.SourceLineId,
                VendorId = o.VendorId, PurchaseOrderId = o.PurchaseOrderId, PoLineId = o.PoLineId,
                IsReversal = true, ReversesCostEntryId = o.Id,
                Description = $"VOID — {reason}".Trim(),
            });
            total += o.Amount;
        }
        return (originals.Count, total);
    }

    /// <summary>True when the document's cost entries were already reversed (there are rows, but none live).</summary>
    public static async Task<bool> AlreadyReversedAsync(IAppDbContext db, CostEntrySource source, long sourceId, CancellationToken ct)
        => await db.Set<CostEntry>().AnyAsync(e => e.Source == source && e.SourceId == sourceId, ct)
        && !await db.Set<CostEntry>().AnyAsync(e => e.Source == source && e.SourceId == sourceId && !e.IsReversal, ct);
}
