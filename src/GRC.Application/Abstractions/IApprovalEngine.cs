using GRC.Domain.Common;
using GRC.Domain.Entities;

namespace GRC.Application.Abstractions;

/// <summary>
/// Result of an approval decision — carries an HTTP-friendly status so controllers stay thin
/// (no exception plumbing). Success=false means the caller should surface Error with Status.
/// </summary>
public sealed record DecisionResult(bool Success, string? Error = null, int Status = 200, bool Completed = false);

/// <summary>
/// The dynamic approval workflow engine. On submit a document is ROUTED against the configurable
/// approval matrix (amount bands × project × required steps). Approvers act through the Approval
/// Center (or the document's own Approve button, which transparently drives the same engine).
/// Segregation-of-duties (a user can never approve their own request) is enforced here.
/// </summary>
public interface IApprovalEngine
{
    /// <summary>
    /// Called when a document is submitted. If a matching matrix rule exists, creates an
    /// ApprovalRequest with its steps (approvers resolved by role + hierarchy, SoD-excluding the
    /// submitter). Returns the request, or null when no rule matches (legacy single-step approval).
    /// </summary>
    Task<ApprovalRequest?> RouteAsync(string entityType, long entityId, long? projectId, decimal amount, long submitterId, CancellationToken ct = default);

    /// <summary>The open (Pending) approval request for a document, if any.</summary>
    Task<ApprovalRequest?> FindOpenAsync(string entityType, long entityId, CancellationToken ct = default);

    /// <summary>
    /// Record a decision on the request's current step. Approve advances to the next step or, on the
    /// final step, finalizes the document (status + side-effects via the finalizer). Reject/Return
    /// closes the request and sets the document status. Delegate/Forward reassigns the step.
    /// </summary>
    Task<DecisionResult> DecideAsync(long requestId, long deciderId, ApprovalAction action, string? comments, long? delegateToId, CancellationToken ct = default);

    /// <summary>Maker withdraws their own still-pending request (before any level has approved it): cancels the
    /// request and returns the document to Draft. Reference: maker-checker "cancellation flow".</summary>
    Task<DecisionResult> WithdrawAsync(long requestId, long userId, CancellationToken ct = default);

    /// <summary>Requests whose current step is actionable by this user (role/user/delegation), excluding their own.</summary>
    Task<IReadOnlyList<ApprovalRequest>> PendingForAsync(long userId, CancellationToken ct = default);

    /// <summary>Whether this user could act on the request's CURRENT step right now (pending + SoD +
    /// step eligibility). Mirrors DecideAsync's guards except the personal approval limit and the
    /// creator-SoD probe — those two still produce their own verbatim refusal on an actual decide.
    /// Used to show/hide decision buttons; the decide endpoint remains the authority.</summary>
    Task<bool> CanDecideAsync(long requestId, long userId, CancellationToken ct = default);

    /// <summary>Count of pending approvals for the notification badge.</summary>
    Task<int> PendingCountAsync(long userId, CancellationToken ct = default);
}
