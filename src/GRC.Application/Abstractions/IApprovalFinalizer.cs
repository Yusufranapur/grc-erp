using GRC.Domain.Common;

namespace GRC.Application.Abstractions;

/// <summary>
/// The single authoritative place for "what approving / rejecting document X actually does":
/// it sets the document status and runs its side-effects (post cost entries, create the project,
/// adjust the budget, draw down advances, …). Both the approval engine (multi-step) and the
/// legacy direct-approve path converge here, so the posting logic is defined exactly once.
/// </summary>
public interface IApprovalFinalizer
{
    /// <summary>Apply a document's "on approved" effect: status → Approved plus its ledger/business postings.</summary>
    Task FinalizeAsync(string entityType, long entityId, CancellationToken ct = default);

    /// <summary>Set a document's status (used for Reject → Rejected, Return → Returned).</summary>
    Task SetStatusAsync(string entityType, long entityId, DocumentStatus status, CancellationToken ct = default);

    /// <summary>The document's own amount, used to band it against the approval matrix.</summary>
    Task<decimal> AmountOfAsync(string entityType, long entityId, CancellationToken ct = default);

    /// <summary>
    /// The approve-time financial gate that must hold before a document is finalized — PO commitment vs remaining
    /// budget, client/vendor payment vs invoice balance. Returns an error message to block (409), or null to allow.
    /// Called by BOTH the document controllers and the Approval Center, so the gate can't be bypassed by approving
    /// from the inbox. Super Admins may override (isSuperAdmin = true skips the gate, mirroring the controller).
    /// </summary>
    Task<string?> PreApproveErrorAsync(string entityType, long entityId, bool isSuperAdmin, CancellationToken ct = default);

    /// <summary>The document's creator (CreatedById) — used by the engine's SoD so a proxy-submitted document
    /// can never be decided (or received via delegation) by the person who created it. Null when unknown.</summary>
    Task<long?> CreatedByOfAsync(string entityType, long entityId, CancellationToken ct = default);
}
