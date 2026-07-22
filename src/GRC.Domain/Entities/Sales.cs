using GRC.Domain.Common;

namespace GRC.Domain.Entities;

// ════════════════════════ MODULES 3–8: CLIENT → INQUIRY → SURVEY → BOQ → ESTIMATION → QUOTATION ════════════════════════

/// <summary>
/// The customer MASTER RECORD — the single hub every inquiry, quotation, project, invoice, payment,
/// document and communication hangs off (2026-07-13 CRM enhancement, modeled on Salesforce/Dynamics/Zoho
/// account records). Fields are grouped into the sections the Add-Client screen renders: Basic, Company,
/// primary Contact, Address, Financial and Classification. Richer multi-contact data lives in Contacts;
/// free-form activity lives in Notes; files attach polymorphically via Document (EntityType="Client").
/// The legacy columns (ContactPerson/Email/Mobile/Address/TaxNumber) are retained and act as the PRIMARY
/// contact + VAT + address-line-1, so every pre-existing client keeps working unchanged.
/// </summary>
public class Client : AuditableEntity, IAggregateRoot
{
    // ── Basic ──
    public string ClientCode { get; set; } = string.Empty; // auto: CLI-000001 (prefix CLI, global, pad 6)
    public string Name { get; set; } = string.Empty;
    public string? ShortName { get; set; }                 // display alias / abbreviation
    public ClientType Type { get; set; } = ClientType.Company;
    public ClientRelationship Relationship { get; set; } = ClientRelationship.Client;
    public ClientStatus Status { get; set; } = ClientStatus.Active;
    public bool IsActive { get; set; } = true;             // mirrors Status (Prospect/Active ⇒ true); kept for legacy filters

    // ── Company ──
    public string? CompanyName { get; set; }
    public string? CommercialReg { get; set; }             // CR / trade-license number
    public string? TaxNumber { get; set; }                 // VAT / tax registration no.
    public string? Industry { get; set; }
    public ClientSize? Size { get; set; }
    public string? Website { get; set; }

    // ── Primary contact ──
    public string? ContactPerson { get; set; }
    public string? Designation { get; set; }               // job title of the primary contact
    public string? Mobile { get; set; }
    public string? Email { get; set; }
    public string? OfficePhone { get; set; }

    // ── Address ──
    public string? Country { get; set; }
    public string? City { get; set; }
    public string? Area { get; set; }
    public string? Address { get; set; }                   // address line 1 (legacy name)
    public string? AddressLine2 { get; set; }
    public double? MapLat { get; set; }
    public double? MapLng { get; set; }

    // ── Financial ──
    public decimal CreditLimit { get; set; }
    public string? PaymentTerms { get; set; }              // e.g. "Net 30", "50% Advance"
    public string? Currency { get; set; } = "KWD";
    public string? PaymentMethod { get; set; }             // e.g. "Bank Transfer", "Cheque", "KNET"

    // ── Classification ──
    public string? Category { get; set; }                  // e.g. "VIP", "Retail", "Corporate"
    public string? Segment { get; set; }                   // e.g. "Residential", "Commercial", "Government"
    public string? LeadSource { get; set; }                // e.g. "Referral", "Website", "Exhibition"

    public ICollection<ClientContact> Contacts { get; set; } = new List<ClientContact>();
    public ICollection<ClientNote> Notes { get; set; } = new List<ClientNote>();
    public ICollection<Inquiry> Inquiries { get; set; } = new List<Inquiry>();
    public ICollection<Project> Projects { get; set; } = new List<Project>();
}

