using GRC.Domain.Common;

namespace GRC.Domain.Entities;

// ════════════════════════ MODULE: RESOURCE PLANNING & LABOUR ACTUALS ════════════════════════
// Closes the gap where CostType.Labour budget lines had no actual-cost feeder.

public class Resource : AuditableEntity, IAggregateRoot
{
    public string ResourceCode { get; set; } = string.Empty; // auto: RES-####
    public string Name { get; set; } = string.Empty;
    public ResourceType Type { get; set; } = ResourceType.Labour;
    public decimal CostRate { get; set; }                  // per Unit (e.g. per hour)
    public string? Unit { get; set; } = "hour";
    public long? UserId { get; set; }                      // optional link to a system user
    public User? User { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>Labour/plant hours booked against a project task — posts a CostEntry (CostType per resource) on approval.</summary>
public class Timesheet : AuditableEntity, IAggregateRoot
{
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public long? ResourceId { get; set; }
    public Resource? Resource { get; set; }
    public long? UserId { get; set; }                      // when logged by/against a user directly
    public User? User { get; set; }
    public long? ProjectTaskId { get; set; }
    public ProjectTask? ProjectTask { get; set; }
    public long CostCodeId { get; set; }                   // spine key
    public CostCode? CostCode { get; set; }
    public CostType CostType { get; set; } = CostType.Labour;
    public DateTime Date { get; set; }
    public decimal Hours { get; set; }
    public decimal Rate { get; set; }
    public decimal Amount { get; set; }                    // Hours × Rate
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;
    public string? ClientRequestId { get; set; }           // mobile offline-replay idempotency (P3)
}
