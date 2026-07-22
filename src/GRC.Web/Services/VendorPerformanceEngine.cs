using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Services;

/// <summary>One row of the vendor scorecard (RFQ Phase 4) — every figure computed live from the trail.</summary>
public record VendorPerf(long VendorId, string VendorCode, string Name, decimal ManualRating,
    int Invited, int Responded, decimal ResponseRatePct, decimal? AvgTurnaroundDays,
    int QuotesSubmitted, int QuotesAwarded, decimal WinRatePct, decimal? PriceIndexPct,
    int DeliveriesJudged, decimal? OnTimePct, decimal AwardedLast12M, decimal Score);

/// <summary>
/// Vendor performance model (RFQ Phase 4). Rolling metrics COMPUTED on demand from the sourcing and
/// delivery trail — no stored score, no background job, nothing to go stale:
///   response rate    = responded invites / sent invites
///   avg turnaround   = mean(SentAtUtc → RespondedAtUtc) in days
///   win rate         = awarded quotes / quotes submitted
///   price index      = mean % above the lowest landed bid on RFQs the vendor bid on (0% = always cheapest)
///   on-time delivery = first approved GRN received by the RFQ's RequiredDeliveryDate (RFQ-awarded POs only)
///   awarded (12 mo)  = Σ approved PO totals created in the last 365 days
///   score (0–5)      = 40% response + 30% price + 30% on-time — a SUGGESTION shown next to the manual Rating,
///                      never written back automatically. Legs with no data score neutral (half marks) so a
///                      brand-new vendor isn't punished with a zero.
/// </summary>
public static class VendorPerformanceEngine
{
    public static async Task<List<VendorPerf>> ComputeAsync(IAppDbContext db, long? vendorId, CancellationToken ct)
    {
        var vendors = await db.Set<Vendor>().AsNoTracking().Where(v => vendorId == null || v.Id == vendorId).ToListAsync(ct);
        var vIds = vendors.Select(v => v.Id).ToList();

        var invites = await db.Set<RfqVendor>().AsNoTracking().Where(x => vIds.Contains(x.VendorId) && x.Sent)
            .Select(x => new { x.VendorId, x.Responded, x.SentAtUtc, x.RespondedAtUtc }).ToListAsync(ct);
        var quotes = await db.Set<VendorQuotation>().AsNoTracking().Where(q => vIds.Contains(q.VendorId))
            .Select(q => new { q.VendorId, q.RfqId, q.Status, Landed = q.GrandTotal > 0 ? q.GrandTotal : q.Total }).ToListAsync(ct);
        // The price benchmark is the lowest landed bid per RFQ across ALL vendors, not just the requested one.
        var rfqIds = quotes.Select(q => q.RfqId).Distinct().ToList();
        var lowestByRfq = (await db.Set<VendorQuotation>().AsNoTracking()
                .Where(q => rfqIds.Contains(q.RfqId))
                .Select(q => new { q.RfqId, Landed = q.GrandTotal > 0 ? q.GrandTotal : q.Total }).ToListAsync(ct))
            .Where(x => x.Landed > 0).GroupBy(x => x.RfqId).ToDictionary(g => g.Key, g => g.Min(x => x.Landed));
        var since = DateTime.UtcNow.AddDays(-365);
        var pos = await db.Set<PurchaseOrder>().AsNoTracking()
            .Where(p => vIds.Contains(p.VendorId) && p.Status == DocumentStatus.Approved)
            .Select(p => new { p.Id, p.VendorId, p.Total, p.CreatedAtUtc,
                RequiredDate = p.VendorQuotation != null && p.VendorQuotation.Rfq != null ? p.VendorQuotation.Rfq.RequiredDeliveryDate : null }).ToListAsync(ct);
        var poIds = pos.Where(p => p.RequiredDate != null).Select(p => p.Id).ToList();
        var firstGrn = (await db.Set<GoodsReceipt>().AsNoTracking()
                .Where(g => poIds.Contains(g.PurchaseOrderId) && g.Status == DocumentStatus.Approved)
                .Select(g => new { g.PurchaseOrderId, g.ReceivedDate }).ToListAsync(ct))
            .GroupBy(g => g.PurchaseOrderId).ToDictionary(g => g.Key, g => g.Min(x => x.ReceivedDate));

        // QA P-7: pre-group everything by VendorId once — the per-vendor loop must not re-scan the full
        // invite/quote/PO lists (O(vendors × rows) becomes O(rows) with dictionary lookups).
        var invitesByVendor = invites.GroupBy(i => i.VendorId).ToDictionary(g => g.Key, g => g.ToList());
        var quotesByVendor = quotes.GroupBy(q => q.VendorId).ToDictionary(g => g.Key, g => g.ToList());
        var posByVendor = pos.GroupBy(p => p.VendorId).ToDictionary(g => g.Key, g => g.ToList());

        var rows = new List<VendorPerf>();
        foreach (var v in vendors)
        {
            var inv = invitesByVendor.TryGetValue(v.Id, out var iv) ? iv : new();
            var responded = inv.Count(i => i.Responded);
            var respPct = inv.Count > 0 ? Math.Round(responded * 100m / inv.Count, 1) : 0;
            var turns = inv.Where(i => i.SentAtUtc != null && i.RespondedAtUtc != null)
                .Select(i => (decimal)(i.RespondedAtUtc!.Value - i.SentAtUtc!.Value).TotalDays).Where(d => d >= 0).ToList();
            var q = quotesByVendor.TryGetValue(v.Id, out var qv) ? qv : new();
            var awardedQ = q.Count(x => x.Status == DocumentStatus.Approved);
            var winPct = q.Count > 0 ? Math.Round(awardedQ * 100m / q.Count, 1) : 0;
            var premiums = q.Where(x => x.Landed > 0 && lowestByRfq.TryGetValue(x.RfqId, out var low) && low > 0)
                .Select(x => (x.Landed - lowestByRfq[x.RfqId]) / lowestByRfq[x.RfqId] * 100m).ToList();
            var myPos = posByVendor.TryGetValue(v.Id, out var pv) ? pv : new();
            var judged = myPos.Where(p => p.RequiredDate != null && firstGrn.ContainsKey(p.Id)).ToList();
            var onTime = judged.Count(p => firstGrn[p.Id].Date <= p.RequiredDate!.Value.Date);
            var awarded12 = myPos.Where(p => p.CreatedAtUtc >= since).Sum(p => p.Total);

            var respLeg = inv.Count > 0 ? respPct / 100m : 0.5m;
            var priceLeg = premiums.Count > 0 ? Math.Max(0, 1 - (premiums.Average() / 25m)) : 0.5m;   // ≥25% premium = zero marks
            var timeLeg = judged.Count > 0 ? (decimal)onTime / judged.Count : 0.5m;
            var score = Math.Round((respLeg * 0.4m + priceLeg * 0.3m + timeLeg * 0.3m) * 5, 1);

            rows.Add(new VendorPerf(v.Id, v.VendorCode, v.Name, v.Rating,
                inv.Count, responded, respPct, turns.Count > 0 ? Math.Round(turns.Average(), 1) : null,
                q.Count, awardedQ, winPct, premiums.Count > 0 ? Math.Round(premiums.Average(), 1) : null,
                judged.Count, judged.Count > 0 ? Math.Round(onTime * 100m / judged.Count, 1) : null, awarded12, score));
        }
        return rows.OrderByDescending(r => r.Score).ToList();
    }
}
