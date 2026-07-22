using GRC.Domain.Common;

namespace GRC.Domain.Entities;

// ════════════════════════ MODULES: VENDOR & PROCUREMENT (MR → RFQ → Quote → PO → GRN → Bill → Pay) ════════════════════════

public class Vendor : AuditableEntity, IAggregateRoot
{
    public string VendorCode { get; set; } = string.Empty; // auto: VND-####
    public string Name { get; set; } = string.Empty;
    public string? ContactPerson { get; set; }
    public string? Email { get; set; }
    public string? Mobile { get; set; }
    public string? Address { get; set; }
    public string? TaxNumber { get; set; }
    public string? Category { get; set; }
    public decimal Rating { get; set; }
    public bool IsActive { get; set; } = true;

    public ICollection<VendorContact> Contacts { get; set; } = new List<VendorContact>();
    public ICollection<PurchaseOrder> PurchaseOrders { get; set; } = new List<PurchaseOrder>();
}

public class VendorContact : BaseEntity
{
    public long VendorId { get; set; }
    public Vendor? Vendor { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Role { get; set; }
    public string? Email { get; set; }
    public string? Mobile { get; set; }
}

public class VendorEvaluation : AuditableEntity
{
    public long VendorId { get; set; }
    public Vendor? Vendor { get; set; }
    public long? ProjectId { get; set; }
    public Project? Project { get; set; }
    public decimal Score { get; set; }
    public decimal OnTimePct { get; set; }
    public decimal QualityScore { get; set; }
    public string? Notes { get; set; }
}

public class MaterialRequest : AuditableEntity, IAggregateRoot
{
    public string MrNo { get; set; } = string.Empty;       // auto: MR-YYYY-####
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public long RequestedById { get; set; }
    public User? RequestedBy { get; set; }
    public DateTime? RequiredDate { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;

    public ICollection<MaterialRequestLine> Lines { get; set; } = new List<MaterialRequestLine>();
    public ICollection<Rfq> Rfqs { get; set; } = new List<Rfq>();
}

public class MaterialRequestLine : BaseEntity
{
    public long MaterialRequestId { get; set; }
    public MaterialRequest? MaterialRequest { get; set; }
    public long? MaterialId { get; set; }
    public Material? Material { get; set; }
    public long? ItemId { get; set; }                      // optional link to the master Item Library
    public Item? Item { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public string? Unit { get; set; }
    public long? CostCodeId { get; set; }
    public CostCode? CostCode { get; set; }
}

public class Rfq : AuditableEntity, IAggregateRoot
{
    public string RfqNo { get; set; } = string.Empty;      // auto: RFQ-YYYY-####
    // Dual-mode sourcing (V2): a project RFQ (Mode B — post-award procurement) OR a tender RFQ created
    // straight from an APPROVED BOQ before any project exists (Mode A — supplier prices feed the client
    // quotation's costing BEFORE bidding). At least one of ProjectId/BoqId is required (DB CHECK).
    public long? ProjectId { get; set; }
    public Project? Project { get; set; }
    public long? BoqId { get; set; }                       // the source BOQ (header-level provenance + navigation)
    public Boq? Boq { get; set; }
    public long? MaterialRequestId { get; set; }
    public MaterialRequest? MaterialRequest { get; set; }
    public DateTime? DueDate { get; set; }                 // vendor response deadline
    public DateTime? AwardedAtUtc { get; set; }            // set by the award finalizer — completes the cycle-time trail
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;

    // Phase 1 header additions
    public RfqPriority Priority { get; set; } = RfqPriority.Normal;
    public DateTime? RequiredDeliveryDate { get; set; }    // when the site needs the materials

