using GRC.Domain.Common;

namespace GRC.Domain.Entities;

// ════════════════════════ MODULE 18: HEAVY MACHINERY & EQUIPMENT MANAGEMENT ════════════════════════
// GPS/telematics-ready: allocation, utilization, fuel, maintenance, and per-project cost integration.

public class EquipmentCategory : AuditableEntity
{
    public string Name { get; set; } = string.Empty;       // Excavator/Crane/Forklift/DumpTruck/Generator/…
    public bool IsActive { get; set; } = true;
}

public class Equipment : AuditableEntity, IAggregateRoot
{
    public string EquipmentCode { get; set; } = string.Empty; // auto: EQP-####
    public string Name { get; set; } = string.Empty;
    public long CategoryId { get; set; }
    public EquipmentCategory? Category { get; set; }

    public string? AssetNo { get; set; }
    public string? SerialNo { get; set; }
    public string? RegistrationNo { get; set; }
    public string? Brand { get; set; }
    public string? Model { get; set; }
    public int? Year { get; set; }
    public DateTime? PurchaseDate { get; set; }
    public decimal PurchaseCost { get; set; }
    public decimal CurrentValue { get; set; }
    public decimal HourlyRate { get; set; }                // internal charge-out rate per working hour (for utilization-based costing)
    public OwnershipType OwnershipType { get; set; } = OwnershipType.Owned;
    public long? SupplierVendorId { get; set; }            // for rented/leased
    public Vendor? SupplierVendor { get; set; }
    public EquipmentStatus Status { get; set; } = EquipmentStatus.Available;

    public ICollection<EquipmentAllocation> Allocations { get; set; } = new List<EquipmentAllocation>();
    public ICollection<FuelLog> FuelLogs { get; set; } = new List<FuelLog>();
    public ICollection<MaintenanceOrder> MaintenanceOrders { get; set; } = new List<MaintenanceOrder>();
}

/// <summary>Time-boxed assignment of equipment to a project (no overlap unless explicitly allowed).</summary>
public class EquipmentAllocation : AuditableEntity, IAggregateRoot
{
    public long EquipmentId { get; set; }
    public Equipment? Equipment { get; set; }
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public long? OperatorUserId { get; set; }
    public User? Operator { get; set; }
    public DateTime AllocationDate { get; set; }
    public DateTime? ExpectedReturnDate { get; set; }
    public DateTime? ActualReturnDate { get; set; }
    public decimal? RentalRate { get; set; }
    public bool AllowOverlap { get; set; }                 // false → equipment can't be double-booked
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;
}

public class EquipmentUtilization : AuditableEntity
{
    public long EquipmentId { get; set; }
    public Equipment? Equipment { get; set; }
    public long? ProjectId { get; set; }
    public Project? Project { get; set; }
    public DateTime LogDate { get; set; }
    public decimal WorkingHours { get; set; }
    public decimal IdleHours { get; set; }
    public decimal DowntimeHours { get; set; }
    public decimal BreakdownHours { get; set; }
    public long? OperatorUserId { get; set; }
    public User? Operator { get; set; }
}

public class FuelLog : AuditableEntity, IAggregateRoot
{
    public string FuelNo { get; set; } = string.Empty;     // auto: FUEL-####
    public long EquipmentId { get; set; }
    public Equipment? Equipment { get; set; }
    public long? ProjectId { get; set; }
    public Project? Project { get; set; }
    public DateTime Date { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitCost { get; set; }
    public decimal TotalCost { get; set; }
    public long? SupplierVendorId { get; set; }
    public Vendor? SupplierVendor { get; set; }
    public long? CostCodeId { get; set; }                  // spine key — when set (with ProjectId), approval posts an Equipment CostEntry
    public CostCode? CostCode { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;
    public string? ClientRequestId { get; set; }           // mobile offline-replay idempotency (P3)
    // Approving a project-attributed fuel log (ProjectId + CostCodeId set) posts an Equipment CostEntry (Source=Fuel) to the ledger.
}

public class MaintenanceOrder : AuditableEntity, IAggregateRoot
{
    public string MaintNo { get; set; } = string.Empty;    // auto: MNT-####
    public long EquipmentId { get; set; }
    public Equipment? Equipment { get; set; }
    public long? ProjectId { get; set; }                   // attributable when serviced for a specific project
    public Project? Project { get; set; }
    public MaintenanceType Type { get; set; }
    public DateTime ServiceDate { get; set; }
    public string? ServiceProvider { get; set; }
    public decimal Cost { get; set; }
    public DateTime? NextServiceDate { get; set; }
    public long? CostCodeId { get; set; }                  // spine key — when set (with ProjectId), approval posts an Equipment CostEntry
    public CostCode? CostCode { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;
    // Approving a project-attributed maintenance order (ProjectId + CostCodeId set) posts an Equipment CostEntry (Source=Maintenance).
}

/// <summary>
/// THE canonical equipment-cost source that posts to the project cost ledger
/// (CostType = Equipment). Fuel/maintenance/operator/rental/insurance roll up here per period.
/// </summary>
public class EquipmentCost : AuditableEntity, IAggregateRoot
{
    public long EquipmentId { get; set; }
    public Equipment? Equipment { get; set; }
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public long CostCodeId { get; set; }                   // spine key (CostType is always Equipment)
    public CostCode? CostCode { get; set; }
    public EquipmentCostKind CostKind { get; set; }
    public decimal Amount { get; set; }
    public DateTime PeriodFrom { get; set; }
    public DateTime PeriodTo { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft; // posts CostEntry on approval
}

public class EquipmentRequest : AuditableEntity, IAggregateRoot
{
    public string ReqNo { get; set; } = string.Empty;      // auto: EQR-####
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public long RequestedById { get; set; }
    public User? RequestedBy { get; set; }
    public long? EquipmentId { get; set; }
    public Equipment? Equipment { get; set; }
    public long? CategoryId { get; set; }
    public EquipmentCategory? Category { get; set; }
    public DateTime FromDate { get; set; }
    public DateTime ToDate { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft; // SiteEng → PM → Equipment Mgr
}