/// <summary>One of a client's people (CEO, Finance, Site contact…). The client's PRIMARY contact still
/// lives on the Client row; these are the additional roles.</summary>
public class ClientContact : BaseEntity
{
    public long ClientId { get; set; }
    public Client? Client { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Role { get; set; }                      // relationship role tag (legacy)
    public string? Designation { get; set; }               // job title
    public string? Email { get; set; }
    public string? Mobile { get; set; }
    public string? OfficePhone { get; set; }
    public bool IsPrimary { get; set; }
    public int SortOrder { get; set; }
}

/// <summary>A manual note / logged communication on the client's activity timeline (call, meeting, email…).</summary>
public class ClientNote : AuditableEntity
{
    public long ClientId { get; set; }
    public Client? Client { get; set; }
    public string Body { get; set; } = string.Empty;
    public string? Kind { get; set; }                      // Note | Call | Meeting | Email (free tag, defaults Note)
}

public class Inquiry : AuditableEntity, IAggregateRoot
{
    public string InquiryNo { get; set; } = string.Empty;  // auto: INQ-YYYY-####
    public long ClientId { get; set; }
    public Client? Client { get; set; }
    public string ProjectName { get; set; } = string.Empty;
    public string? Location { get; set; }
    public string? SiteAddress { get; set; }               // full site / delivery address (pre-project Ship-To source)
    public DateTime InquiryDate { get; set; }
    public long? AssignedPmId { get; set; }
    public User? AssignedPm { get; set; }
    public long? AssignedSiteEngineerId { get; set; }
    public User? AssignedSiteEngineer { get; set; }
    public InquiryStatus Status { get; set; } = InquiryStatus.New;

    public ICollection<SiteSurvey> SiteSurveys { get; set; } = new List<SiteSurvey>();
    public ICollection<Boq> Boqs { get; set; } = new List<Boq>();
}

/// <summary>
/// Pre-construction site survey (2026-07-09 "Pro" upgrade, benchmarked on SafetyCulture pre-start
/// templates + Procore/Fieldwire inspection patterns): structured checklist by section, measurement
/// lines that can seed a BOQ, GPS stamp, photo evidence (polymorphic Documents), and a dual
/// signature sign-off (surveyor + client representative) that locks the record.
/// </summary>
public class SiteSurvey : AuditableEntity, IAggregateRoot
{
    public string SurveyNo { get; set; } = string.Empty;   // auto: SRV-####
    public long InquiryId { get; set; }
    public Inquiry? Inquiry { get; set; }
    public DateTime SurveyDate { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;   // Draft → Approved (signed off; read-only)

    // Field context captured on site.
    public string? Weather { get; set; }
    public string? SiteAccessNotes { get; set; }           // access route / parking / offloading constraints
    public string? Participants { get; set; }              // EXTERNAL attendees free text (consultants etc.) + legacy names
    public string? ParticipantIds { get; set; }            // internal attendees mapped to Users (CSV of ids — names resolve live)
    public string? ClientRepName { get; set; }             // client's representative on site
    public double? GpsLat { get; set; }                    // captured from the surveyor's device at sign-off
    public double? GpsLng { get; set; }

    // Site mapping (the pin marks the SITE; GpsLat/Lng records where sign-off physically happened).
    public double? SiteLat { get; set; }
    public double? SiteLng { get; set; }
    public string? SiteAddress { get; set; }               // reverse-geocoded from the pin, user-editable
    public string? BoundaryJson { get; set; }              // drawn plot boundary [[lat,lng],…] for redisplay

    // Sign-off: canvas signatures stored as PNG data-URLs; completing locks the survey.
    public string? SurveyorSignature { get; set; }
    public string? ClientSignature { get; set; }
    public DateTime? CompletedAtUtc { get; set; }

    public string? Measurements { get; set; }              // legacy free-text field (kept for old records)
    public string? Notes { get; set; }
    // Files (drawings/photos/docs) attach via the polymorphic Document entity (EntityType="SiteSurvey").

    public ICollection<SurveyChecklistItem> Checklist { get; set; } = new List<SurveyChecklistItem>();
    public ICollection<SurveyMeasurement> MeasurementLines { get; set; } = new List<SurveyMeasurement>();
}

/// <summary>One checklist question on a site survey, grouped by section (access/utilities/conditions/safety/requirements).</summary>
public class SurveyChecklistItem : BaseEntity
{
    public long SiteSurveyId { get; set; }
    public SiteSurvey? SiteSurvey { get; set; }
    public string Section { get; set; } = string.Empty;
    public string Item { get; set; } = string.Empty;
    public SurveyAnswer Answer { get; set; } = SurveyAnswer.Unanswered;
    public string? Note { get; set; }
    public int SortOrder { get; set; }
}

/// <summary>One measured element (room/wall/area) — these lines can pre-fill a BOQ.</summary>
public class SurveyMeasurement : BaseEntity
{
    public long SiteSurveyId { get; set; }
    public SiteSurvey? SiteSurvey { get; set; }
    public string Description { get; set; } = string.Empty;   // element / location (e.g. "Living room ceiling")
    public decimal? Length { get; set; }
    public decimal? Width { get; set; }
    public decimal? Height { get; set; }
    public decimal Quantity { get; set; }                      // computed or typed (e.g. area)
    public string? Unit { get; set; }                          // m / m2 / m3 / no.
    public string? Remarks { get; set; }
    public int SortOrder { get; set; }
}

public class Boq : AuditableEntity, IAggregateRoot
{
    public string BoqNo { get; set; } = string.Empty;      // auto: BOQ-YYYY-####
    public long InquiryId { get; set; }
    public Inquiry? Inquiry { get; set; }
    public long ClientId { get; set; }
    public Client? Client { get; set; }
    public int Revision { get; set; } = 1;
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;
    public decimal Total { get; set; }                     // Σ line amounts (drives BOQ approval band)