    public ICollection<RfqLine> Lines { get; set; } = new List<RfqLine>();   // the shared scope every vendor bids against
    public ICollection<RfqVendor> Vendors { get; set; } = new List<RfqVendor>();
    public ICollection<VendorQuotation> Quotations { get; set; } = new List<VendorQuotation>();
}

/// <summary>A line on the RFQ's shared scope — vendors quote against THESE (single source of truth for the
/// comparison). Seeded from a Material Request / BOQ / Item Library. Carries the cost-code so the cost spine
/// (Project→CostCentre→CostCode→Budget) is intact from the sourcing stage, not just at the PO. Singular table.</summary>
public class RfqLine : BaseEntity
{
    public long RfqId { get; set; }
    public Rfq? Rfq { get; set; }
    public long? ItemId { get; set; }                      // optional link to the master Item Library
    public Item? Item { get; set; }
    public long? BoqLineId { get; set; }                   // optional trace back to the BOQ scope
    public long? MaterialRequestLineId { get; set; }       // optional trace back to the seeding MR line
    public string Description { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public string? Unit { get; set; }
    public long? CostCodeId { get; set; }                  // cost-spine key (project cost centre → code)
    public CostCode? CostCode { get; set; }
    public DateTime? RequiredDeliveryDate { get; set; }
    public decimal? EstimatedUnitCost { get; set; }        // budget/estimate baseline → drives savings later
    public int SortOrder { get; set; }
}

public class RfqVendor : BaseEntity
{
    public long RfqId { get; set; }
    public Rfq? Rfq { get; set; }
    public long VendorId { get; set; }
    public Vendor? Vendor { get; set; }
    public bool Sent { get; set; }
    public bool Responded { get; set; }
    // Phase 3 comms trail: when the RFQ was issued to this vendor / when their quote came in (drives
    // response-rate + cycle-time KPIs). Booleans above stay for compatibility; dates are the source of truth.
    public DateTime? SentAtUtc { get; set; }
    public DateTime? RespondedAtUtc { get; set; }
    // Phase 4 vendor-portal scaffolding (DATA MODEL ONLY — no external surface yet). The token is minted when
    // the RFQ is issued; a future portal exchanges it for a scoped vendor session. Ack/decline/reminders let
    // the portal (or an email link) record the vendor's engagement without redesigning the schema later.
    public string? InvitationToken { get; set; }
    public DateTime? AcknowledgedAtUtc { get; set; }
    public string? DeclinedReason { get; set; }
    public int ReminderCount { get; set; }
}

/// <summary>Phase 3 — the RFQ communication centre: questions raised during the tender window and their answers.
/// VendorId null = a broadcast note/Q&A visible for the whole RFQ; set = about one vendor. Singular table.</summary>
public class RfqClarification : BaseEntity
{
    public long RfqId { get; set; }
    public Rfq? Rfq { get; set; }
    public long? VendorId { get; set; }                    // null = broadcast (applies to all invited vendors)
    public Vendor? Vendor { get; set; }
    public string Question { get; set; } = string.Empty;
    public string? Answer { get; set; }
    public long? AskedById { get; set; }
    public DateTime AskedAtUtc { get; set; }
    public long? AnsweredById { get; set; }
    public DateTime? AnsweredAtUtc { get; set; }
}

public class VendorQuotation : AuditableEntity, IAggregateRoot
{
    public string VendorQuoteNo { get; set; } = string.Empty; // auto: VQ-####
    public long RfqId { get; set; }
    public Rfq? Rfq { get; set; }
    public long VendorId { get; set; }
    public Vendor? Vendor { get; set; }
    public DateTime? ValidUntil { get; set; }
    public decimal Total { get; set; }                     // goods subtotal (Σ line amounts) — kept for compatibility
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;

    // Phase 2 — structured commercial terms (so bids level apples-to-apples, not just on headline price)
    public int? DeliveryDays { get; set; }                 // lead time in days (drives the "fastest" badge)
    public int? WarrantyMonths { get; set; }
    public string? PaymentTerms { get; set; }              // e.g. "30 days net", "50% advance"
    public string? TechnicalCompliance { get; set; }       // free-text note on spec compliance / deviations
    public string? Notes { get; set; }
    public decimal DiscountPct { get; set; }               // % off the goods subtotal
    public decimal Freight { get; set; }                   // delivery/shipping added after discount
    public decimal TaxPct { get; set; }                    // VAT/tax % on (goods − discount + freight)
    public decimal GrandTotal { get; set; }                // landed = ((Total×(1−disc%)) + freight) × (1+tax%) — the true bid to compare/award

