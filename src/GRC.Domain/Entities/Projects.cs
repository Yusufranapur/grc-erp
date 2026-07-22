using GRC.Domain.Common;

namespace GRC.Domain.Entities;

// ════════════════════════ MODULES 9–15: PROJECT, WBS, BUDGET, COST SPINE, CHANGE ORDERS, PROGRESS ════════════════════════

public class Project : AuditableEntity, IAggregateRoot
{
    public string ProjectNo { get; set; } = string.Empty;  // auto: PRJ-#####
    public long ClientId { get; set; }
    public Client? Client { get; set; }

    /// <summary>The approved quotation this project was created from (1:1, unique).</summary>
    public long? SourceQuotationId { get; set; }
    public Quotation? SourceQuotation { get; set; }

    public string Name { get; set; } = string.Empty;
    public string? Location { get; set; }
    public string? SiteAddress { get; set; }               // full site / delivery address (Ship-To source)
    public string? ScopeOfWork { get; set; }

    public decimal ContractValue { get; set; }             // original (from quotation)
    public decimal RevisedContractValue { get; set; }      // + approved client change orders
    public decimal RetentionPct { get; set; }
    public decimal AdvancePct { get; set; }

    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public ProjectStatus Status { get; set; } = ProjectStatus.Planning;

    /// <summary>Per-project budget-gate override: Default = inherit the company setting;
    /// Track = cost-to-cost / cost-plus job (record everything, never block or warn).</summary>
    public CostControlMode CostControlMode { get; set; } = CostControlMode.Default;

    public long? ProjectManagerId { get; set; }
    public User? ProjectManager { get; set; }

    public decimal PhysicalProgressPct { get; set; }
    public decimal FinancialProgressPct { get; set; }

    public ICollection<ProjectMember> Members { get; set; } = new List<ProjectMember>();
    public ICollection<CostCode> CostCodes { get; set; } = new List<CostCode>();
    public ICollection<Budget> Budgets { get; set; } = new List<Budget>();
    public ICollection<ChangeOrder> ChangeOrders { get; set; } = new List<ChangeOrder>();
    public ICollection<CostEntry> CostEntries { get; set; } = new List<CostEntry>();
    public ICollection<Milestone> Milestones { get; set; } = new List<Milestone>();
    public ICollection<ProjectTask> Tasks { get; set; } = new List<ProjectTask>();
    public ICollection<ProgressUpdate> ProgressUpdates { get; set; } = new List<ProgressUpdate>();
}

/// <summary>Project team assignment — only members (or admins) may access the project.</summary>
public class ProjectMember : BaseEntity
{
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public long UserId { get; set; }
    public User? User { get; set; }
    public ProjectRole RoleOnProject { get; set; }
}

/// <summary>
/// Hierarchical WBS node = the financial spine's cost-code dimension.
/// Templates (ProjectId = null) seed new projects; project copies are scoped to one project.
/// </summary>
public class CostCode : AuditableEntity
{
    public long? ProjectId { get; set; }                   // null = reusable template
    public Project? Project { get; set; }
    public string Code { get; set; } = string.Empty;       // e.g. "02-300"
    public string Name { get; set; } = string.Empty;
    public long? ParentCostCodeId { get; set; }
    public CostCode? ParentCostCode { get; set; }
    public bool IsTemplate { get; set; }
    public bool IsActive { get; set; } = true;
    // Control layer: every project cost code belongs to exactly one Cost Center (templates carry none).
    // Because every money transaction already carries a CostCodeId, this single link resolves each
    // transaction to its Cost Center with zero extra data entry.
    public long? CostCenterId { get; set; }
    public CostCenter? CostCenter { get; set; }
}

