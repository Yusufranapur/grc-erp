namespace GRC.Domain.Common;

// ───────────────────────── Security & organization ─────────────────────────

/// <summary>Permission level for a (Role × Module) grant. Ordered: higher value ⊇ lower capability.</summary>
public enum PermissionAction
{
    NoAccess = 0,
    Read = 1,
    Create = 2,
    Edit = 3,
    Delete = 4,
    Approve = 5,
    FullControl = 6
}

public enum UserStatus { Active = 1, Disabled = 2, Locked = 3 }

/// <summary>Role a user plays on a specific project (drives project-scoped capabilities).</summary>
public enum ProjectRole
{
    ProjectManager = 1,
    SiteEngineer = 2,
    QsEngineer = 3,
    ProcurementOfficer = 4,
    Accountant = 5,
    FinanceController = 6,
    Viewer = 7
}

// ───────────────────────── Numbering / platform ─────────────────────────

/// <summary>Scope a numbering sequence resets/partitions by.</summary>
public enum SequenceScope { Global = 1, Yearly = 2, Project = 3 }

public enum NotificationType { Info = 1, Approval = 2, Alert = 3, Reminder = 4 }

// ───────────────────────── Document workflow ─────────────────────────

/// <summary>Canonical lifecycle status for every approvable document.</summary>
public enum DocumentStatus
{
    Draft = 1,
    Submitted = 2,
    UnderReview = 3,
    Approved = 4,
    Rejected = 5,
    Returned = 6,   // returned for correction → editable, resubmittable
    Cancelled = 7
}

// Sourcing priority for an RFQ (drives sort/urgency badges; no behaviour gate).
public enum RfqPriority { Low = 1, Normal = 2, High = 3, Urgent = 4 }

/// <summary>Where a quotation line's UnitCost came from — the costing audit trail. Rfq is stamped by the
/// system when an awarded RFQ's price syncs into the line; the others are user-declared.</summary>
public enum QuotationCostSource { Manual = 1, Rfq = 2, Historical = 3, VendorContract = 4 }

// ───────────────────────── CRM / Client master ─────────────────────────

/// <summary>Legal nature of a client record (drives which company fields matter + reporting segments).</summary>
public enum ClientType { Individual = 1, Company = 2, Government = 3, SemiGovernment = 4, NonProfit = 5 }

/// <summary>How the party relates to us commercially. A single master record can be any of these.</summary>
public enum ClientRelationship { Client = 1, Consultant = 2, MainContractor = 3, Subcontractor = 4, Supplier = 5, Developer = 6 }

/// <summary>CRM lifecycle stage. Prospect = lead not yet transacting; Active = live; Inactive = dormant;
/// Blacklisted = do-not-deal. IsActive on the entity mirrors this (Prospect/Active ⇒ true).</summary>
public enum ClientStatus { Prospect = 1, Active = 2, Inactive = 3, Blacklisted = 4 }

/// <summary>Company size band (segmentation / credit context).</summary>
public enum ClientSize { Small = 1, Medium = 2, Large = 3, Enterprise = 4 }

// ───────────────────────── Sales funnel ─────────────────────────

/// <summary>Answer to a site-survey checklist question.</summary>
public enum SurveyAnswer { Unanswered = 0, Yes = 1, No = 2, NotApplicable = 3 }

public enum InquiryStatus
{
    New = 1,
    SiteVisitScheduled = 2,
    BoqPreparation = 3,
    QuotationPreparation = 4,
    Submitted = 5,
    Won = 6,
    Lost = 7
}

public enum DiscountType { Fixed = 1, Percent = 2 }

// ───────────────────────── Project & cost spine ─────────────────────────

public enum ProjectStatus
{
    Planning = 1,
    Approved = 2,
    InProgress = 3,
    OnHold = 4,
    Completed = 5,
    Closed = 6,
    Cancelled = 7
}

public enum MilestoneStatus { Pending = 1, InProgress = 2, Achieved = 3, Missed = 4 }

