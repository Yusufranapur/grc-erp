using GRC.Domain.Common;

namespace GRC.Domain.Entities;

// ════════════════════════ MODULE: INVENTORY & WAREHOUSE ════════════════════════

public class Warehouse : AuditableEntity, IAggregateRoot
{
    public string Code { get; set; } = string.Empty;       // auto: WH-####
    public string Name { get; set; } = string.Empty;
    public string? Location { get; set; }
    public bool IsSite { get; set; }                       // a site store vs central warehouse
    public long? ProjectId { get; set; }                   // set for site stores
    public Project? Project { get; set; }
    public bool IsActive { get; set; } = true;
}

public class Material : AuditableEntity, IAggregateRoot
{
    public string MaterialCode { get; set; } = string.Empty; // auto: MAT-####
    public string Name { get; set; } = string.Empty;
    public string? Unit { get; set; }
    public string? Category { get; set; }
    public decimal MinStockLevel { get; set; }
    public decimal StandardCost { get; set; }
    public bool IsActive { get; set; } = true;
}

public class StockTxn : AuditableEntity
{
    public long MaterialId { get; set; }
    public Material? Material { get; set; }
    public long WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    public long? ProjectId { get; set; }                   // populated for project-bound issues/transfers (traceability)
    public Project? Project { get; set; }
    public StockTxnType Type { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitCost { get; set; }
    public string? RefType { get; set; }                   // display only — e.g. "GoodsReceipt","MaterialConsumption"
    public long? RefId { get; set; }
    public DateTime TxnDate { get; set; }
}

public class StockTransfer : AuditableEntity, IAggregateRoot
{
    public string TransferNo { get; set; } = string.Empty; // auto: TRN-####
    public long FromWarehouseId { get; set; }
    public Warehouse? FromWarehouse { get; set; }
    public long ToWarehouseId { get; set; }
    public Warehouse? ToWarehouse { get; set; }
    public long? ProjectId { get; set; }                   // required when a site (project) warehouse is involved
    public Project? Project { get; set; }
    public long MaterialId { get; set; }
    public Material? Material { get; set; }
    public decimal Quantity { get; set; }
    public DateTime TransferDate { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;
}

/// <summary>Material issued to a project — posts a CostEntry (Actual, CostType=Material).</summary>
public class MaterialConsumption : AuditableEntity, IAggregateRoot
{
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public long MaterialId { get; set; }
    public Material? Material { get; set; }
    public long WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitCost { get; set; }
    public decimal Amount { get; set; }
    public long CostCodeId { get; set; }                   // spine key
    public CostCode? CostCode { get; set; }
    public CostType CostType { get; set; } = CostType.Material;
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft; // posts CostEntry on approval
    public DateTime ConsumedDate { get; set; }
}
