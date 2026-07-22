using GRC.Domain.Common;

namespace GRC.Domain.Entities;

// ════════════════════════ CUSTODY — hierarchical money accountability (Phase 2) ════════════════════════
// "X entrusts Y with an amount, funded from a project Cost Center." Y spends it (approved custody expenses),
// may sub-assign part of it down the chain, and returns/settles the rest. Every fils is accountable:
//
//   Available = Assigned − SubAssigned − Spent − Returned      (persisted computed column, CHECK ≥ 0)
//
// Design carried over from CUSTODY_MODULE_REDESIGN.md (Part B) with one structural change from the
// 2026-07-08 architecture review: every assignment is anchored to a Project + Cost Center, so custody
// spending consumes Cost-Center budget exactly like every other money path (via BudgetGuard + CostEntry).
// Concurrency: balances move ONLY via atomic conditional updates (check-and-debit in one statement).

/// <summary>Lifecycle of a custody assignment.</summary>
public enum CustodyAssignmentStatus { Active = 1, Exhausted = 2, Settled = 3, Cancelled = 4, Suspended = 5 }

/// <summary>Append-only ledger entry types (the ledger is the audit truth; balances are the fast cache).</summary>
public enum CustodyEntryType { Assign = 1, SubAssign = 2, Expense = 3, Return = 4, TopUp = 5, Adjustment = 6, Reversal = 7 }

public class CustodyAssignment : AuditableEntity, IAggregateRoot
{
    public string AssignmentNo { get; set; } = string.Empty;   // auto: CUA-YYYY-####
    public long AssignerId { get; set; }                       // who entrusted the money (root: Finance/Admin)
    public User? Assigner { get; set; }
    public long AssigneeId { get; set; }                       // who holds + is accountable for it
    public User? Assignee { get; set; }
    // Scope (2026-07-08 enhancement): a custody can be anchored to ONE project (+ optionally its Cost
    // Center — the original model), scoped to SEVERAL projects (ScopeProjects rows), or general (no
    // project at all). Expenses always name their concrete project and are validated against this scope.
    public long? ProjectId { get; set; }                       // single-project anchor (null = multi/general)
    public Project? Project { get; set; }
    public long? CostCenterId { get; set; }                    // optional CC earmark (single-project only)
    public CostCenter? CostCenter { get; set; }
    public long? ParentAssignmentId { get; set; }              // sub-custody chain (null = root, treasury-funded)
    public CustodyAssignment? ParentAssignment { get; set; }
    public int Depth { get; set; }                             // 0 = root; capped (≤10) + cycle-blocked in service
    public string? Purpose { get; set; }

    // Denormalized balances — mutated ONLY via atomic conditional updates; rebuildable from CustodyEntries.
    public decimal AssignedAmount { get; set; }                // Σ assigns + top-ups (+ adjustments)
    public decimal SubAssignedAmount { get; set; }             // Σ handed further down the chain
    public decimal SpentAmount { get; set; }                   // Σ APPROVED custody expenses
    public decimal ReturnedAmount { get; set; }                // Σ APPROVED returns back up
    // AvailableAmount = Assigned − SubAssigned − Spent − Returned → persisted computed column + CHECK ≥ 0
    // (configured in AppDbContext; the DB itself refuses any overdraw even if app logic slips).
    public decimal AvailableAmount { get; private set; }

    public CustodyAssignmentStatus Status { get; set; } = CustodyAssignmentStatus.Active;
    public DateTime? SettledAtUtc { get; set; }

    public ICollection<CustodyExpense> Expenses { get; set; } = new List<CustodyExpense>();
    public ICollection<CustodyReturn> Returns { get; set; } = new List<CustodyReturn>();
    public ICollection<CustodyAssignmentProject> ScopeProjects { get; set; } = new List<CustodyAssignmentProject>();
}

