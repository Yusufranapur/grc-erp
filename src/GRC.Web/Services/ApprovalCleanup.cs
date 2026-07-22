using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Services;

/// <summary>Cancels any still-open approval request for a document that is being deleted, so an approver isn't left
/// with a phantom task that would run the finalizer against a soft-deleted record (QA finding M-15).</summary>
public static class ApprovalCleanup
{
    public static async Task CancelOpenAsync(IAppDbContext db, string docType, long entityId, CancellationToken ct)
    {
        var open = await db.Set<ApprovalRequest>()
            .Where(r => r.EntityType == docType && r.EntityId == entityId && r.Status == ApprovalRequestStatus.Pending)
            .ToListAsync(ct);
        foreach (var r in open) r.Status = ApprovalRequestStatus.Cancelled;
    }
}
