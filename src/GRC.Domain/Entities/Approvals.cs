using GRC.Domain.Common;

namespace GRC.Domain.Entities;

// ════════════════════════ MODULE 2: WORKFLOW / APPROVAL ENGINE ════════════════════════
// One polymorphic engine over (EntityType, EntityId) serves every approvable document.

/// <summary>
/// A configurable routing rule: for a document type within an amount band, who approves and in how many steps.
/// No approvals are hardcoded — the matrix is fully admin-editable.
/// </summary>
public class ApprovalMatrixRule : AuditableEntity, IAggregateRoot
{
    public string DocType { get; set; } = string.Empty;    // "Quotation","PurchaseOrder","Expense",…
    public decimal MinAmount { get; set; }
    public decimal MaxAmount { get; set; }                 // inclusive upper bound of the band
    public long? ProjectId { get; set; }                   // null = applies to all projects
    public int RequiredSteps { get; set; } = 1;            // 1 = single, 2 = dual (maker→checker→approver at 3)

    // Step approvers — by role and/or specific user (resolved against hierarchy + SoD at runtime).
    public long? Step1RoleId { get; set; }
    public Role? Step1Role { get; set; }
    public long? Step2RoleId { get; set; }
    public Role? Step2Role { get; set; }
    public long? Step3RoleId { get; set; }                 // third-level approver (e.g. GM/Director on large amounts)
    public Role? Step3Role { get; set; }

    public int? EscalationHours { get; set; }              // idle time before auto-escalation
    public bool IsActive { get; set; } = true;
}

/// <summary>A live approval workflow instance attached to any document.</summary>
public class ApprovalRequest : AuditableEntity, IAggregateRoot
{
    public string EntityType { get; set; } = string.Empty; // polymorphic target
    public long EntityId { get; set; }
    public long? ProjectId { get; set; }
    public Project? Project { get; set; }

    public long SubmittedById { get; set; }
    public User? SubmittedBy { get; set; }
    public decimal Amount { get; set; }                    // the document's own amount (drives banding)

    public int CurrentStep { get; set; } = 1;
    public ApprovalRequestStatus Status { get; set; } = ApprovalRequestStatus.Pending;

    public ICollection<ApprovalStep> Steps { get; set; } = new List<ApprovalStep>();
}

public class ApprovalStep : BaseEntity
{
    public long ApprovalRequestId { get; set; }
    public ApprovalRequest? ApprovalRequest { get; set; }
    public int StepNo { get; set; }

    public long? ApproverRoleId { get; set; }
    public Role? ApproverRole { get; set; }
    public long? ApproverUserId { get; set; }              // resolved approver (≠ submitter, SoD enforced)
    public User? ApproverUser { get; set; }

    public ApprovalStepStatus Status { get; set; } = ApprovalStepStatus.Pending;
    public DateTime? DueAtUtc { get; set; }
    public long? EscalatedToId { get; set; }

    public ICollection<ApprovalDecision> Decisions { get; set; } = new List<ApprovalDecision>();
}

public class ApprovalDecision : BaseEntity
{
    public long ApprovalStepId { get; set; }
    public ApprovalStep? ApprovalStep { get; set; }
    public long DeciderId { get; set; }
    public User? Decider { get; set; }
    public ApprovalAction Action { get; set; }
    public string? Comments { get; set; }
    public DateTime DecidedAtUtc { get; set; }
    public long? DelegatedToId { get; set; }               // set for Delegate/Forward

    // Segregation-of-duties: enforcement (decider ≠ submitter) lives in the engine; any
    // sanctioned exception is recorded here so a self-approval can never be silent.
    public bool IsSoDOverride { get; set; }
    public string? SoDOverrideReason { get; set; }

    // Where the decision was made from — parity with the immutable AuditLog rows (forensics).
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
}

/// <summary>Vacation/cover delegation: From's approvals route to To during the window.</summary>
public class Delegation : AuditableEntity, IAggregateRoot
{
    public long FromUserId { get; set; }
    public User? FromUser { get; set; }
    public long ToUserId { get; set; }
    public User? ToUser { get; set; }
    public DateTime FromDate { get; set; }
    public DateTime ToDate { get; set; }
    public string? Module { get; set; }                    // null = all modules
    public bool IsActive { get; set; } = true;
}

/// <summary>
/// A denormalized "who approved this document" stamp, written centrally by the SaveChanges interceptor
/// whenever any document's Status transitions to Approved — so it captures BOTH the approval-engine path
/// and the legacy direct-approve path, for every approvable document type, with no per-controller code.
/// Append-only (one row per approval event); the current approver of a document is the most recent row.
/// Powers the Approvals Register and the "Approved by" shown on each document.
/// </summary>
public class DocumentApproval : BaseEntity
{
    public string EntityType { get; set; } = string.Empty; // e.g. "Quotation", "PurchaseOrder", "Invoice"
    public long EntityId { get; set; }
    public string? DocNo { get; set; }                     // the document's own number (e.g. "PO-2026-0001"), captured at approval
    public long? ApprovedById { get; set; }
    public User? ApprovedBy { get; set; }
    public DateTime ApprovedAtUtc { get; set; }
}