/// <summary>Multi-project scope row: when a custody is funded for SEVERAL projects, one row per project.
/// Empty scope + null ProjectId on the assignment = general custody (spend on any project).</summary>
public class CustodyAssignmentProject : BaseEntity
{
    public long CustodyAssignmentId { get; set; }
    public CustodyAssignment? CustodyAssignment { get; set; }
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
}

/// <summary>Append-only movement ledger — never updated or deleted; reversals are new rows.</summary>
public class CustodyEntry : BaseEntity
{
    public long CustodyAssignmentId { get; set; }
    public CustodyAssignment? CustodyAssignment { get; set; }
    public CustodyEntryType Type { get; set; }
    public decimal Amount { get; set; }                        // always positive; Type gives the direction
    public long? RefId { get; set; }                           // CustodyExpense/CustodyReturn/child-assignment id
    public long? ActorId { get; set; }                         // user who caused the movement
    public DateTime WhenUtc { get; set; }
    public string? Note { get; set; }
    public long? ReversesEntryId { get; set; }                 // set on Reversal rows
}

/// <summary>Money spent out of a custody. Draft→Submit→Approve; approval runs the BudgetGuard, atomically
/// debits the assignment, and posts the actual to the cost ledger (CostEntry, Source=CustodyExpense).
/// SPLIT SUPPORT (2026-07-08): an expense may carry LINES that split the spend across several projects
/// and cost codes — one approval, one atomic debit of the total, one CostEntry per line. The header
/// ProjectId/CostCodeId/CostType then mirror the FIRST line (representative, for lists/routing); the
/// per-line values are the ledger truth. A line-less expense behaves exactly as before.</summary>
public class CustodyExpense : AuditableEntity, IAggregateRoot
{
    public string ExpenseNo { get; set; } = string.Empty;      // auto: CUX-YYYY-####
    public long CustodyAssignmentId { get; set; }
    public CustodyAssignment? CustodyAssignment { get; set; }
    // Traceability (custody-breakdown enhancement): optional receipt metadata — what kind of spend, and from whom.
    public long? CategoryId { get; set; }
    public ExpenseCategory? Category { get; set; }
    public long? VendorId { get; set; }
    public Vendor? Vendor { get; set; }
    public long ProjectId { get; set; }                        // single-line: the spend's project · multi-line: first line (representative)
    public Project? Project { get; set; }
    public long CostCodeId { get; set; }                       // spine key — must belong to the line's project
    public CostCode? CostCode { get; set; }
    public CostType CostType { get; set; } = CostType.Other;
    public decimal Amount { get; set; }                        // multi-line: Σ line amounts (server-computed)
    public DateTime ExpenseDate { get; set; }
    public string? Description { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;
    public string? ClientRequestId { get; set; }               // mobile offline-replay idempotency key (client GUID); duplicate create returns the existing row

    public ICollection<CustodyExpenseLine> Lines { get; set; } = new List<CustodyExpenseLine>();
}

/// <summary>One split of a custody expense: which project + cost code this part of the spend belongs to.</summary>
public class CustodyExpenseLine : BaseEntity
{
    public long CustodyExpenseId { get; set; }
    public CustodyExpense? CustodyExpense { get; set; }
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public long CostCodeId { get; set; }
    public CostCode? CostCode { get; set; }
    public CostType CostType { get; set; } = CostType.Other;
    public decimal Amount { get; set; }
    public string? Description { get; set; }
    // Traceability (custody-breakdown enhancement): optional link to the BOQ scope item this spend served.
    public long? BoqLineId { get; set; }
    public BoqLine? BoqLine { get; set; }
}

/// <summary>Unspent money handed back up. Maker-checker: the holder records it, the assigner (or an approver)
/// confirms receipt — only then does the balance move.</summary>
public class CustodyReturn : AuditableEntity, IAggregateRoot
{
    public string ReturnNo { get; set; } = string.Empty;       // auto: CUR-YYYY-####
    public long CustodyAssignmentId { get; set; }
    public CustodyAssignment? CustodyAssignment { get; set; }
    public decimal Amount { get; set; }
    public DateTime ReturnDate { get; set; }
    public string? Note { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;
}
