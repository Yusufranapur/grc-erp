using GRC.Domain.Common;

namespace GRC.Domain.Entities;

// ════════════════════════ MODULES: DAILY LOGS · RFI · SUBMITTALS · PUNCH · RISK · DOCUMENTS ════════════════════════

/// <summary>Polymorphic file attachment. Links to any entity via (EntityType, EntityId).</summary>
public class Document : AuditableEntity, IAggregateRoot
{
    public string DocNo { get; set; } = string.Empty;      // auto: DOC-####
    public long? ProjectId { get; set; }
    public Project? Project { get; set; }
    public string EntityType { get; set; } = string.Empty; // e.g. "SiteSurvey","Project","Vendor"
    public long EntityId { get; set; }
    public string? Category { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string? ContentType { get; set; }
    public long SizeBytes { get; set; }
    public long? UploadedById { get; set; }
    public User? UploadedBy { get; set; }
    public byte[]? FileData { get; set; }                  // actual file bytes (varbinary(max)); null = metadata-only legacy row
}

public class DailyLog : AuditableEntity, IAggregateRoot
{
    public string LogNo { get; set; } = string.Empty;      // auto: DL-YYYY-####
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public DateTime LogDate { get; set; }
    public string? Weather { get; set; }
    public string? Notes { get; set; }
    public string? ClientRequestId { get; set; }           // mobile offline-replay idempotency (P3)

    public ICollection<DailyLogLabour> Labour { get; set; } = new List<DailyLogLabour>();
    public ICollection<DailyLogEquipment> Equipment { get; set; } = new List<DailyLogEquipment>();
}

public class DailyLogLabour : BaseEntity
{
    public long DailyLogId { get; set; }
    public DailyLog? DailyLog { get; set; }
    public string Trade { get; set; } = string.Empty;
    public int HeadCount { get; set; }
    public decimal Hours { get; set; }
}

public class DailyLogEquipment : BaseEntity
{
    public long DailyLogId { get; set; }
    public DailyLog? DailyLog { get; set; }
    public long EquipmentId { get; set; }
    public Equipment? Equipment { get; set; }
    public decimal Hours { get; set; }
}

public class Rfi : AuditableEntity, IAggregateRoot
{
    public string RfiNo { get; set; } = string.Empty;      // auto: RFI-YYYY-####
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public string Subject { get; set; } = string.Empty;
    public string Question { get; set; } = string.Empty;
    public long? AssignedToId { get; set; }
    public User? AssignedTo { get; set; }
    public DateTime? DueDate { get; set; }
    public RfiStatus Status { get; set; } = RfiStatus.Open;
    public string? Answer { get; set; }
    public long? AnsweredById { get; set; }
    public User? AnsweredBy { get; set; }
    public DateTime? AnsweredDate { get; set; }
}

public class Submittal : AuditableEntity, IAggregateRoot
{
    public string SubmittalNo { get; set; } = string.Empty; // auto: SUB-####
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateTime? DueDate { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;
}

public class PunchItem : AuditableEntity, IAggregateRoot
{
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public string Description { get; set; } = string.Empty;
    public string? Location { get; set; }
    public long? AssignedToId { get; set; }
    public User? AssignedTo { get; set; }
    public PunchStatus Status { get; set; } = PunchStatus.Open;
    public string? Photo { get; set; }
}

public class Risk : AuditableEntity, IAggregateRoot
{
    public string RiskNo { get; set; } = string.Empty;     // auto: RSK-####
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public string Description { get; set; } = string.Empty;
    public int Likelihood { get; set; }                    // 1–5
    public int Impact { get; set; }                        // 1–5
    public int Severity { get; set; }                      // Likelihood × Impact
    public string? MitigationPlan { get; set; }
    public long? OwnerId { get; set; }
    public User? Owner { get; set; }
    public RiskStatus Status { get; set; } = RiskStatus.Open;

    public ICollection<RiskAction> Actions { get; set; } = new List<RiskAction>();
}

public class RiskAction : BaseEntity
{
    public long RiskId { get; set; }
    public Risk? Risk { get; set; }
    public string Description { get; set; } = string.Empty;
    public long? AssignedToId { get; set; }
    public User? AssignedTo { get; set; }
    public DateTime? DueDate { get; set; }
    public bool IsDone { get; set; }
}