/// <summary>Schedule dependency type (Primavera-style) for typed task links / Gantt.</summary>
public enum TaskDependencyType { FinishStart = 1, StartStart = 2, FinishFinish = 3, StartFinish = 4 }

/// <summary>Resource master type (drives Labour/Plant actuals via Timesheet).</summary>
public enum ResourceType { Labour = 1, Plant = 2, Crew = 3, Subcontractor = 4 }

/// <summary>Lifecycle of a Cost Center (the budget-control layer above cost codes).
/// Active = normal; Frozen = new transactions blocked (existing history untouched); Closed = set at project closure.</summary>
public enum CostCenterStatus { Active = 1, Frozen = 2, Closed = 3 }

/// <summary>How strictly the budget gate treats money documents (Oracle-style control levels).
/// Block = hard stop past 100%; Advisory = allow but warn the PM; Track = record only, never interfere
/// (cost-to-cost / cost-plus projects). Default on a PROJECT means "inherit the company-wide setting".</summary>
public enum CostControlMode { Default = 0, Block = 1, Advisory = 2, Track = 3 }

/// <summary>The cost dimension that, with CostCode + Project, forms the financial spine key.</summary>
public enum CostType
{
    Material = 1,
    Labour = 2,
    Equipment = 3,
    Subcontract = 4,
    Overhead = 5,
    Other = 6
}

public enum ChangeOrderType { Client = 1, Internal = 2 }

/// <summary>Distinguishes a goods PO from a subcontract commitment.</summary>
public enum CommitmentType { PurchaseOrder = 1, Subcontract = 2 }

/// <summary>Which kind of money-out posted an actual into the cost ledger.</summary>
public enum CostEntrySource
{
    Expense = 1,
    MaterialConsumption = 2,
    Custody = 3,
    VendorInvoice = 4,
    Equipment = 5,
    Fuel = 6,
    Maintenance = 7,
    Timesheet = 8,
    CustodyExpense = 9   // hierarchical-custody spend (distinct from legacy Custody=3 so SourceIds never collide)
}

// ───────────────────────── Custody / billing ─────────────────────────

// (The old flat-custody CustodyStatus enum was removed with the Phase-2 rebuild — see
//  CustodyAssignmentStatus / CustodyEntryType in Entities/Custody.cs.)

public enum BillingType { Advance = 1, Progress = 2, Final = 3 }

/// <summary>BI R4: how often a scheduled report email goes out.</summary>
public enum ScheduleFrequency { Daily = 1, Weekly = 2, Monthly = 3, Quarterly = 4 }

// ───────────────────────── Inventory ─────────────────────────

public enum StockTxnType { In = 1, Out = 2, Adjust = 3, TransferIn = 4, TransferOut = 5 }

// ───────────────────────── Equipment ─────────────────────────

public enum OwnershipType { Owned = 1, Rented = 2, Leased = 3 }

public enum EquipmentStatus
{
    Available = 1,
    Assigned = 2,
    UnderMaintenance = 3,
    OutOfService = 4,
    Sold = 5,
    Retired = 6
}

public enum MaintenanceType { Preventive = 1, Corrective = 2, Emergency = 3 }

public enum EquipmentCostKind { Fuel = 1, Maintenance = 2, Operator = 3, Rental = 4, Insurance = 5 }

// ───────────────────────── Field operations ─────────────────────────

public enum RfiStatus { Open = 1, Answered = 2, Closed = 3 }

public enum RiskStatus { Open = 1, Mitigating = 2, Closed = 3 }

public enum PunchStatus { Open = 1, Done = 2 }

// ───────────────────────── Approval engine ─────────────────────────

public enum ApprovalAction { Approve = 1, Reject = 2, Return = 3, Delegate = 4, Forward = 5 }

public enum ApprovalRequestStatus { Pending = 1, Approved = 2, Rejected = 3, Returned = 4, Cancelled = 5 }

public enum ApprovalStepStatus { Pending = 1, Approved = 2, Rejected = 3, Skipped = 4, Escalated = 5 }