/// <summary>
/// The financial CONTROL layer above cost codes (Cost Center = allocation + gate; Cost Code = detail line).
/// One or more per project; auto-created ("General") when a won quotation creates the project. Budget
/// allocation is DERIVED — a Cost Center's allocation = Σ RevisedAmount of the active budget's lines whose
/// cost code belongs to it — so allocation always reconciles to the budget total and moving a cost code
/// between centers re-allocates automatically. Committed/Consumed/Available are computed live from the
/// same sources the PO gate uses (approved PO lines net of relief; CostEntry actuals) so figures can't drift.
/// The BudgetGuard service blocks any transaction that would push a center past its allocation.
/// </summary>
public class CostCenter : AuditableEntity
{
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public string Code { get; set; } = string.Empty;       // per-project: CC-01, CC-02…
    public string Name { get; set; } = string.Empty;       // e.g. "General", "Civil Works", "MEP"
    public long? ParentCostCenterId { get; set; }          // optional sub-cost-centers
    public CostCenter? ParentCostCenter { get; set; }
    public CostCenterStatus Status { get; set; } = CostCenterStatus.Active; // Frozen blocks new spend; Closed at project closure
    public bool IsAutoCreated { get; set; }                // true for the seeded "General" center

    public ICollection<CostCode> CostCodes { get; set; } = new List<CostCode>();
}

public class Milestone : AuditableEntity
{
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public string Name { get; set; } = string.Empty;
    public DateTime PlannedDate { get; set; }
    public DateTime? ActualDate { get; set; }
    public decimal Weightage { get; set; }
    public MilestoneStatus Status { get; set; } = MilestoneStatus.Pending;
}

public class ProjectTask : AuditableEntity
{
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public long? CostCodeId { get; set; }
    public CostCode? CostCode { get; set; }

    // WBS hierarchy (Project → Phase → Task → Sub-task), Primavera-style.
    public long? ParentTaskId { get; set; }
    public ProjectTask? ParentTask { get; set; }
    public ICollection<ProjectTask> Children { get; set; } = new List<ProjectTask>();
    public string? WbsCode { get; set; }                   // outline number e.g. "1.2.3"
    public decimal Weightage { get; set; }                 // weight among siblings for progress roll-up

    public string Name { get; set; } = string.Empty;
    public DateTime? PlannedStart { get; set; }
    public DateTime? PlannedEnd { get; set; }
    public DateTime? BaselineStart { get; set; }           // for Schedule Variance vs baseline
    public DateTime? BaselineFinish { get; set; }
    public DateTime? ActualStart { get; set; }
    public DateTime? ActualEnd { get; set; }
    public int? DurationDays { get; set; }
    public decimal PercentComplete { get; set; }
    public long? AssignedToId { get; set; }
    public User? AssignedTo { get; set; }
    // Dependencies are typed via TaskDependency (Gantt/critical-path), not freeform JSON.
}

/// <summary>Typed schedule link between two tasks (Primavera-style), enabling Gantt &amp; critical path.</summary>
public class TaskDependency : BaseEntity
{
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public long PredecessorTaskId { get; set; }
    public ProjectTask? PredecessorTask { get; set; }
    public long SuccessorTaskId { get; set; }
    public ProjectTask? SuccessorTask { get; set; }
    public TaskDependencyType Type { get; set; } = TaskDependencyType.FinishStart;
    public int LagDays { get; set; }
}

public class Baseline : BaseEntity
{
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public int Version { get; set; }
    public string? SnapshotJson { get; set; }
    public DateTime LockedAtUtc { get; set; }
}

