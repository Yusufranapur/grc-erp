using GRC.Domain.Common;

namespace GRC.Domain.Entities;

// ════════════════════════ MODULES: EXPENSES · CLIENT BILLING · CONTRACTS ════════════════════════
// (Custody lives in Custody.cs — the Phase-2 hierarchical, Cost-Center-anchored model. The old flat
//  CustodyAccount/CustodyTransaction/CustodyReplenishment classes that used to sit here were dead code —
//  their tables were dropped by DropCustodyModule on 2026-07-05 — and were removed in the Phase-2 rebuild.)

// ── Project expenses ───────────────────────────────────────────────────────

public class ExpenseCategory : AuditableEntity
{
    public string Name { get; set; } = string.Empty;      // Site/Transport/Fuel/Accommodation/PettyCash/Misc
    public bool IsActive { get; set; } = true;
}

public class Expense : AuditableEntity, IAggregateRoot
{
    public string ExpenseNo { get; set; } = string.Empty;  // auto: EXP-YYYY-####
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public long? CategoryId { get; set; }
    public ExpenseCategory? Category { get; set; }
    public long CostCodeId { get; set; }                   // spine key
    public CostCode? CostCode { get; set; }
    public CostType CostType { get; set; } = CostType.Other;
    public decimal Amount { get; set; }
    public DateTime ExpenseDate { get; set; }
    public long? PaidById { get; set; }
    public User? PaidBy { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft; // posts CostEntry on approval
    public string? ClientRequestId { get; set; }           // mobile offline-replay idempotency key (client GUID); duplicate create returns the existing row
}

// ── Client billing & collections ───────────────────────────────────────────

public class Invoice : AuditableEntity, IAggregateRoot
{
    public string InvoiceNo { get; set; } = string.Empty;  // auto: INV-YYYY-####
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public long ClientId { get; set; }
    public Client? Client { get; set; }
    public BillingType BillingType { get; set; } = BillingType.Progress;
    public DateTime InvoiceDate { get; set; }

    public decimal RetentionPct { get; set; }
    public decimal RetentionAmount { get; set; }
    public decimal PreviouslyBilled { get; set; }
    public decimal ThisPeriodBilled { get; set; }
    public decimal SubTotal { get; set; }
    public decimal Vat { get; set; }
    public decimal GrandTotal { get; set; }
    public decimal AdvanceRecoveredThisPeriod { get; set; } // recovered from the client advance this invoice
    public decimal NetPayable { get; set; }                // GrandTotal − Retention − AdvanceRecovered
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;

    public ICollection<InvoiceLine> Lines { get; set; } = new List<InvoiceLine>();
    public ICollection<Payment> Payments { get; set; } = new List<Payment>();
}

/// <summary>Schedule-of-Values line (progress billing).</summary>
public class InvoiceLine : BaseEntity
{
    public long InvoiceId { get; set; }
    public Invoice? Invoice { get; set; }
    public long? CostCodeId { get; set; }
    public CostCode? CostCode { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal ScheduledValue { get; set; }
    public decimal PreviousPct { get; set; }
    public decimal PercentComplete { get; set; }
    public decimal AmountThisPeriod { get; set; }          // ScheduledValue × (Pct − PreviousPct)
}

public class Payment : AuditableEntity, IAggregateRoot
{
    public string PaymentNo { get; set; } = string.Empty;  // auto: PAY-YYYY-####
    public long InvoiceId { get; set; }
    public Invoice? Invoice { get; set; }
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public long ClientId { get; set; }
    public Client? Client { get; set; }
    public decimal Amount { get; set; }
    public string? Method { get; set; }
    public DateTime ReceivedDate { get; set; }
    public string? Reference { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft; // collections can require confirmation/approval
}

/// <summary>Online payment link (UPayments) generated for a client invoice. The link itself is hosted by the
/// gateway; we keep the trail — who generated it, for how much, where it was sent, and what the gateway said.
/// A link NEVER marks anything paid by itself: the webhook/refresh flow re-verifies with the gateway
/// server-to-server, and only a confirmed CAPTURED result creates the money-in Payment.</summary>
public enum PaymentLinkStatus { Pending = 1, Paid = 2, Failed = 3, Cancelled = 4 }

public class PaymentLink : AuditableEntity, IAggregateRoot
{
    public string LinkNo { get; set; } = string.Empty;     // auto: PL-YYYY-#### — also sent as the gateway order id
    public long InvoiceId { get; set; }
    public Invoice? Invoice { get; set; }
    public decimal Amount { get; set; }                    // requested amount (≤ invoice outstanding at creation)
    public string Url { get; set; } = string.Empty;        // the hosted checkout link handed to the client
    public string? TrackId { get; set; }                   // gateway track id (used for get-payment-status)
    public string? GatewayPaymentId { get; set; }          // gateway payment id once known
    public PaymentLinkStatus Status { get; set; } = PaymentLinkStatus.Pending;
    public DateTime? PaidAtUtc { get; set; }
    public long? PaymentId { get; set; }                   // the money-in Payment created on confirmed capture
    public Payment? Payment { get; set; }
    public string? EmailedTo { get; set; }
    public DateTime? EmailedAtUtc { get; set; }
    public string? LastGatewayResult { get; set; }         // last verified gateway status text (audit/debug)
}

public class RetentionRelease : AuditableEntity, IAggregateRoot
{
    public string ReleaseNo { get; set; } = string.Empty;  // auto: RTR-#### (Phase 5 — routable doc)
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public long? InvoiceId { get; set; }
    public Invoice? Invoice { get; set; }
    public decimal Amount { get; set; }
    public DateTime ReleasedDate { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft; // Draft→Submitted→Approved via the approval engine
}

public class AdvancePayment : AuditableEntity, IAggregateRoot
{
    public string AdvanceNo { get; set; } = string.Empty;  // auto: ADV-#### (Phase 5 — routable doc)
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public long ClientId { get; set; }
    public Client? Client { get; set; }
    public decimal Amount { get; set; }
    public decimal RecoveryPct { get; set; }               // % recovered from each progress invoice
    public decimal RecoveredToDate { get; set; }
    public DateTime ReceivedDate { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft; // Draft→Submitted→Approved via the approval engine
}

// ── Contract management ────────────────────────────────────────────────────

public class Contract : AuditableEntity, IAggregateRoot
{
    public string ContractNo { get; set; } = string.Empty; // auto: CON-YYYY-####
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public long ClientId { get; set; }
    public Client? Client { get; set; }
    public decimal ContractValue { get; set; }
    public DateTime? SignedDate { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public string? Terms { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;

    public ICollection<ContractMilestone> Milestones { get; set; } = new List<ContractMilestone>();
}

public class ContractMilestone : BaseEntity
{
    public long ContractId { get; set; }
    public Contract? Contract { get; set; }
    public string Name { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public DateTime? DueDate { get; set; }
    public bool IsBilled { get; set; }
}