    public ICollection<BoqLine> Lines { get; set; } = new List<BoqLine>();
    public ICollection<BoqRevision> Revisions { get; set; } = new List<BoqRevision>();
    public ICollection<Quotation> Quotations { get; set; } = new List<Quotation>();
}

public class BoqLine : BaseEntity
{
    public long BoqId { get; set; }
    public Boq? Boq { get; set; }
    public int ItemNo { get; set; }
    public long? ItemId { get; set; }                      // optional link to the master Item Library
    public Item? Item { get; set; }
    public string Description { get; set; } = string.Empty; // snapshot — overridable per project
    public string? Unit { get; set; }
    public decimal Quantity { get; set; }
    public decimal? Rate { get; set; }                     // not mandatory per spec
    public decimal? Amount { get; set; }                   // not mandatory per spec

    // Cost-spine keys (optional at draft, required at approval).
    public long? CostCodeId { get; set; }
    public CostCode? CostCode { get; set; }
    public CostType? CostType { get; set; }
}

public class BoqRevision : BaseEntity
{
    public long BoqId { get; set; }
    public Boq? Boq { get; set; }
    public int Revision { get; set; }
    public string? SnapshotJson { get; set; }
    public string? Reason { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

// Internal costing — NOT visible to the client.
public class Estimation : AuditableEntity, IAggregateRoot
{
    public string EstimationNo { get; set; } = string.Empty; // auto: EST-####
    public long BoqId { get; set; }
    public Boq? Boq { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;
    public decimal Total { get; set; }

    public ICollection<EstimationLine> Lines { get; set; } = new List<EstimationLine>();
}

public class EstimationLine : BaseEntity
{
    public long EstimationId { get; set; }
    public Estimation? Estimation { get; set; }
    public long? BoqLineId { get; set; }
    public BoqLine? BoqLine { get; set; }
    public long? ItemId { get; set; }                      // optional link to the master Item Library
    public Item? Item { get; set; }
    public long? CostCodeId { get; set; }                  // spine key (lets the estimate aggregate by cost code)
    public CostCode? CostCode { get; set; }
    public CostType CostType { get; set; }                 // Material/Labour/Equipment/Subcontract/Overhead
    public string Description { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public decimal UnitCost { get; set; }
    public decimal Total { get; set; }
}

public class Quotation : AuditableEntity, IAggregateRoot
{
    public string QuotationNo { get; set; } = string.Empty; // auto: QTN-YYYY-####
    public long BoqId { get; set; }
    public Boq? Boq { get; set; }
    public long ClientId { get; set; }
    public Client? Client { get; set; }
    public int Revision { get; set; } = 1;

    public DiscountType DiscountType { get; set; } = DiscountType.Fixed;
    public decimal DiscountValue { get; set; }
    public decimal VatPct { get; set; }
    public decimal SubTotal { get; set; }
    public decimal Vat { get; set; }
    public decimal GrandTotal { get; set; }                // contract value on approval
    public string? Terms { get; set; }
    public string? ShipToAddress { get; set; }             // editable per-doc delivery address (defaults from the inquiry/project site address)
    public string? DeliveryTerms { get; set; }             // e.g. "Ex-Works (EXW)" — free text or picked from the DeliveryTerm master
    public string? DeliveryPeriod { get; set; }            // e.g. "30 Days" — free text or picked from the DeliveryPeriod master
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;

    // 1:1 — set once this quotation wins and a project is created from it.
    public Project? Project { get; set; }
    // 1:1 — optional landed-cost sheet (logistics/fees/financing/overhead on top of line unit costs).
    public QuotationCostSheet? CostSheet { get; set; }

    public ICollection<QuotationLine> Lines { get; set; } = new List<QuotationLine>();
    public ICollection<QuotationRevision> Revisions { get; set; } = new List<QuotationRevision>();
}

/// <summary>Reusable master lists for the Quotation's commercial terms (manual entry OR pick from these).</summary>
public class DeliveryTerm : AuditableEntity
{
    public string Value { get; set; } = string.Empty;      // e.g. "Ex-Works (EXW)", "Delivered at Site", "CIF", "FOB"
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
}

public class DeliveryPeriod : AuditableEntity
{
    public string Value { get; set; } = string.Empty;      // e.g. "Immediate", "30 Days", "As Per Project Schedule"
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
}

public class QuotationLine : BaseEntity
{
    public long QuotationId { get; set; }
    public Quotation? Quotation { get; set; }
    public long? BoqLineId { get; set; }
    public BoqLine? BoqLine { get; set; }
    public long? ItemId { get; set; }                      // optional link to the master Item Library
    public Item? Item { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public string? Unit { get; set; }
    public decimal Rate { get; set; }                      // client rate (selling price per unit)
    public decimal UnitCost { get; set; }                  // our internal cost per unit — drives profit + the project budget on win
    public decimal Amount { get; set; }
    public DiscountType DiscountType { get; set; } = DiscountType.Fixed;
    public decimal DiscountValue { get; set; }
    // Costing audit trail (RFQ↔Quotation mapping): HOW the UnitCost was arrived at, and from which document.
    // Rfq is stamped by the award writeback (CostSourceRef = "RFQ … · vendor · PO …"); the rest are user-declared.
    public QuotationCostSource CostSource { get; set; } = QuotationCostSource.Manual;
    public string? CostSourceRef { get; set; }
}

public class QuotationRevision : BaseEntity
{
    public long QuotationId { get; set; }
    public Quotation? Quotation { get; set; }
    public int Revision { get; set; }
    public string? SnapshotJson { get; set; }
    public string? Reason { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>
/// Landed-cost sheet for a quotation (2026-07-09, modeled on the trading "cost sheet" reference the user
/// supplied — minus bank guarantee / tender fees, per instruction). Captures everything it costs to get
/// the goods/works to the client BEYOND the line unit costs: logistics, fees, financing, a fluctuation
/// buffer and overhead. Landed cost = Σ(line UnitCost×Qty) + fixed amounts + %-of-base components;
/// Suggested price = landed × (1 + Profit%). The extras flow into the quotation's TRUE margin and, on
/// win, seed an "Indirect & landed costs" budget line so the project budget covers them.
/// </summary>
public class QuotationCostSheet : AuditableEntity
{
    public long QuotationId { get; set; }                  // 1:1 with the quotation
    public Quotation? Quotation { get; set; }
    public string? Incoterm { get; set; }                  // EXW / FOB / CIF (picker in UI, free text allowed)

    // Fixed-amount components (KD)
    public decimal LocalTransportation { get; set; }
    public decimal DocumentsFees { get; set; }
    public decimal Forwarding { get; set; }
    public decimal Freight { get; set; }
    public decimal Insurance { get; set; }
    public decimal Charges { get; set; }
    public decimal ClearingFees { get; set; }
    public decimal BankFeesPerMonth { get; set; }          // financing cost…
    public int NumberOfMonths { get; set; }                // …× duration in months

    // Percent-of-base components
    public decimal FluctuationPct { get; set; }            // price/currency risk buffer, % of base material cost
    public decimal OverheadPct { get; set; }               // company overhead, % of base material cost
    public decimal ProfitPct { get; set; }                 // target profit, % on top of landed cost

    public string? Notes { get; set; }
}