    public ICollection<VendorQuotationLine> Lines { get; set; } = new List<VendorQuotationLine>();
}

public class VendorQuotationLine : BaseEntity
{
    public long VendorQuotationId { get; set; }
    public VendorQuotation? VendorQuotation { get; set; }
    public long? ItemId { get; set; }                      // optional link to the master Item Library
    public Item? Item { get; set; }
    public long? RfqLineId { get; set; }                   // Phase 2: bind to the shared RFQ scope line → enables the per-line bid-levelling matrix
    public RfqLine? RfqLine { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public string? Unit { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal Amount { get; set; }
}

/// <summary>Phase 2 — the documented sourcing decision: which vendor quotation is recommended for award and why.
/// Captured before the award routes for approval, so the money commitment has a justified paper trail. One current
/// recommendation per RFQ (a new one supersedes the previous). Singular table.</summary>
public class RfqRecommendation : BaseEntity
{
    public long RfqId { get; set; }
    public Rfq? Rfq { get; set; }
    public long VendorQuotationId { get; set; }            // the recommended winning quote
    public VendorQuotation? VendorQuotation { get; set; }
    public string Justification { get; set; } = string.Empty;
    public long? RecommendedById { get; set; }
    public long? CostCodeId { get; set; }                  // cost-spine target for the resulting PO
    public CostCode? CostCode { get; set; }
    public CostType CostType { get; set; } = CostType.Material;
    public long? PurchaseOrderId { get; set; }             // the draft PO raised from this award (routes for approval)
    public bool IsSuperseded { get; set; }
}

public class PurchaseOrder : AuditableEntity, IAggregateRoot
{
    public string PoNo { get; set; } = string.Empty;       // auto: PO-YYYY-####
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public long VendorId { get; set; }
    public Vendor? Vendor { get; set; }
    public long? VendorQuotationId { get; set; }
    public VendorQuotation? VendorQuotation { get; set; }
    // Requisition trail (Phase 3): above the direct-PO ceiling a PO must trace back to an approved
    // Material Request or an awarded vendor quotation — no big direct-to-PO spend without a paper trail.
    public long? MaterialRequestId { get; set; }
    public MaterialRequest? MaterialRequest { get; set; }
    public CommitmentType CommitmentType { get; set; } = CommitmentType.PurchaseOrder;

    public decimal SubTotal { get; set; }
    public decimal Vat { get; set; }
    public decimal Total { get; set; }                     // approved = "Committed" against cost codes
    public string? DeliveryLocation { get; set; }          // where the vendor delivers (defaults from the project site address; editable)
    public string? DeliveryTerms { get; set; }             // e.g. "Delivered at Site" — free text or picked from the DeliveryTerm master
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;

    public ICollection<PoLine> Lines { get; set; } = new List<PoLine>();
    public ICollection<GoodsReceipt> GoodsReceipts { get; set; } = new List<GoodsReceipt>();
    public ICollection<VendorInvoice> VendorInvoices { get; set; } = new List<VendorInvoice>();
}

public class PoLine : BaseEntity
{
    public long PurchaseOrderId { get; set; }
    public PurchaseOrder? PurchaseOrder { get; set; }
    public long? MaterialId { get; set; }
    public Material? Material { get; set; }
    public long? ItemId { get; set; }                      // optional link to the master Item Library
    public Item? Item { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public string? Unit { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal Amount { get; set; }
    public long CostCodeId { get; set; }                   // spine key
    public CostCode? CostCode { get; set; }
    public CostType CostType { get; set; }
}

public class GoodsReceipt : AuditableEntity, IAggregateRoot
{
    public string GrnNo { get; set; } = string.Empty;      // auto: GRN-YYYY-####
    public long PurchaseOrderId { get; set; }
    public PurchaseOrder? PurchaseOrder { get; set; }
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public DateTime ReceivedDate { get; set; }
    public long? WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;

    public ICollection<GrnLine> Lines { get; set; } = new List<GrnLine>();
}

public class GrnLine : BaseEntity
{
    public long GoodsReceiptId { get; set; }
    public GoodsReceipt? GoodsReceipt { get; set; }
    public long PoLineId { get; set; }
    public PoLine? PoLine { get; set; }
    public decimal QtyReceived { get; set; }
    public decimal QtyAccepted { get; set; }
    public decimal QtyRejected { get; set; }
}

public class VendorInvoice : AuditableEntity, IAggregateRoot
{
    public string VendorInvNo { get; set; } = string.Empty; // auto: VINV-YYYY-####
    public long PurchaseOrderId { get; set; }
    public PurchaseOrder? PurchaseOrder { get; set; }
    public long? GoodsReceiptId { get; set; }              // enables 3-way match (PO ↔ GRN ↔ Invoice)
    public GoodsReceipt? GoodsReceipt { get; set; }
    public long VendorId { get; set; }
    public Vendor? Vendor { get; set; }
    public long ProjectId { get; set; }
    public Project? Project { get; set; }
    public DateTime InvoiceDate { get; set; }
    public decimal Amount { get; set; }                    // header roll-up of lines
    public decimal Vat { get; set; }
    public decimal Total { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;

    // Each line posts a CostEntry (Actual) on approval, keyed to (ProjectId, CostCodeId, CostType),
    // and relieves the committed PoLine — making budget-vs-actual-by-cost-code work at the biggest money-out source.
    public ICollection<VendorInvoiceLine> Lines { get; set; } = new List<VendorInvoiceLine>();
    public ICollection<VendorPayment> Payments { get; set; } = new List<VendorPayment>();
}

public class VendorInvoiceLine : BaseEntity
{
    public long VendorInvoiceId { get; set; }
    public VendorInvoice? VendorInvoice { get; set; }
    public long? PoLineId { get; set; }                    // commitment relief
    public PoLine? PoLine { get; set; }
    public long? GrnLineId { get; set; }
    public GrnLine? GrnLine { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal Amount { get; set; }
    public long CostCodeId { get; set; }                   // spine key
    public CostCode? CostCode { get; set; }
    public CostType CostType { get; set; }
}

public class VendorPayment : AuditableEntity, IAggregateRoot
{
    public string PaymentNo { get; set; } = string.Empty;  // auto: VPAY-####
    public long VendorInvoiceId { get; set; }
    public VendorInvoice? VendorInvoice { get; set; }
    public decimal Amount { get; set; }
    public string? Method { get; set; }
    public DateTime PaidDate { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft; // dual-approval eligible
}