public class Budget : AuditableEntity, IAggregateRoot
{
    public string BudgetNo { get; set; } = string.Empty;   // auto: BUD-#####
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public int Revision { get; set; } = 1;
    public bool IsActive { get; set; } = true;             // one active baseline per project
    public DateTime? BaselineLockedAtUtc { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;
    public decimal TotalBudget { get; set; }

    public ICollection<BudgetLine> Lines { get; set; } = new List<BudgetLine>();
}

public class BudgetLine : BaseEntity
{
    public long BudgetId { get; set; }
    public Budget? Budget { get; set; }
    public long CostCodeId { get; set; }                   // spine key (required)
    public CostCode? CostCode { get; set; }
    public CostType CostType { get; set; }
    public string? Description { get; set; }
    public decimal BudgetedAmount { get; set; }            // original baseline
    public decimal RevisedAmount { get; set; }             // Budgeted + Σ approved CO lines
}

public class ChangeOrder : AuditableEntity, IAggregateRoot
{
    public string ChangeOrderNo { get; set; } = string.Empty; // auto: CO-YYYY-####
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public string Title { get; set; } = string.Empty;
    public ChangeOrderType Type { get; set; }
    public decimal ContractValueDelta { get; set; }        // +/- to client contract (Client COs only)
    public decimal BudgetDelta { get; set; }               // computed cache = Σ ChangeOrderLine.Amount (service-enforced)
    public int? TimeImpactDays { get; set; }               // extension of time (variation/claim)
    public string? ClientReference { get; set; }           // client's CO/claim reference
    public bool IsClaim { get; set; }                      // contractual claim vs ordinary variation
    public string? Reason { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;
    public DateTime? ApprovedDate { get; set; }

    public ICollection<ChangeOrderLine> Lines { get; set; } = new List<ChangeOrderLine>();
}

public class ChangeOrderLine : BaseEntity
{
    public long ChangeOrderId { get; set; }
    public ChangeOrder? ChangeOrder { get; set; }
    public long CostCodeId { get; set; }
    public CostCode? CostCode { get; set; }
    public CostType CostType { get; set; }
    public long? ItemId { get; set; }                      // optional link to the master Item Library
    public Item? Item { get; set; }
    public string? Description { get; set; }
    public decimal Amount { get; set; }
}

/// <summary>
/// THE single actuals ledger. Every flavour of money-out (expense, material consumption,
/// custody spend, vendor bill, equipment cost) posts one CostEntry, keyed to the spine.
/// This is what makes "actual cost automatically updates budget consumption" real.
/// </summary>
public class CostEntry : AuditableEntity
{
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public long CostCodeId { get; set; }
    public CostCode? CostCode { get; set; }
    public CostType CostType { get; set; }
    public DateTime EntryDate { get; set; }
    public decimal Amount { get; set; }

    public CostEntrySource Source { get; set; }
    public long SourceId { get; set; }                     // id of the originating document (header)
    public long? SourceLineId { get; set; }                // disambiguates per-line postings (unique with Source/SourceId)
    public long? VendorId { get; set; }
    public Vendor? Vendor { get; set; }
    public long? PurchaseOrderId { get; set; }
    public PurchaseOrder? PurchaseOrder { get; set; }
    public long? PoLineId { get; set; }                    // commitment relief (EAC = Actual + remaining commitment)
    public PoLine? PoLine { get; set; }

    // Reversal/idempotency: re-approval or void of a source doc posts a negative reversal entry
    // rather than mutating/double-posting — keeps budget-vs-actual drift-free.
    public bool IsReversal { get; set; }
    public long? ReversesCostEntryId { get; set; }
    public CostEntry? ReversesCostEntry { get; set; }

    public string? Description { get; set; }
}

public class ProgressUpdate : AuditableEntity, IAggregateRoot
{
    public string ProgressNo { get; set; } = string.Empty; // auto: PRG-####
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public DateTime AsOfDate { get; set; }
    public decimal PhysicalPct { get; set; }
    public decimal FinancialPct { get; set; }
    // Earned-Value primitives (Module 17 Cost/Schedule Variance): CV = EV − AC, SV = EV − PV.
    public decimal PlannedValue { get; set; }
    public decimal EarnedValue { get; set; }
    public decimal ActualCost { get; set; }
    public string? Notes { get; set; }

    public ICollection<ProgressLine> Lines { get; set; } = new List<ProgressLine>();
}

public class ProgressLine : BaseEntity
{
    public long ProgressUpdateId { get; set; }
    public ProgressUpdate? ProgressUpdate { get; set; }
    public long? CostCodeId { get; set; }
    public CostCode? CostCode { get; set; }
    public long? BoqLineId { get; set; }
    public BoqLine? BoqLine { get; set; }
    public decimal PercentComplete { get; set; }
    public decimal EarnedAmount { get; set; }              // earned value for this line this period
}
